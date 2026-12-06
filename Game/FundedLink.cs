#if DIRECTIONAL_POWER
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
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
    private static FundedConfig _config = FundedConfig.Create(5000, 1m);
    private static bool _allowFaultInjection;
    /// <summary>The link feature (settlement postfix). When it is off the watchdog retires and closes every node.</summary>
    internal static Feature? LinkFeature;
    private static bool _safetyInstalled, _safetyErrorLogged, _killRequested;

    private static readonly Dictionary<Guid, Link> Links = new();
    private static readonly Dictionary<Entity, DEntityContext> Nodes = new();
    private static Session? _session;
    private static long _seq, _postfixSeq;
    private static bool _prefixPaused, _previousPrefixPaused, _watchdogLost, _watchdogBroken;
    private static StringId? _electricity;

    private sealed class Link(Guid id)
    {
        public readonly Guid Id = id;
        public readonly FundedLedger Ledger = new(_config);
        public Entity? TxBlock, RxBlock;
        public DEntityContext? TxNode, RxNode;
        public ConveyorSystemComponent? TxSystem, RxSystem;
        public bool Want, RxLost, Injected;
        public string? Rejection;
        public long ArmedAt, NextLog;
        public int WatchdogLogs;
        public FundedMode LoggedMode;
    }

    internal static void Declare(Feature feature)
    {
        var path = Path.Combine(Path.GetDirectoryName(typeof(FundedLink).Assembly.Location)!, "directional-power.json");
        if (File.Exists(path))
        {
            using var config = JsonDocument.Parse(File.ReadAllText(path));
            var power = config.RootElement;
            _config = FundedConfig.Create(power.GetProperty("capacityKW").GetDecimal(), power.GetProperty("efficiency").GetDecimal());
            _allowFaultInjection = power.TryGetProperty("allowFaultInjection", out var faults) && faults.GetBoolean();
        }
        Log.Write(FormattableString.Invariant(
            $"Funded link (experimental): capacity {Fx.Kw(_config.RatedRaw)} kW, efficiency {Fx.Dec(_config.EfficiencyRaw)}, reserve {Fx.Kw(_config.Reserve)} kJ, target buffer {Fx.Kw(_config.Target)} kJ, TX consumer priority {FundedConfig.TxConsumerPriority}, RX producer priority {FundedConfig.RxProducerPriority}, fault injection {(_allowFaultInjection ? "ON" : "off")}."));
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
        if (!Nodes.Remove(block, out var node))
            return;
        if (server.Scene.IsEntityAlive(node.Entity))
            server.MarkEntityForClose(node.Entity);
        Log.Write($"Funded link node {node.Entity} closed: {reason}.");
    }

    /// <summary>Backup for removals the hook did not see: close nodes whose block is gone or staged.</summary>
    private static void Sweep(Session server)
    {
        List<Entity>? gone = null;
        foreach (var block in Nodes.Keys)
            if (!server.Scene.IsEntityAlive(block.DEntity) || !server.IsEntityInScene(block))
                (gone ??= new()).Add(block);
        if (gone is not null)
            foreach (var block in gone)
                CloseNode(server, block, "endpoint block no longer in scene (sweep)");
    }

    internal static string? PowerText(Guid id)
    {
        if (!Links.TryGetValue(id, out var link))
            return null;
        var l = link.Ledger;
        return FormattableString.Invariant(
            $"TX {Mw(l.LastTx)} MW · RX {Mw(-l.LastRx)} MW · buffer {Fx.Dec(l.Buffer):0.0} kJ · delivered {Fx.Dec(l.Debit) / 3600m:0.000} kWh · error {l.ConservationError}{(l.Mode == FundedMode.Faulted ? " · FAULT" : "")}");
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
                if (link.WatchdogLogs++ < 3 || _seq % 60 == 0)
                    Log.Write($"WATCHDOG: funded link {Short(link.Id)} publication {_seq - 1} was not settled; both outputs zeroed before this tick's solve. {link.Ledger.Summary()}");
            }
            Sweep(server);
            if (LinkFeature is not { On: true })
                CloseRetired(server);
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

    internal static void Tick(Session server, bool paused)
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
                var writes = link.Ledger.Settle(_seq, ptx, prx, creditable, debitable,
                    link.Want && link.Rejection is null && !failClosed, present);
                Apply(server, link, writes);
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
        _session = server;
        _seq = 0;
        _postfixSeq = -1;
        _prefixPaused = _previousPrefixPaused = false;
        _watchdogLost = _watchdogBroken = _killRequested = false;
        _electricity = null;
    }

    private static string? FaultInjection(Session server, Link link)
    {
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
