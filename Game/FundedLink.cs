#if DIRECTIONAL_POWER
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using SE2Core;
using SE2LaserPowerTransmission.Electrical;

namespace SE2LaserPowerTransmission.Game;

// Experimental funded directional link (DIRECTIONAL_POWER). TX and RX stay in separate native electrical
// networks. The TX block gets a plugin adaptive consumer child, the RX block a plugin producer child; a
// plugin buffer joins them (Electrical/FundedLedger.cs). No conveyor link exists.
//
// Phases per server tick:
//   Scene.Tick prefix  -> Watchdog(): raw Harmony patch outside the feature framework (no feature can switch it
//                         off); settles any publication the settlement missed and zeroes both nodes (collected
//                         and solved in this same tick), sweeps nodes of removed blocks, and closes retired nodes
//                         once the link feature is off. Never throws; on error it zeroes every node.
//   scene jobs         -> batteries apply the previous publication, distributor collects writes, solves, publishes.
//   Scene.Tick postfix -> Tick(): guards, settlement of this tick's publication, node writes for the next collect.
internal static class FundedLink
{
    private static readonly Guid ElectricityGuid = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    /// <summary>Gameplay balance (directional-power.json "balance"). Every value is configurable without a rebuild.</summary>
    internal static LinkBalance Balance { get; private set; } = new();
    /// <summary>Operating consumers sit in the native machine priority band, above the link's priority-0 draw.</summary>
    private const ushort OperatingPriority = 7;
    private const int BatterySampleTicks = 30;
    private static bool _allowFaultInjection;
    /// <summary>The link feature (settlement postfix). When it is off the watchdog retires and closes every node.</summary>
    internal static Feature? LinkFeature;
    private static bool _featureOffHandled;
    private static bool _safetyInstalled, _safetyErrorLogged, _killRequested;

    private static readonly Dictionary<Guid, Link> Links = new();
    private static readonly Dictionary<Entity, DEntityContext> Nodes = new();
    private static readonly Dictionary<Entity, Endpoint> Ends = new();
    private static readonly ConditionalWeakTable<FunctionalBlockComponent, EndpointState> States = new();
    private static Session? _session;
    private static long _seq, _postfixSeq;
    private static bool _prefixPaused, _previousPrefixPaused, _watchdogLost, _watchdogBroken;
    private static StringId? _electricity;

    private sealed class Link(Guid id)
    {
        public readonly Guid Id = id;
        public readonly FundedLedger Ledger = new(FundedConfig.Create(Balance.MaxGrossRxKW, Balance.EfficiencyNear));
        public readonly BatteryGuard Guard = new();
        public decimal? ChargePct;
        public bool Protecting, LoggedLimiting;
        public long NextBatterySample, SeenTx, SeenRx;
        public Entity? TxBlock, RxBlock;
        public DEntityContext? TxNode, RxNode;
        public ConveyorSystemComponent? TxSystem, RxSystem;
        public bool Want, RxLost, Injected;
        public string? Rejection;
        public long ArmedAt, NextLog;
        public int WatchdogLogs;
        public FundedMode LoggedMode;
        /// <summary>Statistics belong to one active transfer session: they restart whenever the link (re)activates.</summary>
        public long SessionTicks, SessionBaseTx, SessionBaseRx, SessionBaseLoss;
    }

    /// <summary>Player settings and persisted totals of one endpoint block. Written on the server thread, read by the save serializer.</summary>
    internal sealed class EndpointState
    {
        public volatile TxSettings Settings = TxSettings.Default(Balance);
        /// <summary>Cumulative energy of this endpoint (raw kJ): transmitted for a TX, received for an RX. Saved with the world.</summary>
        public long Cumulative;
        public bool CustomSettings => !Settings.Equals(TxSettings.Default(Balance));
    }

    internal static EndpointState StateOf(FunctionalBlockComponent block) => States.GetValue(block, _ => new EndpointState());

    /// <summary>Operating power control of one TX or RX block: one all-or-nothing consumer, created on first use.</summary>
    private sealed class Endpoint(Entity block, bool transmitter)
    {
        public readonly Entity Block = block;
        public readonly bool Transmitter = transmitter;
        public readonly OperatingPower Op = new(Balance);
        public DEntityContext? Node;
        public bool WantActive;
        /// <summary>The wanting link is restored from a save: skip the start hold.</summary>
        public bool Restore;
        public decimal DistanceM;
    }

    internal static void Declare(Feature feature)
    {
        var path = Path.Combine(Path.GetDirectoryName(typeof(FundedLink).Assembly.Location)!, "directional-power.json");
        if (File.Exists(path))
        {
            using var config = JsonDocument.Parse(File.ReadAllText(path));
            var power = config.RootElement;
            #if !LPT_RELEASE
            _allowFaultInjection = power.TryGetProperty("allowFaultInjection", out var faults) && faults.GetBoolean();
#endif
            if (power.TryGetProperty("balance", out var b))
                Balance = ParseBalance(b);
        }
        Balance.Validate();
        var d = Balance;
        Log.Write(FormattableString.Invariant(
            $"Funded link balance: range {Units.Distance(d.MaxDistanceM)}, max gross RX {Units.PowerKw(d.MaxGrossRxKW)}, standby TX {Units.PowerKw(d.TxStandbyKW)} RX {Units.PowerKw(d.RxStandbyKW)}, RX active {Units.PowerKw(d.RxActiveKW)}, TX active {Units.PowerKw(d.TxActiveNearKW)}..{Units.PowerKw(d.TxActiveFarKW)}, efficiency {d.EfficiencyNear:0.###}..{d.EfficiencyFar:0.###}, hold start/shutdown/recover {d.StartHoldTicks}/{d.ShutdownTicks}/{d.RecoveryHoldTicks} ticks, operating priority {OperatingPriority}, TX consumer priority {FundedConfig.TxConsumerPriority}, RX producer priority {FundedConfig.RxProducerPriority}, fault injection {(_allowFaultInjection ? "ON" : "off")}."));
    }

    private static LinkBalance ParseBalance(JsonElement e)
    {
        decimal Num(string name, decimal fallback, decimal scale = 1m) => e.TryGetProperty(name, out var v) ? v.GetDecimal() * scale : fallback;
        int Ticks(string name, int fallback) => e.TryGetProperty(name, out var v) ? (int)Math.Round(v.GetDecimal() * 60m) : fallback;
        var d = new LinkBalance();
        return d with
        {
            MinDistanceM = Num("minRangeMetres", d.MinDistanceM),
            MaxDistanceM = Num("maxRangeMetres", d.MaxDistanceM),
            MaxGrossRxKW = Num("maxGrossRxMW", d.MaxGrossRxKW, 1000m),
            TxStandbyKW = Num("txStandbyKW", d.TxStandbyKW),
            RxStandbyKW = Num("rxStandbyKW", d.RxStandbyKW),
            RxActiveKW = Num("rxActiveKW", d.RxActiveKW),
            TxActiveNearKW = Num("txActiveMinKW", d.TxActiveNearKW),
            TxActiveFarKW = Num("txActiveMaxKW", d.TxActiveFarKW),
            EfficiencyNear = Num("efficiencyNear", d.EfficiencyNear),
            EfficiencyFar = Num("efficiencyFar", d.EfficiencyFar),
            StartHoldTicks = Ticks("startHoldSeconds", d.StartHoldTicks),
            ShutdownTicks = Ticks("shutdownSeconds", d.ShutdownTicks),
            RecoveryHoldTicks = Ticks("recoveryHoldSeconds", d.RecoveryHoldTicks),
            BatteryResumeMarginPct = Num("batteryResumeMarginPercent", d.BatteryResumeMarginPct),
            DefaultMinBatteryPct = Num("defaultMinBatteryPercent", d.DefaultMinBatteryPct),
            MinOutputKW = Num("minOutputKW", d.MinOutputKW),
            OutputStepKW = Num("outputStepKW", d.OutputStepKW),
        };
    }

    /// <summary>
    /// Safety patches outside the feature framework, so a feature switched off after errors cannot remove them:
    /// the watchdog (Scene.Tick prefix) and node close with the block (stock closes its own resource children in
    /// PowerableBlockComponent.OnBeforeRemovedFromScene). Both catch everything. Without them no link activates.
    /// </summary>
    internal static void InstallSafety(Harmony harmony)
    {
        try
        {
            var tick = AccessTools.Method(typeof(Scene), "Tick", [typeof(bool)]) ?? throw new MissingMethodException("Scene.Tick(bool)");
            var removed = AccessTools.Method(typeof(PowerableBlockComponent), "OnBeforeRemovedFromScene", [])
                ?? throw new MissingMethodException("PowerableBlockComponent.OnBeforeRemovedFromScene()");
            harmony.Patch(removed, postfix: new HarmonyMethod(typeof(FundedLink), nameof(AfterBlockRemoved)));
            harmony.Patch(tick, prefix: new HarmonyMethod(typeof(FundedLink), nameof(SafetyPrefix)));
            _safetyInstalled = true;
            Log.Write("Funded link safety installed outside the feature framework: watchdog (Scene.Tick prefix), node close on block removal.");
        }
        catch (Exception e)
        {
            Log.Write($"Funded link safety NOT installed; links stay disabled: {e}");
        }
    }

    // ------------------------------------------------------------------ requests from WirelessLink (postfix)

    /// <summary>Same-network precheck before startup. Null when the endpoints are electrically separate.</summary>
    internal static string? Precheck(Guid id, ConveyorSystemComponent tx, ConveyorSystemComponent rx)
    {
        if (tx.GetConnectedSystems().Contains(rx))
            return "transmitter and receiver share one electrical network";
        if (Links.TryGetValue(id, out var link))
        {
            if (link.Ledger.Mode == FundedMode.Faulted)
                return $"funded link faulted ({link.Ledger.FaultReason}); switch LPT TX off and on to re-arm";
            if (!link.Want && link.Ledger.Mode != FundedMode.Idle)
                return "previous funded link still retiring";
        }
        if (TopologyRejection(id, tx, rx) is { } topology)
            return topology;
        if (_watchdogLost || _watchdogBroken || !_safetyInstalled)
            return "funded link watchdog unavailable";
        return null;
    }

    /// <summary>Activate on the given endpoints. Creates each endpoint's child node once and keeps it at zero when idle.</summary>
    internal static string? Activate(Session server, Guid id, PowerableBlockComponent tx, PowerableBlockComponent rx,
        ConveyorSystemComponent txSystem, ConveyorSystemComponent rxSystem)
    {
        if (Precheck(id, txSystem, rxSystem) is { } rejection)
            return rejection;
        if (Electricity() is not { } electricity)
            return "electricity resource definition unavailable";
        if (!Links.TryGetValue(id, out var link))
            Links.Add(id, link = new Link(id));
        bool created = false;
        link.TxBlock = tx.Entity;
        link.RxBlock = rx.Entity;
        link.TxNode = NodeFor(server, tx.Entity, () => ResourceNode.CreateConsumer(electricity, FixedPoint.Zero, FundedConfig.TxConsumerPriority, ResourceFlowType.Adaptive), ref created);
        link.RxNode = NodeFor(server, rx.Entity, () => ResourceNode.CreateProducer(electricity, FixedPoint.Zero, FundedConfig.RxProducerPriority), ref created);
        link.TxSystem = txSystem;
        link.RxSystem = rxSystem;
        link.Want = true;
        link.RxLost = false;
        link.Injected = false;
        link.Rejection = null;
        // A child created in this postfix is collected next tick: settle and write from the following postfix.
        link.ArmedAt = created ? _seq + 1 : _seq;
        Log.Write($"Funded link {Short(id)} activated: TX consumer {link.TxNode?.Entity}, RX producer {link.RxNode?.Entity}{(created ? " (created)" : " (reused)")}; no conveyor link.");
        return null;
    }

    internal static void Release(Guid id, string reason)
    {
        if (!Links.TryGetValue(id, out var link) || !link.Want)
            return;
        link.Want = false;
        link.Rejection = null;
        Log.Write($"Funded link {Short(id)} released: {reason}; both outputs zero at this settlement.");
    }

    /// <summary>Why an active link must stop: fault, topology guard, or lost watchdog. Null while healthy.</summary>
    internal static string? Blocked(Guid id)
    {
        if (!Links.TryGetValue(id, out var link) || !link.Want)
            return "funded link not active";
        if (link.Ledger.Mode == FundedMode.Faulted)
            return $"funded link faulted ({link.Ledger.FaultReason}); switch LPT TX off and on to re-arm";
        if (link.Rejection is { } rejection)
            return rejection;
        if (_watchdogLost || _watchdogBroken || !_safetyInstalled)
            return "funded link watchdog unavailable";
        return null;
    }

    /// <summary>TX switched off: clear a latched fault once that ledger has fully retired.</summary>
    internal static void Rearm(Guid id)
    {
        if (Links.TryGetValue(id, out var link) && link.Ledger.TryRearm())
            Log.Write($"Funded link {Short(id)} re-armed after fault (TX switched off).");
    }

    private static void AfterBlockRemoved(PowerableBlockComponent __instance)
    {
        try
        {
            var server = _session;
            if (server is null || server.IsUnloading || !server.Scene.IsCurrentThreadDCS())
                return;
            CloseNode(server, __instance.Entity, "endpoint block left the scene");
        }
        catch (Exception e) { SafetyError("node close on removal", e); }
    }

    private static void SafetyPrefix(Scene __instance)
    {
        try
        {
            if (Hooks.TryServer(__instance, out var server, out bool paused))
                Watchdog(server, paused);
        }
        catch (Exception e) { SafetyError("watchdog prefix", e); }
    }

    private static void SafetyError(string where, Exception e)
    {
        _watchdogBroken = true;
        if (_safetyErrorLogged) return;
        _safetyErrorLogged = true;
        Log.Write($"Funded link safety error in {where}; links fail closed: {e}");
    }

    private static void CloseNode(Session server, Entity block, string reason)
    {
        if (Nodes.Remove(block, out var node))
        {
            if (server.Scene.IsEntityAlive(node.Entity))
                server.MarkEntityForClose(node.Entity);
            Log.Write($"Funded link node {node.Entity} closed: {reason}.");
        }
        if (Ends.Remove(block, out var end) && end.Node is { } op)
        {
            if (server.Scene.IsEntityAlive(op.Entity))
                server.MarkEntityForClose(op.Entity);
            Log.Write($"Operating power node {op.Entity} closed: {reason}.");
        }
    }

    /// <summary>Backup for removals the hook did not see: close nodes whose block is gone or staged.</summary>
    private static void Sweep(Session server)
    {
        List<Entity>? gone = null;
        foreach (var block in Nodes.Keys)
            if (!server.Scene.IsEntityAlive(block.DEntity) || !server.IsEntityInScene(block))
                (gone ??= new()).Add(block);
        foreach (var block in Ends.Keys)
            if (!Nodes.ContainsKey(block) && (!server.Scene.IsEntityAlive(block.DEntity) || !server.IsEntityInScene(block)))
                (gone ??= new()).Add(block);
        if (gone is not null)
            foreach (var block in gone)
                CloseNode(server, block, "endpoint block no longer in scene (sweep)");
    }

    /// <summary>Live numbers of one link for the terminal information panel (raw kW, raw kJ). Called on request, not per tick.</summary>
    internal sealed record LinkInfo(
        FundedMode Mode, string? Fault,
        OpState TxOp, long TxRequired, bool TxSupplied, string? TxDiagnostic,
        OpState RxOp, long RxRequired, bool RxSupplied, string? RxDiagnostic,
        long TxDraw, long RxGross, long Efficiency, long Rated, long LossPower,
        long EnergyTx, long EnergyRx, long EnergyLoss,
        TxSettings Settings, decimal? ChargePct, bool Limiting, long SessionTicks);

    internal static LinkInfo Snapshot(Guid id, PowerableBlockComponent? tx, PowerableBlockComponent? rx, double distance)
    {
        Links.TryGetValue(id, out var link);
        var te = tx is not null && Ends.TryGetValue(tx.Entity, out var a) ? a : null;
        var re = rx is not null && Ends.TryGetValue(rx.Entity, out var b) ? b : null;
        var settings = tx is null ? TxSettings.Default(Balance) : StateOf(tx).Settings;
        decimal metres = double.IsFinite(distance) ? Balance.Clamp((decimal)distance) : Balance.MinDistanceM;
        long eff = Balance.EfficiencyRaw(metres);
        var l = link?.Ledger;
        bool active = l is not null && l.Mode == FundedMode.Active;
        long txDraw = active || l is { Mode: FundedMode.Draining } ? l!.LastTx : 0;
        long rxGross = active || l is { Mode: FundedMode.Draining } ? -l!.LastRx : 0;
        // Session statistics: zero unless a transfer is running (or winding down).
        bool live = l is { Mode: FundedMode.Active or FundedMode.Draining };
        long sent = live ? l!.EnergyTx - link!.SessionBaseTx : 0, got = live ? l!.Debit - link!.SessionBaseRx : 0, lost = live ? l!.Loss - link!.SessionBaseLoss : 0;
        decimal? charge = settings.ProtectBattery && tx?.Grid?.Entity.TryGet<ConveyorSystemComponent>() is { } system ? BatteryChargePct(system) : null;
        bool limiting = link?.Guard.Limiting ?? (settings.ProtectBattery && charge is { } c && c < settings.MinBatteryPct);
        return new LinkInfo(l?.Mode ?? FundedMode.Idle, l?.FaultReason,
            te?.Op.State ?? OpState.Off, te?.Op.Demand ?? 0, te?.Op.Supplied ?? false, te?.Op.Diagnostic,
            re?.Op.State ?? OpState.Off, re?.Op.Demand ?? 0, re?.Op.Supplied ?? false, re?.Op.Diagnostic,
            txDraw, rxGross, eff, (long)(settings.OutputKW * Fx.One),
            txDraw - Fx.Mul(txDraw, eff),
            sent, got, lost, settings, charge, limiting, live ? link!.SessionTicks : 0);
    }

    // ------------------------------------------------------------------ operating power (per endpoint)

    /// <summary>A link wants both endpoints at their active operating power this tick. The distance sets the TX demand and the efficiency.</summary>
    internal static void RequestActive(PowerableBlockComponent tx, PowerableBlockComponent rx, double distance, bool restore = false)
    {
        if (!double.IsFinite(distance))
            return;
        decimal metres = Balance.Clamp(decimal.Round((decimal)distance));
        Want(tx.Entity, true, metres, restore);
        Want(rx.Entity, false, metres, restore);
    }

    private static void Want(Entity block, bool transmitter, decimal metres, bool restore)
    {
        if (!Ends.TryGetValue(block, out var end))
            Ends[block] = end = new Endpoint(block, transmitter);
        end.WantActive = true;
        end.Restore = restore;
        end.DistanceM = metres;
    }

    /// <summary>
    /// Pairing check: can each endpoint's network supply the active operating power (native available minus consumed, plus what the
    /// endpoint already draws)? Null when yes or when the statistic is unavailable.
    /// </summary>
    internal static string? PairPowerRejection(PowerableBlockComponent tx, PowerableBlockComponent rx, double distance)
    {
        if (Electricity() is not { } electricity)
            return null;
        decimal metres = Balance.Clamp(double.IsFinite(distance) ? (decimal)distance : Balance.MinDistanceM);
        return Shortfall("TX", tx, Balance.TxActiveRaw(metres), electricity) ??
               Shortfall("RX", rx, Balance.RxActiveRaw, electricity);
    }

    private static string? Shortfall(string role, PowerableBlockComponent block, long need, StringId electricity)
    {
        if (block.Grid?.Entity.TryGet<ResourceDistributorComponent>() is not { } distributor ||
            distributor.TryGetResourceStats(electricity) is not { } stats)
            return null;
        long own = Ends.TryGetValue(block.Entity, out var end) ? end.Op.Demand : 0;
        long spare = stats.AvailableResources.RawValue - stats.ConsumedResources.RawValue + own;
        return spare >= need ? null
            : $"{role} power: {Units.Power(Math.Max(0, spare))} free, needs {Units.Power(need)}";
    }

    /// <summary>Null when both endpoints run. Otherwise why the link cannot (yet) transmit, for the waiting status.</summary>
    internal static string? OperatingWait(PowerableBlockComponent tx, PowerableBlockComponent rx)
    {
        if (!Ends.TryGetValue(tx.Entity, out var te) || !Ends.TryGetValue(rx.Entity, out var re))
            return "waiting for operating power";
        if (!te.Op.Ready)
            return te.Op.Recovering ? "LPT TX operating power lost, recovering" : "waiting for LPT TX operating power";
        if (!re.Op.Ready)
            return re.Op.Recovering ? "LPT RX operating power lost, recovering" : "waiting for LPT RX operating power";
        return null;
    }

    /// <summary>Both endpoints got their current demand in the last tick.</summary>
    internal static bool OperatingSupplied(PowerableBlockComponent tx, PowerableBlockComponent rx) =>
        Ends.TryGetValue(tx.Entity, out var te) && te.Op.Supplied && Ends.TryGetValue(rx.Entity, out var re) && re.Op.Supplied;

    /// <summary>Step every endpoint's operating consumer once per tick. Disabled, damaged and non-Survival blocks consume nothing.</summary>
    private static void Operate(Session server, IEnumerable<PowerableBlockComponent> endpoints, bool paused)
    {
        if (Electricity() is not { } electricity)
            return;
        var mode = server.TryGet<IGameMode>();
        foreach (var block in endpoints)
        {
            bool tx = WirelessPairing.IsTx(block);
            if (!Ends.TryGetValue(block.Entity, out var end))
                Ends[block.Entity] = end = new Endpoint(block.Entity, tx);
            bool enabled = block.Enabled && block.Functional && block.Grid is { GridClosing: false } && mode is not null && mode.IsSurvival(block.Entity);
            if (end.Node is { } node && !server.Scene.IsEntityAlive(node.Entity))
                end.Node = null;
            bool supplied = end.Node is { } live && end.Op.Demand > 0 && live.TryGet<ResourceFlow>(out var flow) && flow.CurrentFlow.RawValue >= end.Op.Demand;
            long standby = tx ? Balance.TxStandbyRaw : Balance.RxStandbyRaw;
            long active = tx ? Balance.TxActiveRaw(end.DistanceM) : Balance.RxActiveRaw;
            var before = end.Op.State;
            long? write = end.Op.Step(enabled, end.WantActive, standby, active, supplied, !paused, end.Restore);
            end.WantActive = false;
            end.Restore = false;
            if (write is { } demand)
                WriteOperating(server, electricity, block.Entity, end, demand);
            else if (end.Node is null && end.Op.Demand > 0)
                WriteOperating(server, electricity, block.Entity, end, end.Op.Demand);   // node lost: recreate at the held demand
            if (end.Op.State != before)
                Log.Write($"Operating power {(tx ? "TX" : "RX")} {block.Entity}: {before} -> {end.Op.State}{(before is OpState.Off or OpState.Standby && end.Op.State == OpState.Running ? " (restored, no start hold)" : "")}, demand {Units.Power(end.Op.Demand)}{(end.Op.Diagnostic is { } d ? $" ({d})" : "")}.");
        }
    }

    private static void WriteOperating(Session server, StringId electricity, Entity block, Endpoint end, long demand)
    {
        if (end.Node is { } node)
        {
            node.GetWritePtr<ResourceNode>().MaxResourcesIn = new FixedPoint(demand);
            return;
        }
        if (demand == 0)
            return;
        end.Node = ResourceNode.CreateConsumer(electricity, new FixedPoint(demand), OperatingPriority, ResourceFlowType.AllOrNothing).AttachTo(block);
    }

    /// <summary>Close every operating node (link feature off): the watchdog stays alive, the stepping postfix is gone.</summary>
    private static void CloseOperating(Session server)
    {
        foreach (var end in Ends.Values)
        {
            if (end.Node is not { } node)
                continue;
            if (server.Scene.IsEntityAlive(node.Entity))
                server.MarkEntityForClose(node.Entity);
            end.Node = null;
            Log.Write($"Operating power node {node.Entity} closed: link feature off.");
        }
        Ends.Clear();
    }

    /// <summary>Stored energy over capacity of every electricity battery on the network (percent). Null when it has none.</summary>
    private static decimal? BatteryChargePct(ConveyorSystemComponent system)
    {
        decimal stored = 0, capacity = 0;
        var seen = new HashSet<ConveyorSystemComponent> { system };
        foreach (var member in system.GetConnectedSystems())
            seen.Add(member);
        foreach (var member in seen)
        {
            if (member.Entity.TryGet<CubeGridComponent>() is not { } grid)
                continue;
            foreach (var block in grid.CubeBlockStorage.GetAllCubeBlocks())
            {
                if (block?.Entity.TryGet<ResourceContainerInventoryComponent>() is { } battery && battery.ResourceType.Guid == ElectricityGuid)
                {
                    stored += battery.CurrentChargeValue.RawValue;
                    capacity += battery.MaxChargeValue.RawValue;
                }
            }
        }
        return capacity > 0 ? stored / capacity * 100m : null;
    }

    private static void SyncTotals(Link link)
    {
        var l = link.Ledger;
        long dTx = l.EnergyTx - link.SeenTx, dRx = l.Debit - link.SeenRx;
        link.SeenTx = l.EnergyTx;
        link.SeenRx = l.Debit;
        if (dTx != 0 && link.TxBlock?.TryGet<FunctionalBlockComponent>() is { } tx)
            Interlocked.Add(ref StateOf(tx).Cumulative, dTx);
        if (dRx != 0 && link.RxBlock?.TryGet<FunctionalBlockComponent>() is { } rx)
            Interlocked.Add(ref StateOf(rx).Cumulative, dRx);
    }

    // ------------------------------------------------------------------ watchdog (Scene.Tick prefix, raw patch)

    internal static void Watchdog(Session server, bool paused)
    {
        if (!ReferenceEquals(_session, server))
            return;   // the postfix owns session changes
        _seq++;
        _previousPrefixPaused = _prefixPaused;
        _prefixPaused = paused;
        try
        {
            foreach (var link in Links.Values)
            {
                // The jobs of tick _seq have not run: the node flows still hold publication _seq - 1.
                var writes = link.Ledger.Watch(_seq, _previousPrefixPaused, paused, () => Observe(server, link));
                if (writes is null)
                    continue;
                Apply(server, link, writes.Value);
                SyncTotals(link);
                if (link.WatchdogLogs++ < 3 || _seq % 60 == 0)
                    Log.Write($"WATCHDOG: funded link {Short(link.Id)} publication {_seq - 1} was not settled; both outputs zeroed before this tick's solve. {link.Ledger.Summary()}");
            }
            Sweep(server);
            if (LinkFeature is not { On: true })
            {
                if (!_featureOffHandled)
                {
                    _featureOffHandled = true;
                    WirelessLink.AbortAll("link feature off");   // beam, audio and lights would otherwise stay on
                }
                CloseRetired(server);
                CloseOperating(server);
            }
            else
                _featureOffHandled = false;
        }
        catch (Exception e)
        {
            // Never throw from a prefix: that would skip the game's tick. Zero every node and fail closed.
            SafetyError("watchdog", e);
            foreach (var link in Links.Values)
            {
                try { link.Ledger.Emergency("watchdog error"); Apply(server, link, new FundedWrites(0, 0)); }
                catch (Exception z) { Log.Write($"Emergency zeroing failed for {Short(link.Id)}: {z.Message}"); }
            }
        }
    }

    /// <summary>Link feature off: the settlement postfix is gone. Close each node once its ledger has retired.</summary>
    private static void CloseRetired(Session server)
    {
        foreach (var link in Links.Values)
        {
            if (link.Ledger.NeedsNodes && !link.Ledger.Retired || link.TxNode is null && link.RxNode is null)
                continue;
            link.Want = false;
            if (link.TxBlock is { } tx) CloseNode(server, tx, "link feature off, ledger retired");
            if (link.RxBlock is { } rx) CloseNode(server, rx, "link feature off, ledger retired");
            link.TxNode = link.RxNode = null;
        }
    }

    // ------------------------------------------------------------------ settlement (Scene.Tick postfix)

    internal static void Tick(Session server, bool paused, IEnumerable<PowerableBlockComponent> endpoints)
    {
        if (!ReferenceEquals(_session, server))
            Reset(server);
        if (_seq == _postfixSeq)
        {
            // No prefix ran since the last postfix: the watchdog is gone. Fail closed for this session.
            if (!_watchdogLost)
                Log.Write("Funded link watchdog did not run before this settlement; failing closed for this session.");
            _watchdogLost = true;
            _seq++;
            _prefixPaused = paused;
        }
        _postfixSeq = _seq;
        bool failClosed = _watchdogLost || _watchdogBroken || !_safetyInstalled;
        bool creditable = !paused && !_prefixPaused, debitable = !paused || !_prefixPaused;

        ApplyTopology();
        bool injectedThrow = false;
        try { Operate(server, endpoints, paused); }
        catch (Exception e) { Log.Write($"Operating power step failed (links keep running on the last demand): {e}"); }
        foreach (var link in Links.Values)
        {
            if (_seq < link.ArmedAt || !link.Want && !link.Ledger.NeedsNodes)
                continue;
            if (FaultInjection(server, link) is { } injection)
            {
                // This link misses its settlement (the watchdog must catch it next prefix). A throw is raised only
                // after every other link has settled, so one link's fault never leaves another unsettled.
                injectedThrow |= injection == "throw";
                continue;
            }
            try
            {
                if (failClosed && link.Ledger.Mode != FundedMode.Faulted && link.Ledger.NeedsNodes)
                    link.Ledger.Fault("watchdog unavailable");
                var (ptx, prx, present) = Observe(server, link);
                var (ready, txAllowed) = Prepare(link);
                var writes = link.Ledger.Settle(_seq, ptx, prx, creditable, debitable,
                    link.Want && link.Rejection is null && !failClosed && ready, present, txAllowed: txAllowed);
                Apply(server, link, writes);
                SyncTotals(link);
                if (creditable && link.Ledger.Mode == FundedMode.Active)
                    link.SessionTicks++;
                Report(link);
            }
            catch (Exception e)
            {
                // Zero both outputs now; the watchdog settles anything left unsettled next prefix.
                link.Ledger.Fault($"settlement error: {e.GetType().Name}");
                Log.Write($"Funded link {Short(link.Id)} settlement failed, zeroing outputs: {e}");
                try { Apply(server, link, new FundedWrites(0, 0)); } catch (Exception z) { Log.Write($"Zeroing failed: {z.Message}"); }
            }
        }
        // Injected faults escape to the SE2Core feature guard after all links settled.
        if (_killRequested)
            throw new InvalidOperationException("Injected link feature fault ([LPT KILL]).");
        if (injectedThrow)
            throw new InvalidOperationException("Injected settlement fault ([LPT THROW]).");
    }

    private static void Reset(Session server)
    {
        foreach (var link in Links.Values)
            if (link.Ledger.Buffer != 0 || link.Ledger.NeedsNodes)
                Log.Write($"Funded link {Short(link.Id)} dropped with the previous session (buffer discarded, never created). {link.Ledger.Summary()}");
        Links.Clear();
        Nodes.Clear();
        Ends.Clear();
        _session = server;
        _seq = 0;
        _postfixSeq = -1;
        _prefixPaused = _previousPrefixPaused = false;
        _watchdogLost = _watchdogBroken = _killRequested = false;
        _electricity = null;
    }

    /// <summary>
    /// Per-link inputs of this settlement: both endpoints running, TX allowed to draw. Also applies the player's output
    /// limit and the distance-based efficiency to the ledger.
    /// </summary>
    private static (bool Ready, bool TxAllowed) Prepare(Link link)
    {
        Endpoint? tx = link.TxBlock is { } t && Ends.TryGetValue(t, out var a) ? a : null;
        Endpoint? rx = link.RxBlock is { } r && Ends.TryGetValue(r, out var b) ? b : null;
        bool ready = tx?.Op.Ready == true && rx?.Op.Ready == true;
        var settings = link.TxBlock?.TryGet<FunctionalBlockComponent>() is { } block ? StateOf(block).Settings : TxSettings.Default(Balance);
        var config = new FundedConfig((long)(Balance.SnapOutput(settings.OutputKW) * Fx.One), Balance.EfficiencyRaw(tx?.DistanceM ?? Balance.MinDistanceM));
        if (config != link.Ledger.Config)
            link.Ledger.Reconfigure(config);

        bool protect = settings.ProtectBattery;
        if (protect != link.Protecting)
        {
            link.Protecting = protect;
            link.NextBatterySample = 0;
        }
        if (protect && _seq >= link.NextBatterySample)
        {
            link.NextBatterySample = _seq + BatterySampleTicks;
            link.ChargePct = link.TxSystem is { } system ? BatteryChargePct(system) : null;
        }
        bool limiting = link.Guard.Update(protect, link.ChargePct, settings.MinBatteryPct, Balance.BatteryResumeMarginPct);
        if (limiting != link.LoggedLimiting)
        {
            link.LoggedLimiting = limiting;
            Log.Write($"Funded link {Short(link.Id)} battery protection {(limiting ? $"limiting: charge {link.ChargePct:0.#} % below {settings.MinBatteryPct:0.#} %; TX draw stopped" : "released")}.");
        }
        return (ready, !limiting);
    }

    private static string? FaultInjection(Session server, Link link)
    {
#if LPT_RELEASE
        return null;   // release build: no name-triggered fault injection; the watchdog stays
#else
        if (!_allowFaultInjection || !link.Want || link.TxBlock?.TryGet<FunctionalBlockComponent>() is not { } tx)
            return null;
        string name = tx.DisplayName.RawText ?? "";
        // [LPT KILL]: every later settlement throws after settling all links, until SE2Core switches the link
        // feature off (5 errors). The watchdog alone must then retire every ledger and close every node.
        if (name.Contains("[LPT KILL]"))
        {
            if (!_killRequested) Log.Write($"FAULT INJECTION (kill link feature) requested by funded link {Short(link.Id)} at tick {_seq}. {link.Ledger.Summary()}");
            _killRequested = true;
            return null;
        }
        if (link.Injected || link.Ledger.Mode != FundedMode.Active)
            return null;
        string? kind = name.Contains("[LPT SKIP]") ? "skip" : name.Contains("[LPT THROW]") ? "throw" : null;
        if (kind is null)
            return null;
        link.Injected = true;
        Log.Write($"FAULT INJECTION ({kind}) on funded link {Short(link.Id)} at tick {_seq}. {link.Ledger.Summary()}");
        return kind;
#endif
    }

    /// <summary>Same-network and cycle guard over all wanted links, evaluated every settlement.</summary>
    private static void ApplyTopology()
    {
        var wanted = Wanted(null);
        var rejected = LinkGraph.Reject(wanted.Select(l => (l.Id, l.TxSystem!, l.RxSystem!)).Select(Networks()));
        foreach (var link in wanted)
        {
            var reason = rejected.GetValueOrDefault(link.Id);
            if (reason != link.Rejection)
                Log.Write(reason is null ? $"Funded link {Short(link.Id)} topology guard cleared."
                    : $"Funded link {Short(link.Id)} suspended by topology guard: {reason}.");
            link.Rejection = reason;
        }
    }

    /// <summary>Would this candidate be rejected if added after every currently wanted link?</summary>
    private static string? TopologyRejection(Guid id, ConveyorSystemComponent tx, ConveyorSystemComponent rx)
    {
        var candidates = Wanted(id).Select(l => (l.Id, l.TxSystem!, l.RxSystem!)).Append((id, tx, rx));
        return LinkGraph.Reject(candidates.Select(Networks())).GetValueOrDefault(id);
    }

    private static List<Link> Wanted(Guid? except) => Links.Values
        .Where(l => l.Want && l.Id != except && l.TxSystem is not null && l.RxSystem is not null).OrderBy(l => l.ArmedAt).ToList();

    /// <summary>Network identity: the stock connected-system set (all registered conveyor-system connections, a superset of electricity reachability).</summary>
    private static Func<(Guid Id, ConveyorSystemComponent Tx, ConveyorSystemComponent Rx), (Guid, int, int)> Networks()
    {
        var ids = new Dictionary<ConveyorSystemComponent, int>();
        int Net(ConveyorSystemComponent system)
        {
            if (ids.TryGetValue(system, out int id)) return id;
            id = ids.Count;
            foreach (var member in system.GetConnectedSystems()) ids[member] = id;
            ids[system] = id;
            return id;
        }
        return l => (l.Id, Net(l.Tx), Net(l.Rx));
    }

    private static (long Ptx, long Prx, bool RxPresent) Observe(Session server, Link link)
    {
        long ptx = link.TxNode is { } tx && server.Scene.IsEntityAlive(tx.Entity) && tx.TryGet<ResourceFlow>(out var txFlow)
            ? txFlow.CurrentFlow.RawValue : 0;
        if (link.RxNode is { } rx && server.Scene.IsEntityAlive(rx.Entity))
            return (ptx, rx.TryGet<ResourceFlow>(out var rxFlow) ? rxFlow.CurrentFlow.RawValue : 0, true);
        if (link.RxLost || link.RxNode is null)
            return (ptx, 0, true);
        link.RxLost = true;   // first observation of an unexpected loss: debit the last output once more
        Log.Write($"Funded link {Short(link.Id)} RX producer node vanished; debiting the last observed output once.");
        return (ptx, 0, false);
    }

    private static void Apply(Session server, Link link, FundedWrites writes)
    {
        if (server.IsUnloading)
            return;
        if (writes.Demand is { } demand && link.TxNode is { } tx && server.Scene.IsEntityAlive(tx.Entity))
            tx.GetWritePtr<ResourceNode>().MaxResourcesIn = new FixedPoint(demand);
        if (writes.Cap is { } cap && link.RxNode is { } rx && server.Scene.IsEntityAlive(rx.Entity))
            rx.GetWritePtr<ResourceNode>().MaxResourcesOut = new FixedPoint(cap);
    }

    private static void Report(Link link)
    {
        var l = link.Ledger;
        if (l.Mode != link.LoggedMode)
        {
            if (l.Mode == FundedMode.Active && link.LoggedMode is FundedMode.Idle or FundedMode.Faulted)
            {
                link.SessionTicks = 0;
                link.SessionBaseTx = l.EnergyTx;
                link.SessionBaseRx = l.Debit;
                link.SessionBaseLoss = l.Loss;
            }
            Log.Write($"Funded link {Short(link.Id)} {link.LoggedMode} -> {l.Mode}{(l.FaultReason is { } r && l.Mode == FundedMode.Faulted ? $" ({r})" : "")}. {l.Summary()}");
            link.LoggedMode = l.Mode;
        }
        else if (l.NeedsNodes && _seq >= link.NextLog)
        {
            link.NextLog = _seq + 60;
            Log.Write($"Funded link {Short(link.Id)} {l.Summary()}");
        }
    }

    private static DEntityContext? NodeFor(Session server, Entity block, Func<ResourceNode> create, ref bool created)
    {
        if (Nodes.TryGetValue(block, out var node) && server.Scene.IsEntityAlive(node.Entity))
            return node;
        node = create().AttachTo(block);
        Nodes[block] = node;
        created = true;
        return node;
    }

    private static StringId? Electricity()
    {
        if (_electricity is null && Singleton<DefinitionManager>.Instance.TryGetDefinition<ResourceTypeDefinition>(ElectricityGuid, out var definition))
            _electricity = definition.Name;
        return _electricity;
    }

    private static string Mw(long kwRaw) => (Fx.Dec(kwRaw) / 1000m).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
    private static string Short(Guid id) => id.ToString("N")[..8];
}
#endif
