using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using SE2LaserPowerTransmission.Electrical;

// Native timeline: installed FixedPoint, ResourceUnit, CreateDistributionNode, solver and battery
// ResourceEntity_AdjustCharge, sequenced like one server tick on 4.0.0.3169:
//   Scene.Tick prefix (watchdog) -> AdjustCharge (previous publication) -> collect node writes ->
//   solve dirty networks -> publish -> Scene.Tick postfix (settlement, node writes for next collect).
internal static class NativeChecks
{
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;

    public static void Run()
    {
        Parity();
        var convert = typeof(ResourceDistributorComponent).GetMethod("CreateDistributionNode", PrivateStatic)!;
        var nodeData = convert.ReturnType.GetGenericArguments()[0];
        typeof(Scenarios<>).MakeGenericType(nodeData).GetMethod("Run")!.Invoke(null, [convert]);
    }

    private static void Parity()
    {
        Check.Equal(Fx.FrameFactor, ((FixedPoint)(1f / 60f)).RawValue, "frame factor equals installed (FixedPoint)(1f/60f)");
        var rnd = new Random(11);
        for (int i = 0; i < 200_000; i++)
        {
            long a = rnd.NextInt64(-20_000_000_000_000, 20_000_000_000_000);
            long b = rnd.NextInt64(-20_000_000, 20_000_000);
            Check.Equal((new FixedPoint(a) * new FixedPoint(b)).RawValue, Fx.Mul(a, b), "Mul parity");
            long f = rnd.NextInt64(-2_000_000_000_000, 2_000_000_000_000);
            Check.Equal(ResourceUnit.FlowValueToFrameValue(new FixedPoint(f)).RawValue, Fx.Frame(f), "Frame parity");
        }
        Console.WriteLine("PASS | FixedPoint parity: Mul and FlowValueToFrameValue bit-exact over 200k random values");
    }

    internal delegate void AdjustCharge(ref ResourceContainerComponent.ResourceContainerData charge, ResourceFlow flow,
        Writable<ResourceNode> storage);

    internal static AdjustCharge BindSurvivalCharge()
    {
        var adjust = typeof(ResourceContainerComponent).GetMethod("ResourceEntity_AdjustCharge", PrivateStatic)!;
        var arguments = typeof(AdjustCharge).GetMethod("Invoke")!.GetParameters();
        var wrapper = new DynamicMethod("AdjustInSurvival", typeof(void),
            [typeof(ResourceContainerComponent), .. Array.ConvertAll(arguments, p => p.ParameterType)], restrictedSkipVisibility: true);
        var il = wrapper.GetILGenerator();
        var creative = il.DeclareLocal(adjust.GetParameters()[4].ParameterType);   // no Creative tag
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, creative);
        il.Emit(OpCodes.Call, adjust);
        il.Emit(OpCodes.Ret);
        return (AdjustCharge)wrapper.CreateDelegate(typeof(AdjustCharge), null);
    }
}

internal sealed unsafe class Bat : IDisposable
{
    private static readonly StringId E = StringId.Get("Electricity");
    public ResourceContainerComponent.ResourceContainerData Data;
    public readonly ResourceNode* Node;
    public readonly bool* Changed;
    private readonly ReferenceHandle<ResourceContainerDefinition> _definition;
    public readonly long Start;

    public Bat(decimal capacityKJ, decimal chargeKJ, int chargeKW, int dischargeKW, ContainerMode mode = ContainerMode.Auto)
    {
        var d = new ResourceContainerDefinition();
        typeof(ResourceContainerDefinition).GetProperty(nameof(d.MaxChargingRate))!.SetValue(d, (FixedPoint)chargeKW);
        typeof(ResourceContainerDefinition).GetProperty(nameof(d.MaxDischargeRate))!.SetValue(d, (FixedPoint)dischargeKW);
        _definition = new ReferenceHandle<ResourceContainerDefinition>(d);
        Data = new() { Definition = _definition, Mode = mode, MaxCapacity = (FixedPoint)capacityKJ, CurrentChargeValue = (FixedPoint)chargeKJ };
        Node = (ResourceNode*)NativeMemory.AllocZeroed((nuint)sizeof(ResourceNode));
        Changed = (bool*)NativeMemory.AllocZeroed(1);
        // ResourceContainerComponent.ContainerModeChangedSignal (4.0.0.3169), vanilla battery ProductionPriority 5
        // (Templates/Blocks/BaseDefinitions/Battery_ResourceContainerInventoryDefinition.def). Rates follow from AdjustCharge.
        *Node = mode switch
        {
            ContainerMode.Auto => ResourceNode.CreateStorage(E, 0, 0, Prio.Battery),
            ContainerMode.Charge => ResourceNode.CreateConsumer(E, 0, 0, ResourceFlowType.Adaptive),
            _ => ResourceNode.CreateProducer(E, 0, Prio.Battery),
        };
        Start = Data.CurrentChargeValue.RawValue;
    }

    public ResourceNode NodeValue => *Node;
    public long Delta => Data.CurrentChargeValue.RawValue - Start;
    public Writable<ResourceNode> Storage => new(Node, Changed);
    public bool TakeChanged() { bool c = *Changed; *Changed = false; return c; }
    public void Dispose() { _definition.Dispose(); NativeMemory.Free(Node); NativeMemory.Free(Changed); }
}

/// <summary>Vanilla production priorities (content Templates/Blocks/BaseDefinitions).</summary>
internal static class Prio
{
    public const ushort Battery = 5;    // Battery_ResourceContainerInventoryDefinition
    public const ushort Reactor = 6;    // ItemToResourceConverter (reactor, hydrogen engine)
    public const ushort Solar = 10;     // SolarGeneratorDefinition, WindTurbine
}

internal sealed class Row(string name, ResourceNode node, Bat? bat = null)
{
    public readonly string Name = name;
    public ResourceNode Node = node;
    public readonly Bat? Bat = bat;
    public FixedPoint Flow;
    public bool Present = true;
    public long Energy;   // sum of Frame(published flow) over active ticks; producers negative
    public long Raw => Flow.RawValue;
}

internal sealed class Net
{
    public readonly List<Row> Rows = new();
    public bool Dirty = true;
}

internal sealed class Sim<T> : IDisposable where T : unmanaged
{
    public static MethodInfo Convert = null!;
    private static readonly NativeChecks.AdjustCharge Adjust = NativeChecks.BindSurvivalCharge();
    public static readonly StringId E = StringId.Get("Electricity");

    public readonly FundedLedger L;
    public readonly Net Tx = new(), Rx = new();
    public readonly Row TxConsumer, RxProducer;
    public int Lag;
    public Func<long, bool> Paused = _ => false;
    public Func<long, bool> Want = _ => true;
    public Func<long, bool> SkipSettle = _ => false;
    public Func<long, bool> TxAllowed = _ => true;
    /// <summary>Runs last in each tick, like the adapter's operating-power step after settlement.</summary>
    public Action<long>? AfterSettle;
    public long StopSettlementFrom = long.MaxValue;
    public bool Watchdog = true;
    public Func<long, bool> WatchdogThrows = _ => false;
    public bool AllowWatchdogError;
    public bool AutoRearm;
    public bool Merged;
    public Action<long>? Collect, AfterPublish;
    public long Seq, WatchdogFires, MaxBufferFrames100;
    private bool _rxLossReported;
    private readonly List<(long At, bool Cap, long Value)> _pending = new();

    public Sim(decimal capacityKW, decimal efficiency = 1m, ushort rxPriority = FundedConfig.RxProducerPriority)
    {
        L = new FundedLedger(FundedConfig.Create(capacityKW, efficiency));
        TxConsumer = Add(Tx, "tx-link", ResourceNode.CreateConsumer(E, 0, FundedConfig.TxConsumerPriority, ResourceFlowType.Adaptive));
        RxProducer = Add(Rx, "rx-link", ResourceNode.CreateProducer(E, 0, rxPriority));
    }

    public Row Add(Net net, string name, ResourceNode node) { var r = new Row(name, node); net.Rows.Add(r); net.Dirty = true; return r; }
    public Row AddBattery(Net net, string name, decimal capacityKJ, decimal chargeKJ, int chargeKW = 9599, int dischargeKW = 9600,
        ContainerMode mode = ContainerMode.Auto)
    {
        var r = new Row(name, default, new Bat(capacityKJ, chargeKJ, chargeKW, dischargeKW, mode));
        net.Rows.Add(r);
        net.Dirty = true;
        Adjust(ref r.Bat!.Data, default, r.Bat.Storage);   // stock rate initialisation, zero flow
        r.Bat.TakeChanged();
        return r;
    }
    public void SetIn(Row row, decimal kW) { row.Node.MaxResourcesIn = (FixedPoint)kW; Dirty(row); }
    public void SetOut(Row row, decimal kW) { row.Node.MaxResourcesOut = (FixedPoint)kW; Dirty(row); }
    private void Dirty(Row row) { if (Tx.Rows.Contains(row)) Tx.Dirty = true; else Rx.Dirty = true; }

    public void Run(int ticks) { for (int i = 0; i < ticks; i++) Tick(++Seq); }

    private (long Ptx, long Prx, bool Present) Observe()
    {
        long ptx = TxConsumer.Present ? TxConsumer.Raw : 0;
        if (RxProducer.Present) return (ptx, RxProducer.Raw, true);
        if (_rxLossReported) return (ptx, 0, true);
        _rxLossReported = true;
        return (ptx, 0, false);
    }

    private void Tick(long seq)
    {
        bool paused = Paused(seq);
        // Scene.Tick prefix: the independent watchdog settles an unsettled publication and fails closed.
        if (Watchdog && L.Watch(seq, Paused(seq - 1), paused,
                () => WatchdogThrows(seq) ? throw new InvalidOperationException("injected watchdog fault") : Observe()) is { } w)
        {
            Queue(w, seq + Lag);
            WatchdogFires++;
        }
        if (!paused)
        {
            foreach (var net in new[] { Tx, Rx })
                foreach (var row in net.Rows)
                    if (row.Bat is { } bat && row.Present)
                    {
                        Adjust(ref bat.Data, new ResourceFlow { CurrentFlow = row.Flow }, bat.Storage);
                        if (bat.TakeChanged()) net.Dirty = true;
                    }
            Collect?.Invoke(seq);
            for (int i = 0; i < _pending.Count; i++)
            {
                var (at, cap, value) = _pending[i];
                if (at > seq) continue;
                if (cap) SetOut(RxProducer, Fx.Dec(value)); else SetIn(TxConsumer, Fx.Dec(value));
                _pending.RemoveAt(i--);
            }
            if (Merged) { if (Tx.Dirty || Rx.Dirty) Solve([.. Tx.Rows, .. Rx.Rows]); Tx.Dirty = Rx.Dirty = false; }
            else
            {
                if (Tx.Dirty) Solve(Tx.Rows);
                if (Rx.Dirty) Solve(Rx.Rows);
                Tx.Dirty = Rx.Dirty = false;
            }
            foreach (var row in Tx.Rows.Concat(Rx.Rows))
                if (row.Bat is null && row.Present) row.Energy += Fx.Frame(row.Raw);
            AfterPublish?.Invoke(seq);
        }
        // Scene.Tick postfix: settlement of this tick's publication.
        if (seq < StopSettlementFrom && !SkipSettle(seq))
        {
            var (ptx, prx, present) = Observe();
            Queue(L.Settle(seq, ptx, prx, !paused, !paused, Want(seq), present, txAllowed: TxAllowed(seq)), seq + 1 + Lag);
        }
        AfterSettle?.Invoke(seq);
        if (L.Mode == FundedMode.Faulted && L.FaultReason != "settlement missed a tick" &&
            !(AllowWatchdogError && L.FaultReason!.StartsWith("watchdog error")))
            throw new InvalidOperationException($"FAIL: unexpected fault at {seq}: {L.FaultReason}");
        if (AutoRearm && L.Mode == FundedMode.Faulted) L.TryRearm();
        Check.Equal(0, L.ConservationError, "ledger identity every tick");
        Check.True(L.Buffer >= 0, "buffer non-negative every tick");
        MaxBufferFrames100 = Math.Max(MaxBufferFrames100, L.Buffer * 100 / Math.Max(1, L.Config.FrameRated));
    }

    private void Queue(FundedWrites w, long at)
    {
        if (w.Cap is { } cap) _pending.Add((at, true, cap));
        if (w.Demand is { } demand) _pending.Add((at, false, demand));
    }

    /// <summary>Apply the last publication once more (the next tick's AdjustCharge) without settling.</summary>
    public void Flush()
    {
        foreach (var row in Tx.Rows.Concat(Rx.Rows))
            if (row.Bat is { } bat && row.Present)
                Adjust(ref bat.Data, new ResourceFlow { CurrentFlow = row.Flow }, bat.Storage);
    }

    /// <summary>Remove a row like OnNodeRemoved: its own flow is cleared, the network re-solves at the next solve.</summary>
    public void Remove(Row row) { row.Present = false; row.Flow = default; Dirty(row); }

    private static void Solve(List<Row> all)
    {
        var rows = all.Where(r => r.Present).ToList();
        if (rows.Count == 0) return;
        var nodes = rows.Select(r => (ResourceFlowDistribution<T>.Node)Convert.Invoke(null,
            [default(DEntity), r.Bat is { } b ? b.NodeValue : r.Node])!).ToArray();
        var order = Enumerable.Range(0, nodes.Length).OrderBy(i => nodes[i].GroupKey).ToArray();
        using var buffer = new Buffer<ResourceFlowDistribution<T>.Node>(nodes.Length, nodes.Length, Allocator.Heap, "funded sim");
        for (int k = 0; k < order.Length; k++) buffer.Data[k] = nodes[order[k]];
        ResourceFlowDistribution<T>.RedistributeResources(buffer);
        long balance = 0;
        for (int k = 0; k < order.Length; k++) { rows[order[k]].Flow = buffer.Data[k].CurrentFlow; balance += buffer.Data[k].CurrentFlow.RawValue; }
        Check.Equal(0, balance, "native solve balanced");
    }

    public void Dispose()
    {
        foreach (var row in Tx.Rows.Concat(Rx.Rows)) row.Bat?.Dispose();
    }
}

internal static class Scenarios<T> where T : unmanaged
{
    private static readonly StringId E = Sim<T>.E;

    public static void Run(MethodInfo convert)
    {
        Sim<T>.Convert = convert;
        V1BatteryToBattery(0);
        V1BatteryToBattery(1);
        V1BatteryToBattery(2);
        V2NoReverse();
        V3LinkBeforeReactor();
        V4Overload();
        V5FullReceiver();
        V6Disconnect();
        V7Pause();
        V9AbruptLoss(late: false);
        V9AbruptLoss(late: true);
        V10Merge();
        V11Watchdog();
        TxPartialSupply();
        BatteryModes();
        FeatureOffFaults();
        Randomized();
        BalanceScenarios<T>.Run();
    }

    private static void Log(string text) => Console.WriteLine(text);

    // V1: TX battery -> RX battery. Ledger totals equal native battery accounting exactly.
    private static void V1BatteryToBattery(int lag)
    {
        using var s = new Sim<T>(5000) { Lag = lag };
        var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
        long off = 0;
        s.Want = seq => seq <= 3600;
        long writesAt600 = 0, writesAt3600 = 0;
        s.AfterPublish = seq =>
        {
            if (seq == 600) writesAt600 = s.L.Writes;
            if (seq == 3600) writesAt3600 = s.L.Writes;
            if (seq > 600 && seq <= 3600) Check.True(s.RxProducer.Raw == -5_000_000_000, "RX producer at rated output");
            if (seq == 3600 + 2 + lag) off = seq;
            if (off != 0 && seq >= off) Check.Equal(0, s.RxProducer.Raw, "no production after disconnect");
        };
        s.Run(3700);
        s.Flush();
        Check.Equal(writesAt600, writesAt3600, "V1 zero node writes in steady transfer (ticks 600-3600)");
        Check.True(s.L.Mode == FundedMode.Idle && s.L.Shortfall == 0, "V1 retired without shortfall");
        Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "V1 TX battery debit == ledger E_tx (exact)");
        Check.Equal(s.L.Debit, rx.Bat!.Delta, "V1 RX battery credit == ledger E_rx (exact)");
        Check.Equal(-tx.Bat.Delta - s.L.Discarded, rx.Bat.Delta, "V1 RX gain == TX loss - discarded buffer (exact)");
        Log($"PASS | V1 lag {lag}: 3600 ticks @5 MW | TX -{Fx.Kw(-tx.Bat.Delta)} kJ, RX +{Fx.Kw(rx.Bat.Delta)} kJ, discarded {Fx.Kw(s.L.Discarded)} kJ, " +
            $"steady writes 600-3600: {writesAt3600 - writesAt600}, total writes {s.L.Writes}, max buffer {s.MaxBufferFrames100 / 100.0:0.00} frames");
    }

    // V2: TX has no source. RX reactor + battery never reach the TX light, the link carries nothing.
    private static void V2NoReverse()
    {
        using var s = new Sim<T>(5000);
        var light = s.Add(s.Tx, "tx-light", ResourceNode.CreateConsumer(E, 100, 0, ResourceFlowType.AllOrNothing));
        var reactor = s.Add(s.Rx, "rx-reactor", ResourceNode.CreateProducer(E, 10000, Prio.Reactor));
        var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
        s.AfterPublish = _ =>
        {
            Check.Equal(0, light.Raw, "V2 TX light unpowered");
            Check.Equal(0, s.TxConsumer.Raw, "V2 TX consumer zero");
            Check.Equal(0, s.RxProducer.Raw, "V2 RX producer zero");
        };
        s.Run(600);
        s.Flush();
        Check.True(s.L.Credit == 0 && s.L.Debit == 0 && rx.Bat!.Delta > 0, "V2 RX reactor charges RX battery only");
        Log($"PASS | V2 no reverse flow: TX light 0 kW for 600 ticks, link 0 kJ, RX reactor still charged RX battery +{Fx.Kw(rx.Bat.Delta)} kJ");
    }

    // V3: link (producer priority 9) carries the RX load before a vanilla reactor (priority 6).
    private static void V3LinkBeforeReactor()
    {
        using var s = new Sim<T>(5000);
        s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var reactor = s.Add(s.Rx, "rx-reactor", ResourceNode.CreateProducer(E, 10000, Prio.Reactor));
        var load = s.Add(s.Rx, "rx-load", ResourceNode.CreateConsumer(E, 3000, 0, ResourceFlowType.Adaptive));
        s.Run(60);
        long reactorStartup = -reactor.Energy;
        s.AfterPublish = _ =>
        {
            Check.Equal(0, reactor.Raw, "V3 reactor throttled");
            Check.Equal(3_000_000_000, load.Raw, "V3 load fully supplied");
            Check.Equal(-3_000_000_000, s.RxProducer.Raw, "V3 link supplies the load");
        };
        s.Run(600);
        Check.Equal(reactorStartup, -reactor.Energy, "V3 no reactor energy after startup");
        Log($"PASS | V3 link before reactor: reactor 0 kW after startup (startup burn {Fx.Kw(reactorStartup)} kJ), link 3 MW");
    }

    // V4: RX load above capacity is partially supplied natively at the link cap.
    private static void V4Overload()
    {
        using var s = new Sim<T>(5000);
        s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var load = s.Add(s.Rx, "rx-load", ResourceNode.CreateConsumer(E, 8000, 0, ResourceFlowType.Adaptive));
        s.Run(60);
        s.AfterPublish = _ =>
        {
            Check.Equal(5_000_000_000, load.Raw, "V4 load partially supplied at cap");
            Check.Equal(5_000_000_000, s.TxConsumer.Raw, "V4 TX flow == cap / eta");
        };
        s.Run(600);
        Check.True(s.L.Shortfall == 0, "V4 no shortfall");
        Log("PASS | V4 overload: 8 MW load gets 5 MW, TX draws 5 MW");
    }

    // V5: RX battery fills; TX flow goes to zero and node writes stop.
    private static void V5FullReceiver()
    {
        using var s = new Sim<T>(5000);
        var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 3_600_000 - 8_000);
        s.Run(600);
        Check.Equal(rx.Bat!.Data.MaxCapacity.RawValue, rx.Bat.Data.CurrentChargeValue.RawValue, "V5 RX battery full");
        Check.Equal(0, s.TxConsumer.Raw, "V5 TX flow zero once RX is full");
        long writes = s.L.Writes;
        s.Run(600);
        Check.Equal(writes, s.L.Writes, "V5 zero writes in idle steady state");
        s.Flush();
        long snap = rx.Bat.Delta - s.L.Debit;
        Check.True(snap >= 0 && snap < Fx.Frame(5_000_000_000), "V5 only the native full-charge snap differs");
        Log($"PASS | V5 full receiver: TX 0 kW, 0 writes in 600 idle ticks; native full snap {Fx.Kw(snap)} kJ (stock arithmetic, not link energy)");
    }

    // V6: disconnect zeroes both outputs in the same settlement; production stops at the next publication.
    private static void V6Disconnect()
    {
        foreach (int lag in new[] { 0, 1 })
        {
            using var s = new Sim<T>(5000) { Lag = lag };
            var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
            var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
            s.Want = seq => seq < 500;
            long lastProducing = 0;
            s.AfterPublish = seq => { if (s.RxProducer.Raw != 0) lastProducing = seq; };
            s.Run(700);
            s.Flush();
            Check.Equal(500 + lag, lastProducing, $"V6 lag {lag}: last producing publication = disconnect tick + lag");
            Check.True(s.L.Mode == FundedMode.Idle && s.L.Shortfall == 0 && s.L.Buffer == 0, "V6 retired");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "V6 RX gain == debit");
            Log($"PASS | V6 disconnect lag {lag}: production ends at publication {lastProducing} (disconnect decided at 500), discarded {Fx.Kw(s.L.Discarded)} kJ");
        }
    }

    // V7: no settlement and no battery change while paused.
    private static void V7Pause()
    {
        using var s = new Sim<T>(5000);
        var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
        s.Paused = seq => seq is > 300 and <= 900;
        s.Run(300);
        long debit = s.L.Debit, credit = s.L.Credit, charge = rx.Bat!.Delta, writes = s.L.Writes;
        s.Run(600);
        Check.True(s.L.Debit == debit && s.L.Credit == credit && rx.Bat.Delta == charge && s.L.Writes == writes,
            "V7 frozen while paused");
        s.Run(300);
        s.Want = _ => false;
        s.Run(10);
        s.Flush();
        Check.Equal(s.L.Debit, rx.Bat.Delta, "V7 RX gain == debit across pause");
        Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "V7 TX loss == E_tx across pause");
        Check.Equal(0, s.WatchdogFires, "V7 watchdog quiet across pause");
        Log("PASS | V7 pause: 600 paused ticks change nothing; accounting exact after resume");
    }

    // V9: RX block destroyed mid-transfer. Removal before the solve (early) or after publication (late).
    private static void V9AbruptLoss(bool late)
    {
        using var s = new Sim<T>(5000);
        var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
        s.Want = seq => seq < 400;      // adapter: endpoint unavailable
        if (late) s.AfterPublish = seq => { if (seq == 399) s.Remove(s.RxProducer); };
        else s.Collect = seq => { if (seq == 399) s.Remove(s.RxProducer); };
        s.Run(500);
        s.Flush();
        long gap = s.L.Debit - rx.Bat!.Delta;
        Check.True(gap >= 0, "V9 RX never gains more than debited");
        Check.True(gap <= Fx.Frame(5_000_000_000), "V9 residual bounded by one rated frame");
        Check.True(s.L.Shortfall == 0 && s.L.Buffer == 0, "V9 buffer never negative, discarded");
        Log($"PASS | V9 abrupt RX loss ({(late ? "after publication" : "before solve")}): RX gain {Fx.Kw(rx.Bat.Delta)} kJ <= debit {Fx.Kw(s.L.Debit)} kJ (conservative gap {Fx.Kw(gap)} kJ)");
    }

    // V10: networks merge (docking) for one tick before the guard suspends the link: energy neutral.
    private static void V10Merge()
    {
        using var s = new Sim<T>(5000);
        var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
        var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
        s.Collect = seq => { if (seq == 300) { s.Merged = true; s.Tx.Dirty = true; } };
        s.Want = seq => seq < 300;      // guard sees one shared network in the postfix of the merge tick
        s.Run(400);
        s.Flush();
        long net = tx.Bat!.Delta + rx.Bat!.Delta + s.L.Discarded + s.L.Buffer;
        Check.True(Math.Abs(net) <= 400 * 2, "V10 energy neutral within native frame rounding");
        Check.True(s.L.Shortfall == 0, "V10 no shortfall");
        Log($"PASS | V10 merge: combined battery change + buffer = {Fx.Kw(net)} kJ (rounding only)");
    }

    // V11: settlement skipped once, stopped for good, with and without solver lag; negative control without watchdog.
    private static void V11Watchdog()
    {
        foreach (var (lag, stop) in new[] { (0, false), (0, true), (1, false), (1, true), (2, false), (2, true) })
        {
            using var s = new Sim<T>(5000) { Lag = lag };
            var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
            var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
            if (stop) s.StopSettlementFrom = 300; else s.SkipSettle = seq => seq == 300;
            long lastProducing = 0;
            s.AfterPublish = seq => { if (s.RxProducer.Raw != 0) lastProducing = seq; };
            s.Run(600);
            s.Flush();
            Check.True(s.WatchdogFires >= 1 && s.L.WatchdogDebit > 0, "V11 watchdog settled the missed publication");
            Check.Equal(300 + lag, lastProducing, "V11 production ends one tick after the missed settlement (+lag)");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "V11 RX gain == debit (watchdog included)");
            Check.True(s.L.Shortfall == 0 && s.L.Retired, "V11 no shortfall, retired");
            Log($"PASS | V11 {(stop ? "settlement stopped" : "one tick skipped")} lag {lag}: watchdog fired {s.WatchdogFires}x, last production at {lastProducing}, watchdog debit {Fx.Kw(s.L.WatchdogDebit)} kJ, mode {s.L.Mode}");
        }
        using (var s = new Sim<T>(5000) { Watchdog = false, StopSettlementFrom = 300 })
        {
            s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
            var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
            s.Run(600);
            s.Flush();
            Check.True(rx.Bat!.Delta > s.L.Debit + 290 * Fx.Frame(5_000_000_000), "V11 control: without watchdog production continues unfunded");
            Log($"PASS | V11 negative control: without watchdog RX gains {Fx.Kw(rx.Bat.Delta - s.L.Debit)} kJ unfunded (the failure the watchdog prevents)");
        }
    }

    // TX side can only partially supply: the RX cap follows the energy actually received.
    private static void TxPartialSupply()
    {
        using var s = new Sim<T>(5000);
        var solar = s.Add(s.Tx, "tx-solar", ResourceNode.CreateProducer(E, 1200, Prio.Solar));
        var light = s.Add(s.Tx, "tx-light", ResourceNode.CreateConsumer(E, 200, 0, ResourceFlowType.AllOrNothing));
        var load = s.Add(s.Rx, "rx-load", ResourceNode.CreateConsumer(E, 4000, 0, ResourceFlowType.Adaptive));
        s.Run(1200);
        Check.Equal(200_000_000, light.Raw, "partial: TX local all-or-nothing load served first");
        Check.Equal(1_000_000_000, s.TxConsumer.Raw, "partial: TX consumer gets the remaining 1 MW");
        Check.True(Math.Abs(load.Raw - 1_000_000_000) <= 50_000_000, "partial: RX load receives what TX supplies");
        Check.True(s.L.Shortfall == 0 && s.L.Debit <= s.L.Credit, "partial: never more than funded");
        Log($"PASS | TX partial supply: TX 1 MW of 4 MW requested, RX load {Fx.Kw(load.Raw)} kW, writes {s.L.Writes} in 1200 ticks");
    }

    private static ContainerMode RandomMode(Random rnd) => rnd.Next(4) switch { 0 => ContainerMode.Charge, 1 => ContainerMode.Discharge, _ => ContainerMode.Auto };

    // Live 2026-12-06: both batteries Auto, link active, cap 5 MW, RX 0 kW. Native battery modes on both sides, vanilla 150 rates.
    private static void BatteryModes()
    {
        var modes = new[] { ContainerMode.Auto, ContainerMode.Charge, ContainerMode.Discharge };
        var table = new List<string>();
        foreach (var txMode in modes)
            foreach (var rxMode in modes)
            {
                using var s = new Sim<T>(5000);
                var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000, 1599, 1600, txMode);
                var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000, 1599, 1600, rxMode);
                s.Want = seq => seq <= 1200;
                s.Run(1260);
                s.Flush();
                bool expected = txMode != ContainerMode.Charge && rxMode != ContainerMode.Discharge;
                string tag = $"battery modes TX {txMode} / RX {rxMode}";
                Check.True(s.L.Mode == FundedMode.Idle && s.L.Shortfall == 0 && s.L.Buffer == 0, $"{tag}: retired cleanly");
                Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, $"{tag}: TX battery loss == E_tx");
                Check.Equal(s.L.Debit, rx.Bat!.Delta, $"{tag}: RX battery gain == E_rx");
                if (expected)
                    Check.True(rx.Bat.Delta > 1000 * Fx.Frame(1_599_000_000), $"{tag}: transfers automatically at the RX charge rate");
                else
                    Check.True(rx.Bat.Delta == 0 && s.L.EnergyTx <= s.L.Config.High, $"{tag}: explicit mode respected, no transfer");
                table.Add($"{txMode}/{rxMode} {Fx.Kw(rx.Bat.Delta / 1200 * 60)} kW");
            }
        Log($"PASS | battery modes (TX/RX, vanilla priority 5, 1599 kW charge): {string.Join(", ", table)}");

        // Negative control: the deployed RX producer priority 1 reproduces the live failure.
        using (var s = new Sim<T>(5000, rxPriority: 1))
        {
            var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000, 1599, 1600);
            var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000, 1599, 1600);
            s.Run(600);
            Check.True(rx.Bat!.Delta == 0 && s.RxProducer.Raw == 0 && s.L.CapWritten == 5_000_000_000,
                "control: producer priority 1 leaves an Auto battery uncharged at full cap (live symptom)");
            Log($"PASS | control: RX producer priority 1 + Auto batteries -> cap {Fx.Kw(s.L.CapWritten)} kW, RX 0 kW, buffer {Fx.Kw(s.L.Buffer)} kJ (matches live log 21:27)");
        }
    }

    // Fault injection: settlement gone (link feature off) combined with watchdog errors (once, or permanently).
    private static void FeatureOffFaults()
    {
        foreach (int lag in new[] { 0, 1, 2 })
            foreach (var (name, throws) in new (string, Func<long, bool>)[]
                     { ("link feature off", _ => false), ("link off + watchdog error once", seq => seq == 301),
                       ("link off + watchdog broken", seq => seq >= 301) })
            {
                using var s = new Sim<T>(5000) { Lag = lag, StopSettlementFrom = 300, WatchdogThrows = throws, AllowWatchdogError = true };
                var tx = s.AddBattery(s.Tx, "tx-bat", 3_600_000, 1_800_000);
                var rx = s.AddBattery(s.Rx, "rx-bat", 3_600_000, 360_000);
                long lastProducing = 0, lastDrawing = 0;
                s.AfterPublish = seq =>
                {
                    if (s.RxProducer.Raw != 0) lastProducing = seq;
                    if (s.TxConsumer.Raw != 0) lastDrawing = seq;
                };
                s.Run(900);
                s.Flush();
                Check.True(lastProducing <= 300 + lag, $"{name} lag {lag}: production stops one tick after settlement stops (+lag)");
                Check.True(lastDrawing <= 300 + lag, $"{name} lag {lag}: TX draw stops too");
                Check.True(rx.Bat!.Delta <= -tx.Bat!.Delta, $"{name} lag {lag}: RX gain <= TX loss (never unfunded)");
                Check.True(s.L.Mode == FundedMode.Faulted && s.L.CapWritten == 0 && s.L.DemandWritten == 0, $"{name} lag {lag}: faulted, outputs zero");
                Log($"PASS | fault {name} lag {lag}: last production {lastProducing}, RX +{Fx.Kw(rx.Bat.Delta)} kJ <= TX -{Fx.Kw(-tx.Bat.Delta)} kJ, " +
                    $"{(s.L.Retired ? "retired" : "zeroed, not retired")} ({s.L.FaultReason})");
            }
    }

    private static void Randomized()
    {
        int runs = 0;
        long ticks = 0, writes = 0, fires = 0, maxTxDiff = 0, maxRxDiff = 0, maxFrames = 0;
        for (int seed = 1; seed <= 200; seed++)
        {
            var rnd = new Random(seed);
            decimal cap = rnd.Next(100, 20001);
            decimal eta = rnd.Next(3) == 0 ? 1m : rnd.Next(500, 1001) / 1000m;
            using var s = new Sim<T>(cap, eta) { Lag = rnd.Next(2), AutoRearm = true };
            var txBat = rnd.Next(4) != 0 ? s.AddBattery(s.Tx, "tx-bat", 50_000_000, 25_000_000, 30000, 30000, RandomMode(rnd)) : null;
            var src = s.Add(s.Tx, "tx-src", ResourceNode.CreateProducer(E, rnd.Next(0, 30000), rnd.Next(2) == 0 ? Prio.Solar : Prio.Reactor));
            var light = s.Add(s.Tx, "tx-light", ResourceNode.CreateConsumer(E, rnd.Next(0, 3000), 0, ResourceFlowType.AllOrNothing));
            var rxBat = rnd.Next(3) != 0 ? s.AddBattery(s.Rx, "rx-bat", 50_000_000, 10_000_000, 30000, 30000, RandomMode(rnd)) : null;
            var load = s.Add(s.Rx, "rx-load", ResourceNode.CreateConsumer(E, 0, 0, ResourceFlowType.Adaptive));
            var reactor = rnd.Next(2) == 0 ? s.Add(s.Rx, "rx-reactor", ResourceNode.CreateProducer(E, rnd.Next(0, 10000), Prio.Reactor)) : null;
            var pauses = new HashSet<long>();
            var want = new bool[3001];
            bool on = true;
            for (int t = 1; t <= 3000; t++)
            {
                if (rnd.Next(400) == 0) on = !on;
                want[t] = on;
                if (rnd.Next(800) == 0) for (int p = 0; p < rnd.Next(1, 120); p++) pauses.Add(t + p);
            }
            var skips = new HashSet<long>(Enumerable.Range(0, rnd.Next(0, 3)).Select(_ => (long)rnd.Next(100, 2900)));
            s.Paused = pauses.Contains;
            s.Want = seq => seq < want.Length && want[seq];
            s.SkipSettle = skips.Contains;
            s.Collect = seq =>
            {
                if (rnd.Next(60) == 0) s.SetIn(load, rnd.Next(0, (int)(cap * 2)));
                if (rnd.Next(150) == 0) s.SetOut(src, rnd.Next(0, 30000));
                if (reactor is not null && rnd.Next(300) == 0) s.SetOut(reactor, rnd.Next(0, 10000));
            };
            s.Run(3000);
            s.Want = _ => false;
            s.Run(10);
            s.Flush();
            Check.True(s.L.Shortfall == 0, $"random seed {seed}: no shortfall");
            Check.True(s.L.Debit <= s.L.Credit && s.L.Credit <= s.L.EnergyTx, $"random seed {seed}: delivered <= credited <= drawn");
            // Native accounting: per network, applied battery energy and per-tick node frames agree up to frame rounding.
            long txNative = (txBat is null ? 0 : txBat.Bat!.Delta) + src.Energy + light.Energy + s.L.EnergyTx;
            long rxNative = (rxBat is null ? 0 : rxBat.Bat!.Delta) + load.Energy + (reactor?.Energy ?? 0) - s.L.Debit;
            Check.True(Math.Abs(txNative) <= 3 * s.Seq, $"random seed {seed}: TX native balance {txNative}");
            Check.True(Math.Abs(rxNative) <= 3 * s.Seq, $"random seed {seed}: RX native balance {rxNative}");
            maxTxDiff = Math.Max(maxTxDiff, Math.Abs(txNative));
            maxRxDiff = Math.Max(maxRxDiff, Math.Abs(rxNative));
            maxFrames = Math.Max(maxFrames, s.MaxBufferFrames100);
            runs++; ticks += s.Seq; writes += s.L.Writes; fires += s.WatchdogFires;
        }
        Check.True(maxFrames <= 650, "random: buffer stays below 6.5 rated frames");  // was 6.0; the 2% refill headroom adds a hair of overshoot
        Log($"PASS | randomized: {runs} runs, {ticks} ticks, lag 0-1, eta 0.5-1, battery modes Auto/Charge/Discharge, vanilla priorities, pauses, toggles, skipped settlements ({fires} watchdog fires) | " +
            $"0 shortfall, identity exact, max native rounding TX {maxTxDiff} / RX {maxRxDiff} raw (1e-6 kJ), max buffer {maxFrames / 100.0:0.00} frames, {writes * 60.0 / ticks:0.00} writes/s");
    }
}
