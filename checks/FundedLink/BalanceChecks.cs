using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Library.Utils;
using SE2LaserPowerTransmission.Electrical;

// Gameplay balance checks: pure model, operating-power state machine, battery protection, units, and the native
// solver timeline at 50 MW (efficiency, output limit, operating consumption, starvation, recovery, faults).
internal static class BalancePure
{
    private static readonly LinkBalance B = new();

    public static void Run()
    {
        Model();
        Settings();
        Machine();
        Guard();
        Formatting();
        Console.WriteLine($"PASS | balance model, operating power, battery protection, units | {Check.Count} assertions");
    }

    private static void Model()
    {
        B.Validate();
        Check.Equal(980_000, B.EfficiencyRaw(3), "efficiency 98% at minimum distance");
        Check.Equal(850_000, B.EfficiencyRaw(50_000), "efficiency 85% at 50 km");
        Check.Equal(980_000, B.EfficiencyRaw(0), "efficiency clamps below minimum distance");
        Check.Equal(850_000, B.EfficiencyRaw(1_000_000), "efficiency clamps above range");
        Check.Equal(915_000, B.EfficiencyRaw(25_001.5m), "efficiency linear at midpoint");
        Check.Equal(250_000_000, B.TxActiveRaw(3), "TX active 250 kW at minimum distance");
        Check.Equal(2_500_000_000, B.TxActiveRaw(50_000), "TX active 2.5 MW at 50 km");
        Check.Equal(1_375_000_000, B.TxActiveRaw(25_001.5m), "TX active linear at midpoint");
        Check.Equal(10_000_000, B.TxStandbyRaw, "TX standby 10 kW");
        Check.Equal(10_000_000, B.RxStandbyRaw, "RX standby 10 kW");
        Check.Equal(50_000_000, B.RxActiveRaw, "RX active 50 kW");
        Check.Equal(50_000_000_000, B.MaxGrossRaw, "max gross RX 50 MW");
        long lastEff = long.MaxValue, lastTx = 0;
        for (decimal d = 3; d <= 50_000; d += 37.7m)
        {
            long eff = B.EfficiencyRaw(d), tx = B.TxActiveRaw(d);
            Check.True(eff <= lastEff && eff is >= 850_000 and <= 980_000, "efficiency monotone and bounded");
            Check.True(tx >= lastTx && tx is >= 250_000_000 and <= 2_500_000_000, "TX active monotone and bounded");
            decimal t = (d - 3) / 49_997m;
            Check.True(Math.Abs(eff - (0.98m - 0.13m * t) * Fx.One) <= 1, "efficiency linear within 1 raw");
            Check.True(Math.Abs(tx - (250m + 2250m * t) * Fx.One) <= 1, "TX active linear within 1 raw");
            (lastEff, lastTx) = (eff, tx);
        }
        foreach (var bad in new LinkBalance[]
        {
            B with { EfficiencyFar = 0.99m }, B with { EfficiencyNear = 1.1m }, B with { MaxGrossRxKW = 0 },
            B with { TxActiveFarKW = 100m }, B with { MaxDistanceM = 2m }, B with { StartHoldTicks = 0 },
            B with { MinOutputKW = 60_000m }, B with { BatteryResumeMarginPct = 80m },
        })
        {
            bool threw = false;
            try { bad.Validate(); } catch (ArgumentException) { threw = true; }
            Check.True(threw, "invalid balance rejected");
        }
    }

    private static void Settings()
    {
        var d = TxSettings.Default(B);
        Check.True(d.OutputKW == 50_000m && !d.ProtectBattery && d.MinBatteryPct == 25m, "default: 50 MW, protection off");
        Check.True(new TxSettings(0, true, 10).Normalize(B).OutputKW == 100m, "output clamps up to 100 kW");
        Check.True(new TxSettings(9e9m, true, 10).Normalize(B).OutputKW == 50_000m, "output clamps down to 50 MW");
        Check.True(new TxSettings(12_345m, true, 10).Normalize(B).OutputKW == 12_300m, "output snaps to the 100 kW grid");
        Check.True(new TxSettings(5_000m, true, 150).Normalize(B).MinBatteryPct == 100m, "minimum charge clamps to 100 %");
        Check.True(new TxSettings(5_000m, true, 24.6m).Normalize(B).MinBatteryPct == 25m, "minimum charge rounds");
    }

    /// <summary>Runs the machine for a number of ticks; supplied(t) is evaluated from the demand the machine holds.</summary>
    private static (OperatingPower Op, int Ticks) Drive(Func<int, OperatingPower, bool> supplied, int ticks, bool want = true,
        OperatingPower? op = null, Func<int, bool>? enabled = null, Action<int, OperatingPower>? each = null)
    {
        op ??= new OperatingPower(B);
        for (int t = 1; t <= ticks; t++)
        {
            op.Step(enabled?.Invoke(t) ?? true, want, B.TxStandbyRaw, B.TxActiveRaw(50_000), supplied(t, op), true);
            each?.Invoke(t, op);
        }
        return (op, ticks);
    }

    private static void Machine()
    {
        // Startup: ready only after the supply held for StartHoldTicks (plus settle ticks), never earlier.
        int ready = -1;
        Drive((t, op) => op.Demand > 0, 400, each: (t, op) => { if (ready < 0 && op.Ready) ready = t; });
        Check.True(ready >= B.StartHoldTicks + OperatingPower.SettleTicks && ready <= B.StartHoldTicks + OperatingPower.SettleTicks + 3,
            $"startup completes after the hold ({ready} ticks)");
        // No supply: never ready, diagnostic says why, demand stays at the active value (probe).
        var (starved, _) = Drive((_, _) => false, 2000);
        Check.True(starved.State == OpState.Starting && !starved.Ready && starved.Diagnostic == "Insufficient operating power", "no supply: never starts");
        Check.Equal(B.TxActiveRaw(50_000), starved.Demand, "starting probe demands the active power");

        // Running endpoint: an outage shorter than the shutdown time is ridden through; a longer one shuts down once.
        for (int outage = 1; outage <= 60; outage += 5)
        {
            int downFrom = 500;
            var (op, _) = Drive((t, o) => o.Demand > 0 && !(t >= downFrom && t < downFrom + outage), 700);
            bool survives = outage < B.ShutdownTicks;
            Check.True(survives ? op.Shutdowns == 0 && op.Ready : op.Shutdowns == 1, $"outage {outage} ticks: {(survives ? "ridden through" : "shut down once")}");
        }
        // Shutdown timing: exactly ShutdownTicks after the supply was lost.
        int lost = 500, shut = -1;
        Drive((t, o) => o.Demand > 0 && t < lost, 700, each: (t, o) => { if (shut < 0 && o.State == OpState.Starved) shut = t; });
        Check.True(shut == lost + B.ShutdownTicks - 1 || shut == lost + B.ShutdownTicks, $"shutdown {shut - lost} ticks after loss");

        // Recovery needs the supply to hold RecoveryHoldTicks; shorter supply bursts never restart (no chatter).
        int back = 700, recovered = -1;
        var (rec, _) = Drive((t, o) => o.Demand > 0 && (t < lost || t >= back), 1500, each: (t, o) => { if (recovered < 0 && o.Shutdowns > 0 && o.Ready) recovered = t; });
        Check.True(recovered >= back + B.RecoveryHoldTicks - 1 && recovered <= back + B.RecoveryHoldTicks + 2, $"recovery {recovered - back} ticks after supply returned");
        Check.True(rec.Shutdowns == 1 && rec.Ready, "one shutdown, one recovery");
        var (chatter, _) = Drive((t, o) => o.Demand > 0 && (t < lost || t % 400 < 100), 6000);
        Check.True(chatter.Shutdowns == 1 && !chatter.Ready, "supply bursts shorter than the recovery hold never restart the endpoint");

        // Disabled blocks consume nothing, at once, and a never-enabled block never writes.
        var off = new OperatingPower(B);
        Check.True(off.Step(false, true, B.TxStandbyRaw, B.TxActiveRaw(100), false, true) is null && off.Demand == 0, "never enabled: no write");
        var on = new OperatingPower(B);
        for (int t = 0; t < 5; t++) on.Step(true, false, B.TxStandbyRaw, B.TxActiveRaw(100), true, true);
        Check.Equal(B.TxStandbyRaw, on.Demand, "enabled idle endpoint draws standby");
        Check.True(on.Step(false, false, B.TxStandbyRaw, B.TxActiveRaw(100), true, true) == 0 && on.Demand == 0 && on.State == OpState.Off, "disabling writes zero demand");
        // Paused ticks freeze everything.
        var frozen = new OperatingPower(B);
        frozen.Step(true, true, B.TxStandbyRaw, B.TxActiveRaw(100), false, true);
        for (int t = 0; t < 1000; t++) Check.True(frozen.Step(true, true, B.TxStandbyRaw, B.TxActiveRaw(100), true, counted: false) is null, "paused: no step");
        Check.True(frozen.State == OpState.Starting && frozen.Held == 0, "paused: counters frozen");
        // Wanting active then idle returns to standby demand.
        var cycle = new OperatingPower(B);
        cycle.Step(true, true, B.TxStandbyRaw, B.TxActiveRaw(100), false, true);
        Check.Equal(B.TxActiveRaw(100), cycle.Demand, "want active: active demand");
        cycle.Step(true, false, B.TxStandbyRaw, B.TxActiveRaw(100), false, true);
        Check.True(cycle.Demand == B.TxStandbyRaw && cycle.State == OpState.Standby, "link dropped: back to standby");

        // Randomised invariant: Ready only after an unbroken supplied run of the hold time, never flaps faster than the holds.
        var rnd = new Random(5);
        var op2 = new OperatingPower(B);
        int run = 0, startedRunning = 0, shutdowns = 0, lastShutdown = -10_000, flaps = 0;
        bool wasReady = false;
        for (int t = 1; t <= 200_000; t++)
        {
            bool supplied = op2.Demand > 0 && (t / 40 % 3 != 0 ? rnd.Next(100) < 97 : rnd.Next(100) < 20);
            run = supplied ? run + 1 : 0;
            op2.Step(true, true, B.TxStandbyRaw, B.TxActiveRaw(5_000), supplied, true);
            if (op2.Ready && !wasReady)
            {
                Check.True(run >= 1, "ready implies supplied now");
                startedRunning++;
                if (t - lastShutdown < B.RecoveryHoldTicks) flaps++;
            }
            if (!op2.Ready && wasReady) { shutdowns++; lastShutdown = t; }
            wasReady = op2.Ready;
        }
        Check.True(flaps == 0, $"no restart sooner than the recovery hold ({startedRunning} starts, {shutdowns} shutdowns)");
    }

    private static void Guard()
    {
        var g = new BatteryGuard();
        Check.True(!g.Update(false, 1m, 25m, 3m), "protection off: never limits");
        Check.True(!g.Update(true, null, 25m, 3m), "no batteries: nothing to protect");
        Check.True(!g.Update(true, 25m, 25m, 3m), "at the minimum: not limiting");
        Check.True(g.Update(true, 24.9m, 25m, 3m), "below the minimum: limiting");
        Check.True(g.Update(true, 27.9m, 25m, 3m), "inside the margin: still limiting");
        Check.True(!g.Update(true, 28m, 25m, 3m), "margin cleared: released");
        int toggles = 0;
        bool last = false;
        for (int i = 0; i < 10_000; i++)
        {
            decimal charge = 24m + 3m * (1m + (decimal)Math.Sin(i / 7.0)) / 2m;   // wanders 24..27 around the minimum
            bool now = g.Update(true, charge, 25m, 3m);
            if (now != last) toggles++;
            last = now;
        }
        Check.True(toggles <= 1, $"charge wandering inside the margin does not chatter ({toggles} toggles)");
        var top = new BatteryGuard();
        Check.True(top.Update(true, 98m, 99m, 3m) && !top.Update(true, 100m, 99m, 3m), "resume threshold is capped at 100 %");
        Check.True(!g.Update(false, 1m, 25m, 3m), "disabling clears the limit");
    }

    private static void Formatting()
    {
        Check.True(Units.Power(0) == "0 kW", "0 kW");
        Check.True(Units.Power(10_000_000) == "10 kW", "10 kW");
        Check.True(Units.Power(999_990_000) == "999.99 kW", "999.99 kW");
        Check.True(Units.Power(1_000_000_000) == "1 MW", "1000 kW switches to MW");
        Check.True(Units.Power(2_500_000_000) == "2.5 MW", "2.5 MW");
        Check.True(Units.Power(50_000_000_000) == "50 MW", "50 MW");
        Check.True(Units.Power(58_823_529_412) == "58.824 MW", "58.824 MW");
        Check.True(Units.Power(-1_500_000_000) == "-1.5 MW", "negative net power");
        Check.True(Units.Energy(3_600_000_000) == "1 kWh", "3600 kJ = 1 kWh");
        Check.True(Units.Energy(3_600_000_000_000) == "1 MWh", "1000 kWh = 1 MWh");
        Check.True(Units.Energy(0) == "0 kWh", "0 kWh");
        Check.True(Units.Energy(3_600_000_000_000_000) == "1 GWh", "1000 MWh = 1 GWh");
        Check.True(Units.Duration(0) == "0:00" && Units.Duration(65 * 60) == "1:05" && Units.Duration(3661L * 60) == "1:01:01" && Units.Duration(-5) == "0:00", "session duration format");
        Check.True(Units.Distance(49_999) == "49.999 km" && Units.Distance(250) == "250 m", "distance units");
        Check.True(Units.Percent(0.85m) == "85 %" && Units.Percent(0.915m) == "91.5 %", "percent");
    }
}

internal static class BalanceScenarios<T> where T : unmanaged
{
    private static readonly StringId E = Sim<T>.E;
    private static readonly LinkBalance B = new();
    private const decimal Rated = 50_000m;
    private const long RatedRaw = 50_000_000_000;
    private static void Log(string text) => Console.WriteLine(text);

    public static void Run()
    {
        FiftyMegawatts(0);
        FiftyMegawatts(1);
        FiftyMegawatts(2);
        EfficiencyAcrossRange();
        OutputLimitChanges();
        DistanceChange();
        BatteryProtection();
        OperatingAccounting();
        StarvationAndRecovery();
        Flicker(20, expectShutdown: false);
        Flicker(40, expectShutdown: true);
        DisabledConsumesNothing();
        FaultsAtFiftyMegawatts();
        Randomized();
    }

    private static Sim<T> Big(out Row tx, out Row rx, decimal eff, int lag = 0, decimal txCharge = 36_000_000, decimal rxCharge = 4_000_000)
    {
        var s = new Sim<T>(Rated, eff) { Lag = lag };
        tx = s.AddBattery(s.Tx, "tx-bat", 40_000_000, txCharge, 70_000, 70_000);
        rx = s.AddBattery(s.Rx, "rx-bat", 40_000_000, rxCharge, 70_000, 70_000);
        return s;
    }

    private static long Need(long gross, long eff) => FundedConfig.DivCeil(gross, eff);

    /// <summary>The native solver distributes in fixed point and lands a few raw (1e-6 kW) off a round limit: allow 1e-7 relative.</summary>
    private static void Near(long expected, long actual, string name) =>
        Check.True(Math.Abs(expected - actual) <= Math.Max(2, Math.Abs(expected) / 10_000_000), $"{name}: expected {expected}, got {actual}");

    // 50 MW is not extrapolated from 5 MW: native solver, native battery rates, exact accounting, no steady writes.
    private static void FiftyMegawatts(int lag)
    {
        foreach (long eff in new[] { 980_000L, 915_000L, 850_000L })
        {
            using var s = Big(out var tx, out var rx, eff / 1_000_000m, lag);
            s.Want = seq => seq <= 1800;
            long writesAt600 = 0, writesAt1800 = 0, active = 0;
            s.AfterPublish = seq =>
            {
                if (seq == 600) writesAt600 = s.L.Writes;
                if (seq == 1800) writesAt1800 = s.L.Writes;
                if (seq is > 600 and <= 1800)
                {
                    active++;
                    Near(-RatedRaw, s.RxProducer.Raw, "50 MW: RX gross output at the limit");
                    Check.True(Math.Abs(s.TxConsumer.Raw - Need(RatedRaw, eff)) <= s.L.Config.Step, "50 MW: TX draws gross / efficiency");
                }
            };
            s.Run(1900);
            s.Flush();
            Check.Equal(writesAt600, writesAt1800, "50 MW: zero node writes in steady transfer");
            Check.True(s.L.Mode == FundedMode.Idle && s.L.Shortfall == 0, "50 MW: retired without shortfall");
            Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "50 MW: TX battery debit == ledger E_tx (exact)");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "50 MW: RX battery credit == ledger E_rx (exact)");
            Check.Equal(-tx.Bat.Delta - s.L.Discarded, rx.Bat.Delta + (s.L.Loss), "50 MW: TX loss = RX gain + efficiency loss + discarded (exact)");
            Check.True(Math.Abs(s.L.Credit - Fx.Mul(s.L.EnergyTx, eff)) <= s.Seq, "50 MW: credited energy follows the efficiency within rounding");
            Check.True(s.L.Credit * 1_000_000 <= s.L.EnergyTx * eff, "50 MW: rounding is toward loss");
            Check.True(s.MaxBufferFrames100 <= 520, $"50 MW: buffer stays within the High mark ({s.MaxBufferFrames100 / 100.0:0.00} frames)");
            Log($"PASS | 50 MW eta {eff / 10_000.0:0.##}% lag {lag}: gross 50 MW, TX {Units.Power(Need(RatedRaw, eff))}, loss {Units.Power(Need(RatedRaw, eff) - RatedRaw)}, E_tx {Units.Energy(s.L.EnergyTx)}, E_rx {Units.Energy(s.L.Debit)}, discarded {Units.Energy(s.L.Discarded)}, steady writes 0");
        }
    }

    private static void EfficiencyAcrossRange()
    {
        foreach (decimal d in new[] { 3m, 100m, 1_000m, 12_500m, 25_001.5m, 40_000m, 50_000m })
        {
            long eff = B.EfficiencyRaw(d);
            using var s = Big(out var tx, out var rx, 1m);
            s.L.Reconfigure(new FundedConfig(RatedRaw, eff));
            s.Want = seq => seq <= 900;
            s.Run(1000);
            s.Flush();
            Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "efficiency sweep: TX exact");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "efficiency sweep: RX exact");
            Check.True(Math.Abs(s.L.Credit - Fx.Mul(s.L.EnergyTx, eff)) <= s.Seq, "efficiency sweep: credit follows efficiency");
            Check.True(s.L.Shortfall == 0 && s.L.ConservationError == 0, "efficiency sweep: no shortfall, identity");
            Log($"PASS | efficiency at {Units.Distance(d)}: {Fx.Dec(eff) * 100:0.###}% | E_tx {Units.Energy(s.L.EnergyTx)} -> E_rx {Units.Energy(s.L.Debit)}, loss {Units.Energy(s.L.Loss)}");
        }
    }

    // The player's output limit changes while the link runs.
    private static void OutputLimitChanges()
    {
        foreach (int lag in new[] { 0, 2 })
        {
            using var s = Big(out var tx, out var rx, 0.9m, lag);
            var steps = new (long At, decimal Kw)[] { (400, 10_000m), (800, 30_000m), (1200, 100m), (1600, 50_000m), (2000, 25_000m) };
            decimal limit = Rated;
            long changedAt = 0;
            s.Want = seq => seq <= 2400;
            s.AfterPublish = seq =>
            {
                foreach (var (at, kw) in steps)
                    if (seq == at)
                    {
                        limit = kw;
                        changedAt = seq;
                        s.L.Reconfigure(new FundedConfig((long)(kw * Fx.One), 900_000));
                    }
                long since = seq - changedAt;
                long limitRaw = (long)(limit * Fx.One);
                if (changedAt != 0 && since > 6 + lag) Check.True(-s.RxProducer.Raw <= limitRaw, $"limit {limit} kW never exceeded after {since} ticks");
                if (changedAt != 0 && since > 40 && seq <= 2390) Near(-limitRaw, s.RxProducer.Raw, $"RX output reaches the limit {limit} kW");
            };
            s.Run(2500);
            s.Flush();
            Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "limit changes: TX exact");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "limit changes: RX exact");
            Check.True(s.L.Shortfall == 0 && s.L.ConservationError == 0 && s.L.Mode == FundedMode.Idle, "limit changes: clean");
            Log($"PASS | output limit changes 50->10->30->0.1->50->25 MW lag {lag}: never above the limit, exact, {s.L.Writes} writes");
        }
    }

    private static void DistanceChange()
    {
        using var s = Big(out var tx, out var rx, 0.98m);
        s.Want = seq => seq <= 1500;
        s.AfterPublish = seq =>
        {
            if (seq % 300 == 0)
            {
                decimal d = 3m + seq / 300 * 9_000m;
                s.L.Reconfigure(new FundedConfig(RatedRaw, B.EfficiencyRaw(d)));
            }
        };
        s.Run(1600);
        s.Flush();
        Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "distance change: TX exact");
        Check.Equal(s.L.Debit, rx.Bat!.Delta, "distance change: RX exact");
        Check.True(s.L.ConservationError == 0 && s.L.Shortfall == 0, "distance change: identity");
        Log("PASS | distance changes 3 m -> 45 km while running: efficiency follows, accounting exact");
    }

    // Battery protection: the TX stops drawing, the RX drains the buffer to its reserve, nothing is unfunded.
    private static void BatteryProtection()
    {
        using var s = Big(out var tx, out var rx, 0.9m);
        s.L.Reconfigure(new FundedConfig(RatedRaw, 900_000));
        s.Want = seq => seq <= 1500;
        s.TxAllowed = seq => !(seq >= 400 && seq < 800);
        long txAt410 = 0, txAt790 = 0;
        s.AfterPublish = seq =>
        {
            if (seq == 410) txAt410 = tx.Bat!.Delta;
            if (seq == 790) txAt790 = tx.Bat!.Delta;
            if (seq is > 412 and < 800)
            {
                Check.Equal(0, s.TxConsumer.Raw, "protection: TX draws nothing while limiting");
                Check.Equal(0, s.RxProducer.Raw, "protection: RX output ends once the buffer is at its reserve");
            }
            if (seq is > 860 and <= 1500) Near(-RatedRaw, s.RxProducer.Raw, "protection released: full output returns");
        };
        s.Run(1600);
        s.Flush();
        Check.Equal(txAt410, txAt790, "protection: TX battery untouched while limiting");
        Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "protection: TX exact");
        Check.Equal(s.L.Debit, rx.Bat!.Delta, "protection: RX exact");
        Check.True(s.L.Shortfall == 0 && s.L.ConservationError == 0, "protection: no shortfall");
        Log("PASS | battery protection: TX draw 0 within 12 ticks of the limit, TX battery untouched for 380 ticks, full 50 MW again after release");
    }

    // ---- operating power on the native solver ----------------------------------------------------------------

    private sealed class Ops
    {
        public readonly Sim<T> S;
        public readonly OperatingPower Tx = new(B), Rx = new(B);
        public Row TxRow = null!, RxRow = null!;
        public readonly List<(long At, Row Row, long Demand)> Pending = new();
        public bool WantLink = true, TxEnabled = true, RxEnabled = true;
        public decimal DistanceM = 50_000m;
        public long Shutdowns, Activations;
        private FundedMode _last = FundedMode.Idle;

        public Ops(Sim<T> s)
        {
            S = s;
            TxRow = s.Add(s.Tx, "tx-op", ResourceNode.CreateConsumer(E, 0, 7, ResourceFlowType.AllOrNothing));
            RxRow = s.Add(s.Rx, "rx-op", ResourceNode.CreateConsumer(E, 0, 7, ResourceFlowType.AllOrNothing));
            s.Want = _ => WantLink && Tx.Ready && Rx.Ready;
            var previous = s.Collect;
            s.Collect = seq =>
            {
                previous?.Invoke(seq);
                for (int i = 0; i < Pending.Count; i++)
                    if (Pending[i].At <= seq)
                    {
                        s.SetIn(Pending[i].Row, Fx.Dec(Pending[i].Demand));
                        Pending.RemoveAt(i--);
                    }
            };
            var after = s.AfterSettle;
            s.AfterSettle = seq =>
            {
                after?.Invoke(seq);
                Step(Tx, TxRow, TxEnabled, B.TxStandbyRaw, B.TxActiveRaw(DistanceM), seq);
                Step(Rx, RxRow, RxEnabled, B.RxStandbyRaw, B.RxActiveRaw, seq);
                if (s.L.Mode == FundedMode.Active && _last != FundedMode.Active) Activations++;
                _last = s.L.Mode;
            };
        }

        private void Step(OperatingPower op, Row row, bool enabled, long standby, long active, long seq)
        {
            bool supplied = op.Demand > 0 && row.Raw >= op.Demand;
            bool was = op.Ready;
            if (op.Step(enabled, WantLink, standby, active, supplied, !S.Paused(seq)) is { } write)
                Pending.Add((seq + 1, row, write));
            if (was && !op.Ready) Shutdowns++;
        }
    }

    private static void OperatingAccounting()
    {
        using var s = new Sim<T>(Rated, 0.85m);
        var tx = s.AddBattery(s.Tx, "tx-bat", 40_000_000, 36_000_000, 70_000, 70_000);
        var rx = s.AddBattery(s.Rx, "rx-bat", 40_000_000, 4_000_000, 70_000, 70_000);
        var o = new Ops(s);
        s.L.Reconfigure(new FundedConfig(RatedRaw, B.EfficiencyRaw(o.DistanceM)));
        o.WantLink = true;
        long checkedTicks = 0;
        s.AfterPublish = seq =>
        {
            if (seq > 600 && s.L.Mode == FundedMode.Active)
            {
                Check.Equal(B.TxActiveRaw(o.DistanceM), o.TxRow.Raw, "TX operating consumption 2.5 MW at 50 km");
                Check.Equal(B.RxActiveRaw, o.RxRow.Raw, "RX operating consumption 50 kW");
                Check.Equal(-(o.TxRow.Raw + s.TxConsumer.Raw), tx.Flow.RawValue, "TX battery serves operating power plus the link draw");
                Check.Equal(-s.RxProducer.Raw - o.RxRow.Raw, rx.Flow.RawValue, "RX battery gets gross minus its operating power");
                checkedTicks++;
            }
        };
        s.Run(1500);
        s.Flush();
        long tolerance = 2 * s.Seq;
        Check.True(checkedTicks > 800, "operating accounting ran in steady state");
        Check.True(Math.Abs(-tx.Bat!.Delta - (s.L.EnergyTx + o.TxRow.Energy)) <= tolerance, "TX battery debit = link draw + operating power (frame rounding only)");
        Check.True(Math.Abs(rx.Bat!.Delta - (s.L.Debit - o.RxRow.Energy)) <= tolerance, "RX battery gain = gross received - operating power (frame rounding only)");
        Check.Equal(s.L.EnergyTx, s.L.Credit + s.L.Loss, "efficiency losses are accounted separately from operating power");
        Check.True(o.Tx.Shutdowns == 0 && s.L.Shortfall == 0 && s.L.ConservationError == 0, "no shutdown, no shortfall");
        Log($"PASS | operating accounting at 50 km / 50 MW: TX op {Units.Power(o.TxRow.Raw)}, RX op {Units.Power(o.RxRow.Raw)}; E_tx {Units.Energy(s.L.EnergyTx)}, TX op {Units.Energy(o.TxRow.Energy)}, E_rx {Units.Energy(s.L.Debit)}, RX op {Units.Energy(o.RxRow.Energy)}, link loss {Units.Energy(s.L.Loss)}");
    }

    private static Sim<T> Starving(out Row gen, out Row rxBat, out Ops ops, int lag)
    {
        var s = new Sim<T>(Rated, 0.9m) { Lag = lag };
        gen = s.Add(s.Tx, "tx-gen", ResourceNode.CreateProducer(E, 80_000, Prio.Reactor));
        rxBat = s.AddBattery(s.Rx, "rx-bat", 40_000_000, 4_000_000, 70_000, 70_000);
        ops = new Ops(s);
        s.L.Reconfigure(new FundedConfig(RatedRaw, 900_000));
        return s;
    }

    // Supply lost at 600, back at 900: shuts down once within the shutdown time, recovers only after the hold.
    private static void StarvationAndRecovery()
    {
        foreach (int lag in new[] { 0, 1, 2 })
        {
            using var s = Starving(out var gen, out var rxBat, out var o, lag);
            long lostAt = 600, backAt = 900, shutAt = -1, recoveredAt = -1;
            long productionAfterShutdown = 0;
            var opsCollect = s.Collect;   // the operating-power harness applies its node writes here
            s.Collect = seq =>
            {
                opsCollect?.Invoke(seq);
                if (seq == lostAt) s.SetOut(gen, 1_000);        // 1 MW: cannot carry 2.5 MW of operating power
                if (seq == backAt) s.SetOut(gen, 80_000);
            };
            s.AfterPublish = seq =>
            {
                if (shutAt < 0 && !o.Tx.Ready && seq > lostAt) shutAt = seq;
                if (shutAt > 0 && seq > shutAt + 8 + lag && recoveredAt < 0 && s.RxProducer.Raw != 0) productionAfterShutdown++;
                if (shutAt > 0 && recoveredAt < 0 && seq > backAt && o.Tx.Ready && o.Rx.Ready) recoveredAt = seq;
            };
            s.Run(1700);
            s.Flush();
            Check.True(shutAt > 0 && shutAt - lostAt <= B.ShutdownTicks + OperatingPower.SettleTicks + 4 + lag, $"shutdown {shutAt - lostAt} ticks after the supply loss");
            Check.Equal(1, o.Shutdowns, "exactly one shutdown");
            Check.Equal(0, productionAfterShutdown, "no RX production after the link shut down");
            Check.True(recoveredAt >= backAt + B.RecoveryHoldTicks && recoveredAt <= backAt + B.RecoveryHoldTicks + 12 + lag, $"recovery {recoveredAt - backAt} ticks after the supply returned (hold {B.RecoveryHoldTicks})");
            Check.True(o.Activations >= 2 && s.L.Mode == FundedMode.Active, "link restarted automatically after recovery");
            Check.True(s.L.Shortfall == 0 && s.L.ConservationError == 0, "starvation: never unfunded");
            Check.True(Math.Abs(s.L.Debit - (rxBat.Bat!.Delta + o.RxRow.Energy)) <= 2 * s.Seq, "starvation: RX battery + operating energy == delivered (frame rounding)");
            Log($"PASS | starvation lag {lag}: supply lost at 600 -> shutdown after {shutAt - lostAt} ticks, restored at 900 -> recovered after {recoveredAt - backAt} ticks, link restarted ({o.Activations} activations), 1 shutdown, shortfall 0");
        }
    }

    private static void Flicker(int period, bool expectShutdown)
    {
        using var s = Starving(out var gen, out var rxBat, out var o, 0);
        bool up = true;
        var ops = s.Collect;
        s.Collect = seq =>
        {
            ops?.Invoke(seq);
            if (seq > 600 && seq % period == 0)
            {
                up = !up;
                s.SetOut(gen, up ? 80_000 : 1_000);
            }
        };
        s.Run(6000);
        s.Flush();
        if (expectShutdown)
            Check.True(o.Shutdowns == 1 && !o.Tx.Ready && o.Activations == 1, $"flicker {period}: shuts down once and stays down ({o.Shutdowns} shutdowns, {o.Activations} activations)");
        else
            Check.True(o.Shutdowns == 0 && o.Tx.Ready && o.Activations == 1, $"flicker {period}: ridden through ({o.Shutdowns} shutdowns)");
        Check.True(s.L.Shortfall == 0 && s.L.ConservationError == 0, "flicker: never unfunded");
        Log($"PASS | supply flicker every {period} ticks: {(expectShutdown ? "one shutdown, no restart chatter" : "ridden through, no shutdown")}; activations {o.Activations}");
    }

    private static void DisabledConsumesNothing()
    {
        using var s = Starving(out var gen, out var rxBat, out var o, 0);
        s.Run(500);
        Check.True(o.TxRow.Raw > 0 && o.RxRow.Raw > 0, "enabled endpoints consume operating power");
        o.TxEnabled = o.RxEnabled = false;
        s.Run(20);
        Check.Equal(0, o.TxRow.Raw, "disabled TX consumes nothing");
        Check.Equal(0, o.RxRow.Raw, "disabled RX consumes nothing");
        Check.Equal(0, s.TxConsumer.Raw, "link draw is zero once endpoints are off");
        Check.Equal(0, s.RxProducer.Raw, "no production once endpoints are off");
        Log("PASS | disabled endpoints consume nothing: operating, link and production all 0 kW within 20 ticks");
    }

    // ---- faults at 50 MW -------------------------------------------------------------------------------------

    private static void FaultsAtFiftyMegawatts()
    {
        foreach (var (lag, stop) in new[] { (0, false), (0, true), (1, false), (1, true), (2, false), (2, true) })
        {
            using var s = Big(out var tx, out var rx, 0.85m, lag);
            if (stop) s.StopSettlementFrom = 300; else s.SkipSettle = seq => seq == 300;
            long lastProducing = 0;
            s.AfterPublish = seq => { if (s.RxProducer.Raw != 0) lastProducing = seq; };
            s.Run(600);
            s.Flush();
            Check.True(s.WatchdogFires >= 1 && s.L.WatchdogDebit > 0, "50 MW watchdog settled the missed publication");
            Check.Equal(300 + lag, lastProducing, "50 MW: production ends one tick after the missed settlement (+lag)");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "50 MW: RX gain == debit (watchdog included, exact)");
            Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, "50 MW: TX loss == E_tx (exact)");
            Check.True(s.L.Shortfall == 0 && s.L.Retired, "50 MW: no shortfall, retired");
        }
        foreach (bool late in new[] { false, true })
        {
            using var s = Big(out var tx, out var rx, 0.85m);
            s.Want = seq => seq < 400;
            if (late) s.AfterPublish = seq => { if (seq == 399) s.Remove(s.RxProducer); };
            else s.Collect = seq => { if (seq == 399) s.Remove(s.RxProducer); };
            s.Run(500);
            s.Flush();
            long gap = s.L.Debit - rx.Bat!.Delta;
            Check.True(gap >= 0 && gap <= Fx.Frame(RatedRaw), "50 MW: abrupt RX loss bounded by one rated frame");
            Check.True(s.L.Shortfall == 0 && s.L.Buffer == 0, "50 MW: abrupt RX loss, buffer discarded");
        }
        foreach (int lag in new[] { 0, 1 })
        {
            using var s = Big(out var tx, out var rx, 0.85m, lag);
            s.Want = seq => seq < 500;
            long lastProducing = 0;
            s.AfterPublish = seq => { if (s.RxProducer.Raw != 0) lastProducing = seq; };
            s.Run(700);
            s.Flush();
            Check.Equal(500 + lag, lastProducing, "50 MW disconnect: last producing publication");
            Check.Equal(s.L.Debit, rx.Bat!.Delta, "50 MW disconnect: exact");
        }
        Log("PASS | faults at 50 MW: skipped and stopped settlement (lag 0-2), abrupt RX loss, disconnect: all fail closed, exact");
    }

    // Randomised: limits, efficiency, protection, pauses, wants, skipped settlements and loads at up to 50 MW.
    private static void Randomized()
    {
        long ticks = 0;
        for (int seed = 1; seed <= 60; seed++)
        {
            var rnd = new Random(1000 + seed);
            using var s = Big(out var tx, out var rx, 0.9m, rnd.Next(3));
            var load = s.Add(s.Rx, "rx-load", ResourceNode.CreateConsumer(E, 0, 0, ResourceFlowType.Adaptive));
            var pauses = new HashSet<long>();
            var want = new bool[2501];
            var blocked = new bool[2501];
            bool on = true, block = false;
            for (int t = 1; t <= 2500; t++)
            {
                if (rnd.Next(300) == 0) on = !on;
                if (rnd.Next(250) == 0) block = !block;
                want[t] = on;
                blocked[t] = block;
                if (rnd.Next(700) == 0) for (int p = 0; p < rnd.Next(1, 100); p++) pauses.Add(t + p);
            }
            var skips = new HashSet<long>(Enumerable.Range(0, rnd.Next(0, 3)).Select(_ => (long)rnd.Next(100, 2400)));
            s.AutoRearm = true;
            s.Paused = pauses.Contains;
            s.Want = seq => seq < want.Length && want[seq];
            s.TxAllowed = seq => seq < blocked.Length && !blocked[seq];
            s.SkipSettle = skips.Contains;
            s.AfterPublish = seq =>
            {
                if (rnd.Next(120) == 0)
                    s.L.Reconfigure(new FundedConfig((long)(rnd.Next(1, 501) * 100m * Fx.One), B.EfficiencyRaw(rnd.Next(3, 50_001))));
                if (rnd.Next(70) == 0) s.SetIn(load, rnd.Next(0, 90_000));
            };
            s.Run(2500);
            s.Want = _ => false;
            s.Run(10);
            s.Flush();
            Check.True(s.L.Shortfall == 0 && s.L.ConservationError == 0, $"50 MW random {seed}: no shortfall, identity");
            Check.True(s.L.Debit <= s.L.Credit && s.L.Credit <= s.L.EnergyTx, $"50 MW random {seed}: delivered <= credited <= drawn");
            Check.Equal(s.L.EnergyTx, -tx.Bat!.Delta, $"50 MW random {seed}: TX battery == E_tx (exact)");
            long rxNative = rx.Bat!.Delta + load.Energy - s.L.Debit;
            Check.True(Math.Abs(rxNative) <= 3 * s.Seq, $"50 MW random {seed}: RX native balance {rxNative}");
            ticks += s.Seq;
        }
        Log($"PASS | randomised 50 MW: 60 runs, {ticks} ticks, variable limit/efficiency/protection/pauses/faults: exact TX accounting, RX within frame rounding, never unfunded");
    }
}
