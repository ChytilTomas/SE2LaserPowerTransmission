#if DIRECTIONAL_POWER
namespace SE2LaserPowerTransmission.Electrical;

// Funded directional link: pure model, no game types. Used by the game adapter (Game/FundedLink.cs)
// and by the offline checks, so both run the exact same arithmetic and controller.
//
// Units are raw FixedPoint (1 raw = 1e-6): flows in kW, energies in kJ.
// Sign convention follows ResourceFlow: TX consumer flow >= 0, RX producer flow <= 0.

/// <summary>Bit-exact replica of the installed FixedPoint arithmetic used by native settlement.</summary>
internal static class Fx
{
    public const long One = 1_000_000;
    /// <summary>(FixedPoint)(1f / 60f) on 4.0.0.3169: (long)(0.01666666753590107 * 1e6 + 0.5).</summary>
    public const long FrameFactor = 16_667;

    /// <summary>FixedPoint operator * (truncates toward zero).</summary>
    public static long Mul(long a, long b)
    {
        long ai = a / One, bi = b / One, af = a % One, bf = b % One;
        return checked(ai * bi * One + af * bf / One + ai * bf + bi * af);
    }

    /// <summary>ResourceUnit.FlowValueToFrameValue: energy (kJ) settled for one simulated frame of a flow (kW).</summary>
    public static long Frame(long flow) => Mul(flow, FrameFactor);

    /// <summary>Largest flow f in [0, max] with Frame(f) &lt;= energy (Frame is monotone for f >= 0).</summary>
    public static long FlowFloor(long energy, long max)
    {
        if (energy <= 0 || max <= 0) return 0;
        if (Frame(max) <= energy) return max;
        long lo = 0, hi = max;            // Frame(lo) <= energy < Frame(hi)
        while (hi - lo > 1)
        {
            long mid = lo + (hi - lo) / 2;
            if (Frame(mid) <= energy) lo = mid; else hi = mid;
        }
        return lo;
    }

    /// <summary>Smallest flow f with Frame(f) &gt;= energy, capped at max.</summary>
    public static long FlowCeil(long energy, long max)
    {
        if (energy <= 0) return 0;
        long f = FlowFloor(energy, max);
        return f < max && Frame(f) < energy ? f + 1 : f;
    }

    public static string Kw(long raw) => (raw / (decimal)One).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    public static decimal Dec(long raw) => raw / (decimal)One;
}

internal sealed record FundedConfig(long RatedRaw, long EfficiencyRaw)
{
    // Buffer sizing in frames of rated output. Reserve covers two ticks of stale or lagging publication.
    public long FrameRated => Fx.Frame(RatedRaw);
    public long Reserve => 2 * FrameRated;
    public long Low => 3 * FrameRated;
    public long Target => 4 * FrameRated;
    public long High => 5 * FrameRated;
    /// <summary>Hysteresis step for node writes: 1% of rated.</summary>
    public long Step => Math.Max(1, RatedRaw / 100);
    /// <summary>TX never requests more than rated output divided by efficiency.</summary>
    public long MaxDemand => DivCeil(RatedRaw, EfficiencyRaw);
    /// <summary>
    /// While the buffer refills the TX may exceed that by 2%. Without headroom a link at its rated output cannot rebuild
    /// the buffer (credit rounds below the frame it pays out): it settles on the Low mark and the RX cap flickers (seen at 50 MW).
    /// </summary>
    public long MaxDemandRefill => DivCeil(RatedRaw + RatedRaw / 50, EfficiencyRaw);

    /// <summary>TX link consumer: adaptive, consumer priority 0 (served after every prioritised consumer).</summary>
    public const ushort TxConsumerPriority = 0;
    /// <summary>
    /// RX link producer priority. Group key = (priority*2+adaptive)*4+role; lower keys absorb the surplus first,
    /// so a producer with a lower key is throttled first. Vanilla: battery storage 5 (key 46), reactor/engine
    /// converter 6 (key 51), solar/wind 10 (key 87). 9 (key 79): Auto batteries (5) fill from the link, the link
    /// is used before reactors (6) and after solar/wind (10). Priority 1 (key 15) left Auto batteries uncharged.
    /// </summary>
    public const ushort RxProducerPriority = 9;

    public static long DivCeil(long flow, long eff) => eff <= 0 ? 0 : checked((flow * Fx.One + eff - 1) / eff);

    public static FundedConfig Create(decimal capacityKW, decimal efficiency)
    {
        if (capacityKW is < 1 or > 1_000_000) throw new ArgumentOutOfRangeException(nameof(capacityKW), "1..1000000 kW");
        if (efficiency is <= 0 or > 1) throw new ArgumentOutOfRangeException(nameof(efficiency), "(0, 1]");
        return new((long)(capacityKW * Fx.One), (long)(efficiency * Fx.One));
    }
}

internal enum FundedMode { Idle, Active, Draining, Faulted }

/// <summary>Node writes requested by one settlement step. Null = leave the node unchanged.</summary>
internal readonly record struct FundedWrites(long? Cap, long? Demand);

/// <summary>
/// One link's energy ledger and node controller. Settlement is converter-style: each side settles its own
/// published flow once per active tick. The RX cap only advertises energy already held in the buffer.
/// </summary>
internal sealed class FundedLedger(FundedConfig config)
{
    /// <summary>Rated output and efficiency; both may change while the link runs (output limit, distance).</summary>
    public FundedConfig Config { get; private set; } = config;
    public FundedMode Mode { get; private set; } = FundedMode.Idle;
    public string? FaultReason { get; private set; }

    // Buffer and cumulative totals (raw kJ). Identity: Credit - Debit - Discarded - Buffer == 0.
    public long Buffer { get; private set; }
    public long EnergyTx { get; private set; }        // sum Frame(P_tx): energy the TX consumer was supplied
    public long Credit { get; private set; }          // sum floor(eta * Frame(P_tx))
    public long Debit { get; private set; }           // sum Frame(-P_rx): energy the RX producer delivered
    public long Loss => EnergyTx - Credit;
    public long Discarded { get; private set; }       // buffer dropped on teardown (never created)
    public long Shortfall { get; private set; }       // energy delivered beyond the buffer (must stay 0)
    public long WatchdogDebit { get; private set; }   // part of Debit settled by the watchdog
    public long ConservationError => Credit - Debit - Discarded - Buffer;

    // Node state as last written by this controller.
    public long CapWritten { get; private set; }
    public long DemandWritten { get; private set; }
    public long Writes { get; private set; }
    public long LastTx { get; private set; }
    public long LastRx { get; private set; }          // <= 0
    /// <summary>Last simulation sequence whose publication was settled (by settlement or watchdog).</summary>
    public long SettledSeq { get; private set; } = long.MinValue;
    public long Settlements { get; private set; }

    // Bounds for anomaly checks: the largest values written during the last BoundWindow ticks.
    private const int BoundWindow = 4;
    private readonly long[] _capHistory = new long[BoundWindow];
    private readonly long[] _demandHistory = new long[BoundWindow];
    private int _quietTicks;
    private bool _refill, _drain;

    public bool NeedsNodes => Mode != FundedMode.Idle;

    /// <summary>
    /// Apply a new rated output and efficiency. Safe at any time: credit always uses the efficiency of its own tick,
    /// the debit is exact, so the identity holds across changes. Buffer thresholds follow the new rated output.
    /// </summary>
    public void Reconfigure(FundedConfig next) => Config = next;

    /// <summary>
    /// Settle the publication of simulation tick <paramref name="seq"/> and decide the next node writes.
    /// creditable: the tick's jobs surely ran (unpaused at both brackets). debitable: they may have run.
    /// rxPresent=false means the RX node vanished unexpectedly: the last observed flow is debited once.
    /// </summary>
    public FundedWrites Settle(long seq, long ptx, long prx, bool creditable, bool debitable, bool wantActive,
        bool rxPresent = true, bool byWatchdog = false, bool txAllowed = true)
    {
        if (seq <= SettledSeq)
            throw new InvalidOperationException($"publication {seq} settled twice (last {SettledSeq})");
        SettledSeq = seq;
        Settlements++;

        if (!rxPresent)
        {
            prx = LastRx;   // research 6.3: one more tick of the last observed output, covered by the reserve
            LastRx = 0;
        }
        if (ptx < 0 || prx > 0)
            Fault($"sign anomaly ptx={Fx.Kw(ptx)} prx={Fx.Kw(prx)} kW");
        long txBound = Max(_demandHistory), rxBound = Max(_capHistory);
        if (ptx > txBound)
            Fault($"TX flow {Fx.Kw(ptx)} kW above any recent demand {Fx.Kw(txBound)} kW");
        if (-prx > rxBound)
            Fault($"RX flow {Fx.Kw(-prx)} kW above any recent cap {Fx.Kw(rxBound)} kW");

        if (debitable && prx < 0)
        {
            long debit = Fx.Frame(-prx);
            Debit += debit;
            if (byWatchdog) WatchdogDebit += debit;
            Buffer -= debit;
        }
        if (creditable && ptx > 0)
        {
            long frame = Fx.Frame(ptx);
            long credit = Fx.Mul(frame, Config.EfficiencyRaw);
            EnergyTx += frame;
            Credit += credit;
            Buffer += credit;
        }
        if (Buffer < 0)
        {
            Shortfall += -Buffer;
            Debit += Buffer;   // keep the identity: shortfall is reported, not hidden in the buffer
            if (byWatchdog) WatchdogDebit += Buffer;
            Buffer = 0;
            Fault("buffer underrun");
        }
        LastTx = ptx;
        if (rxPresent) LastRx = prx;
        if (debitable)
        {
            // The window counts ticks whose jobs may have run: a paused tick collects and solves nothing.
            Shift(_capHistory);
            Shift(_demandHistory);
        }

        if (byWatchdog && Mode is FundedMode.Active or FundedMode.Draining)
            Fault("settlement missed a tick");
        if (Mode == FundedMode.Faulted)
            return Retire(ptx, prx);
        if (!wantActive)
        {
            if (Mode == FundedMode.Active) Mode = FundedMode.Draining;
            return Retire(ptx, prx);
        }
        if (Mode != FundedMode.Active)
        {
            Mode = FundedMode.Active;
            _quietTicks = 0;
        }
        return Control(prx, txAllowed);
    }

    /// <summary>
    /// Independent watchdog (Scene.Tick prefix): settle a publication nobody settled and fail closed.
    /// Brackets: credit only if both prefix samples were unpaused, debit if either was. An observation error
    /// cannot settle; it latches a fault and returns zero writes (the publication stays unsettled).
    /// </summary>
    public FundedWrites? Watch(long seq, bool previousPaused, bool paused, Func<(long Ptx, long Prx, bool RxPresent)> observe)
    {
        if (!IsStale(seq)) return null;
        (long Ptx, long Prx, bool RxPresent) o;
        try { o = observe(); }
        catch (Exception e) { return Emergency($"watchdog error: {e.GetType().Name}"); }
        return Settle(seq - 1, o.Ptx, o.Prx, !previousPaused && !paused, !previousPaused || !paused, false, o.RxPresent, byWatchdog: true);
    }

    /// <summary>Fail closed without settling: latch a fault and zero both outputs.</summary>
    public FundedWrites Emergency(string reason)
    {
        Fault(reason);
        _quietTicks = 0;
        return new(CapWritten != 0 ? SetCap(0) : null, DemandWritten != 0 ? SetDemand(0) : null);
    }

    /// <summary>Latch a fault: outputs go to zero and stay there for this ledger.</summary>
    public FundedMode Fault(string reason)
    {
        if (Mode != FundedMode.Faulted)
        {
            FaultReason = reason;
            Mode = FundedMode.Faulted;
            _quietTicks = 0;
        }
        return Mode;
    }

    /// <summary>Clear a latched fault once the ledger has fully retired (outputs zero, buffer discarded).</summary>
    public bool TryRearm()
    {
        if (Mode != FundedMode.Faulted || !Retired) return false;
        Mode = FundedMode.Idle;
        FaultReason = null;
        return true;
    }

    /// <summary>True once both outputs were written zero, observed zero for two settled ticks and the buffer was discarded.</summary>
    public bool Retired => CapWritten == 0 && DemandWritten == 0 && _quietTicks >= 2 && Buffer == 0;

    /// <summary>Watchdog test: true when a publication after seq-1 exists that nobody settled.</summary>
    public bool IsStale(long currentSeq) => NeedsNodes && !Retired && SettledSeq < currentSeq - 1;

    private FundedWrites Retire(long ptx, long prx)
    {
        long? cap = CapWritten != 0 ? SetCap(0) : null;
        long? demand = DemandWritten != 0 ? SetDemand(0) : null;
        if (cap.HasValue || demand.HasValue)
        {
            _quietTicks = 0;
            return new(cap, demand);
        }
        // Discard only after the zero writes were solved and two settled ticks published no flow.
        if (ptx == 0 && prx == 0 && LastRx == 0) _quietTicks++;
        else _quietTicks = 0;
        if (_quietTicks >= 2 && Buffer != 0)
        {
            Discarded += Buffer;
            Buffer = 0;
        }
        if (_quietTicks >= 2 && Mode == FundedMode.Draining)
            Mode = FundedMode.Idle;
        return default;
    }

    private FundedWrites Control(long prx, bool txAllowed)
    {
        var c = Config;
        // RX cap: funded production only (converter rule), never above rated.
        long funded = Buffer - c.Reserve;
        long capIdeal = funded > 0 ? Fx.FlowFloor(funded, c.RatedRaw) : 0;
        long? cap = null;
        if (capIdeal < CapWritten || capIdeal >= CapWritten + c.Step || (capIdeal == c.RatedRaw && CapWritten != c.RatedRaw))
            cap = SetCap(capIdeal);

        // TX demand: replace what RX used. Leaving [Low, High] latches a correction back to Target.
        long need = FundedConfig.DivCeil(-prx, c.EfficiencyRaw);
        long demand = need;
        if (Buffer < c.Low) _refill = true; else if (Buffer >= c.Target) _refill = false;
        if (Buffer > c.High) _drain = true; else if (Buffer <= c.Target) _drain = false;
        bool outside = _refill || _drain;
        if (_refill)
            demand = need + FundedConfig.DivCeil(Fx.FlowCeil(c.Target - Buffer, c.MaxDemand), c.EfficiencyRaw);
        else if (_drain)
            demand = need - Fx.FlowFloor(Buffer - c.Target, c.MaxDemand);
        demand = Math.Clamp(demand, 0, _refill ? c.MaxDemandRefill : c.MaxDemand);
        if (!txAllowed) demand = 0;   // battery protection: the buffer drains to its reserve, nothing is drawn
        long? write = null;
        if (demand != DemandWritten &&
            (Math.Abs(demand - DemandWritten) >= c.Step || outside || demand == 0 || demand == c.MaxDemand || demand == c.MaxDemandRefill))
            write = SetDemand(demand);
        return new(cap, write);
    }

    private long SetCap(long cap)
    {
        CapWritten = cap;
        _capHistory[0] = Math.Max(_capHistory[0], cap);
        Writes++;
        return cap;
    }

    private long SetDemand(long demand)
    {
        DemandWritten = demand;
        _demandHistory[0] = Math.Max(_demandHistory[0], demand);
        Writes++;
        return demand;
    }

    private void Shift(long[] history)
    {
        // history[0] is the current tick; keep values written in the last BoundWindow ticks plus the live value.
        for (int i = history.Length - 1; i > 0; i--) history[i] = history[i - 1];
        history[0] = history == _capHistory ? CapWritten : DemandWritten;
    }

    private static long Max(long[] values)
    {
        long m = 0;
        foreach (var v in values) m = Math.Max(m, v);
        return m;
    }

    public string Summary() => System.FormattableString.Invariant(
        $"mode={Mode} tx={Fx.Kw(LastTx)} kW rx={Fx.Kw(-LastRx)} kW buffer={Fx.Kw(Buffer)} kJ cap={Fx.Kw(CapWritten)} demand={Fx.Kw(DemandWritten)} | E_tx={Fx.Kw(EnergyTx)} credit={Fx.Kw(Credit)} E_rx={Fx.Kw(Debit)} loss={Fx.Kw(Loss)} discarded={Fx.Kw(Discarded)} shortfall={Fx.Kw(Shortfall)} watchdog={Fx.Kw(WatchdogDebit)} kJ error={ConservationError} raw writes={Writes}");
}

/// <summary>Directed links between electrical networks must form a DAG and never join one network to itself.</summary>
internal static class LinkGraph
{
    /// <summary>
    /// Accept links in the given order. A link is rejected if TX and RX are in the same network,
    /// or if its edge would close a cycle with the edges accepted before it.
    /// </summary>
    public static Dictionary<T, string> Reject<T>(IEnumerable<(T Link, int TxNet, int RxNet)> links) where T : notnull
    {
        var rejected = new Dictionary<T, string>();
        var edges = new Dictionary<int, List<int>>();
        foreach (var (link, tx, rx) in links)
        {
            if (tx == rx) { rejected[link] = "transmitter and receiver share one electrical network"; continue; }
            if (Reaches(edges, rx, tx)) { rejected[link] = "link would close a power loop between networks"; continue; }
            if (!edges.TryGetValue(tx, out var list)) edges[tx] = list = new();
            list.Add(rx);
        }
        return rejected;
    }

    private static bool Reaches(Dictionary<int, List<int>> edges, int from, int to)
    {
        var seen = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(from);
        while (stack.Count > 0)
        {
            int n = stack.Pop();
            if (n == to) return true;
            if (!seen.Add(n) || !edges.TryGetValue(n, out var next)) continue;
            foreach (var m in next) stack.Push(m);
        }
        return false;
    }
}
#endif
