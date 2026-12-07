using System.Reflection;
using System.Runtime.Loader;
using SE2LaserPowerTransmission.Electrical;

// Offline checks for the funded directional link.
// Pure ledger/controller/topology assertions need no game; the parity and native timeline parts
// execute the installed FixedPoint, ResourceUnit, solver and battery charge body from Game2.
if (args.Length != 1)
    throw new ArgumentException("Pass the installed Game2 directory.");
var game = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var file = Path.Combine(game, name.Name + ".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};
PureChecks.Run();
Assembly.GetExecutingAssembly().GetType("NativeChecks", throwOnError: true)!.GetMethod("Run")!.Invoke(null, null);
Console.WriteLine($"ALL PASS | {Check.Count} assertions");

internal static class Check
{
    public static int Count;
    public static void True(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("FAIL: " + name);
        Count++;
    }
    public static void Equal(long expected, long actual, string name)
    {
        if (expected != actual) throw new InvalidOperationException($"FAIL: {name}: expected {expected}, got {actual}");
        Count++;
    }
}

internal static class PureChecks
{
    public static void Run()
    {
        Arithmetic();
        Controller();
        Topology();
        Console.WriteLine($"PASS | pure ledger, controller and topology | {Check.Count} assertions");
        BalancePure.Run();
        PairMarkerChecks.Run();
    }

    private static void Arithmetic()
    {
        Check.Equal(83_335_000, Fx.Frame(5_000_000_000), "5 MW frame = 83.335 kJ (live trace value)");
        Check.Equal(75_001_500, Fx.Frame(4_500_000_000), "4.5 MW frame = 75.0015 kJ (offline probe value)");
        Check.Equal(-Fx.Frame(1_234_567_891), Fx.Frame(-1_234_567_891), "frame symmetric for negative flow");
        Check.Equal(1_234_567, Fx.Mul(1_234_567, Fx.One), "efficiency 1.0 is exact");
        var rnd = new Random(7);
        for (int i = 0; i < 20000; i++)
        {
            long energy = rnd.NextInt64(0, 200_000_000_000);
            long max = rnd.NextInt64(1, 10_000_000_000_000);
            long f = Fx.FlowFloor(energy, max);
            Check.True(f >= 0 && f <= max && Fx.Frame(f) <= energy, "FlowFloor funded");
            Check.True(f == max || Fx.Frame(f + 1) > energy, "FlowFloor maximal");
            long c = Fx.FlowCeil(energy, max);
            Check.True(c <= max && (c == max || Fx.Frame(c) >= energy) && (c == 0 || Fx.Frame(c - 1) < energy || c == f),
                "FlowCeil minimal");
        }
        for (long f = 0; f < 3_000_000; f += 997)
            Check.True(Fx.Frame(f) <= Fx.Frame(f + 1), "Frame monotone");
    }

    private static void Controller()
    {
        var cfg = FundedConfig.Create(5000, 1m);
        var l = new FundedLedger(cfg);
        // Startup: zero buffer advertises zero output and requests the refill.
        var w = l.Settle(1, 0, 0, true, true, true);
        Check.Equal(0, w.Cap ?? l.CapWritten, "startup cap zero");
        Check.True(w.Demand is > 0 && w.Demand <= cfg.MaxDemandRefill, "startup demand requested");
        // Credit arrives one tick later; cap only after the buffer covers the reserve.
        long seq = 2;
        long ptx = l.DemandWritten, prx = 0;
        for (int i = 0; i < 6; i++, seq++)
        {
            w = l.Settle(seq, ptx, prx, true, true, true);
            ptx = l.DemandWritten;
            Check.True(Fx.Frame(l.CapWritten) <= l.Buffer - cfg.Reserve || l.CapWritten == 0, "cap funded after write");
        }
        Check.Equal(cfg.RatedRaw, l.CapWritten, "full cap once buffered");
        // Steady RX load: TX follows within 3 ticks, then no writes while the load is constant.
        prx = -3_000_000_000;
        long writesAtStep = l.Writes;
        int settled = -1;
        for (int i = 0; i < 400; i++, seq++)
        {
            l.Settle(seq, ptx, prx, true, true, true);
            ptx = l.DemandWritten;
            if (settled < 0 && ptx == 3_000_000_000 && l.Buffer >= cfg.Low && l.Buffer <= cfg.High) settled = i;
        }
        Check.True(settled is >= 0 and <= 3, $"step response settles within 3 ticks ({settled})");
        long writesSteady = l.Writes;
        for (int i = 0; i < 600; i++, seq++)
        {
            l.Settle(seq, ptx, prx, true, true, true);
            ptx = l.DemandWritten;
        }
        Check.Equal(writesSteady, l.Writes, "no node writes in steady state (600 ticks)");
        Check.True(writesSteady - writesAtStep <= 3, "step costs at most 3 writes");
        Check.Equal(0, l.ConservationError, "identity in steady state");
        // Disconnect: both outputs zero in the same settlement, buffer discarded after two quiet ticks.
        w = l.Settle(seq++, ptx, prx, true, true, false);
        Check.True(w.Cap == 0 && w.Demand == 0, "disconnect zeroes both outputs at once");
        l.Settle(seq++, ptx, prx, true, true, false);          // lagging publication still settled
        long before = l.Buffer;
        l.Settle(seq++, 0, 0, true, true, false);
        l.Settle(seq++, 0, 0, true, true, false);
        Check.True(l.Mode == FundedMode.Idle && l.Buffer == 0 && l.Discarded == before, "unused buffer discarded");
        Check.Equal(0, l.ConservationError, "identity after discard");

        // Efficiency rounding is toward loss and the identity holds.
        var lossy = new FundedLedger(FundedConfig.Create(1234.567m, 0.873m));
        var rnd = new Random(3);
        long s = 1, tx = 0, rx = 0;
        for (int i = 0; i < 5000; i++, s++)
        {
            lossy.Settle(s, tx, rx, true, true, i < 4500);
            tx = lossy.DemandWritten;
            rx = -Math.Min(lossy.CapWritten, rnd.NextInt64(0, 1_500_000_000));
            Check.Equal(0, lossy.ConservationError, "lossy identity");
            Check.True(lossy.Credit * 1000 <= lossy.EnergyTx * 873, "credit <= eta * drawn");
            Check.True(lossy.Debit <= lossy.Credit, "delivered <= credited");
        }
        Check.True(lossy.Shortfall == 0 && lossy.Loss > 0, "lossy link never underruns");

        // Anomalies latch a fault and retire both outputs.
        var bad = new FundedLedger(cfg);
        bad.Settle(1, 0, 0, true, true, true);
        w = bad.Settle(2, cfg.MaxDemand + 1, 0, true, true, true);
        Check.True(bad.Mode == FundedMode.Faulted && w.Demand == 0, "TX flow above demand faults");
        var dup = new FundedLedger(cfg);
        dup.Settle(5, 0, 0, true, true, true);
        bool threw = false;
        try { dup.Settle(5, 0, 0, true, true, true); } catch (InvalidOperationException) { threw = true; }
        Check.True(threw, "double settlement of one publication rejected");

        // Watchdog staleness.
        var wd = new FundedLedger(cfg);
        Check.True(!wd.IsStale(100), "idle ledger never stale");
        wd.Settle(10, 0, 0, true, true, true);
        Check.True(!wd.IsStale(11) && wd.IsStale(12), "stale after one missed settlement");
    }

    private static void Topology()
    {
        var r = LinkGraph.Reject(new[] { ("a", 1, 2), ("b", 2, 3), ("c", 3, 1) });
        Check.True(!r.ContainsKey("a") && !r.ContainsKey("b") && r.ContainsKey("c"), "3-cycle closing edge rejected");
        r = LinkGraph.Reject(new[] { ("a", 1, 1) });
        Check.True(r.ContainsKey("a"), "same network rejected");
        r = LinkGraph.Reject(new[] { ("a", 1, 2), ("b", 2, 1) });
        Check.True(r.ContainsKey("b") && !r.ContainsKey("a"), "back edge rejected");
        r = LinkGraph.Reject(new[] { ("a", 1, 3), ("b", 2, 3), ("c", 3, 4), ("d", 1, 4) });
        Check.True(r.Count == 0, "two TX into one RX and relay DAG accepted");
    }
}
