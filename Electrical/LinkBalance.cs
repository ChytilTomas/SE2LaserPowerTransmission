#if DIRECTIONAL_POWER
using System.Globalization;

namespace SE2LaserPowerTransmission.Electrical;

// Gameplay balance of the funded directional link: pure model, no game types. Every number comes from
// directional-power.json ("balance"), so tuning never needs a rebuild. Used by the game adapter and the offline checks.
// Units: kW, metres, fractions; raw values are FixedPoint (1 raw = 1e-6) like FundedLedger.

internal sealed record LinkBalance
{
    public decimal MinDistanceM { get; init; } = 3m;
    public decimal MaxDistanceM { get; init; } = 50_000m;
    /// <summary>Hard limit of gross power delivered by one receiver.</summary>
    public decimal MaxGrossRxKW { get; init; } = 50_000m;
    public decimal TxStandbyKW { get; init; } = 10m;
    public decimal RxStandbyKW { get; init; } = 10m;
    public decimal RxActiveKW { get; init; } = 50m;
    /// <summary>TX operating power while transmitting, linear in distance between the two values.</summary>
    public decimal TxActiveNearKW { get; init; } = 250m;
    public decimal TxActiveFarKW { get; init; } = 2_500m;
    public decimal EfficiencyNear { get; init; } = 0.98m;
    public decimal EfficiencyFar { get; init; } = 0.85m;
    /// <summary>Operating supply must hold this long before a link starts or recovers (ticks, 60 per second).</summary>
    public int StartHoldTicks { get; init; } = 60;
    /// <summary>Operating supply may be missing this long before the endpoint shuts down.</summary>
    public int ShutdownTicks { get; init; } = 30;
    /// <summary>After a shutdown the supply must hold this long before the endpoint recovers.</summary>
    public int RecoveryHoldTicks { get; init; } = 300;
    /// <summary>Battery protection resumes this many percentage points above the configured minimum.</summary>
    public decimal BatteryResumeMarginPct { get; init; } = 3m;
    public decimal DefaultMinBatteryPct { get; init; } = 25m;
    /// <summary>Slider limits and step of the configured maximum output.</summary>
    public decimal MinOutputKW { get; init; } = 100m;
    public decimal OutputStepKW { get; init; } = 100m;

    public void Validate()
    {
        static void Need(bool ok, string message) { if (!ok) throw new ArgumentException("directional-power.json balance: " + message); }
        Need(MinDistanceM > 0 && MaxDistanceM > MinDistanceM, "distance range must be positive and increasing");
        Need(MaxGrossRxKW is >= 1 and <= 1_000_000, "maxGrossRxMW out of range");
        Need(TxStandbyKW >= 0 && RxStandbyKW >= 0 && RxActiveKW >= 0, "consumption must be >= 0");
        Need(TxActiveNearKW >= 0 && TxActiveFarKW >= TxActiveNearKW, "TX active consumption must be >= 0 and not fall with distance");
        Need(EfficiencyNear is > 0 and <= 1 && EfficiencyFar is > 0 and <= 1 && EfficiencyFar <= EfficiencyNear, "efficiency must be in (0,1] and not rise with distance");
        Need(StartHoldTicks >= 1 && ShutdownTicks >= 1 && RecoveryHoldTicks >= 1, "hold times must be positive");
        Need(BatteryResumeMarginPct is >= 0 and <= 50 && DefaultMinBatteryPct is >= 0 and <= 100, "battery percentages out of range");
        Need(MinOutputKW >= 1 && MinOutputKW <= MaxGrossRxKW && OutputStepKW >= 1, "output slider limits out of range");
    }

    public decimal Clamp(decimal distance) => Math.Clamp(distance, MinDistanceM, MaxDistanceM);

    private decimal Blend(decimal near, decimal far, decimal distance)
    {
        decimal t = (Clamp(distance) - MinDistanceM) / (MaxDistanceM - MinDistanceM);
        return near + (far - near) * t;
    }

    private static long Raw(decimal kw) => (long)decimal.Round(kw * Fx.One, MidpointRounding.AwayFromZero);

    public decimal Efficiency(decimal distance) => Blend(EfficiencyNear, EfficiencyFar, distance);
    public long EfficiencyRaw(decimal distance) => Raw(Efficiency(distance));
    public long TxActiveRaw(decimal distance) => Raw(Blend(TxActiveNearKW, TxActiveFarKW, distance));
    public long TxStandbyRaw => Raw(TxStandbyKW);
    public long RxStandbyRaw => Raw(RxStandbyKW);
    public long RxActiveRaw => Raw(RxActiveKW);
    public long MaxGrossRaw => Raw(MaxGrossRxKW);

    /// <summary>The configured output limit snapped to the slider grid and clamped to [MinOutputKW, MaxGrossRxKW].</summary>
    public decimal SnapOutput(decimal kw)
    {
        decimal snapped = decimal.Round(kw / OutputStepKW, MidpointRounding.AwayFromZero) * OutputStepKW;
        return Math.Clamp(snapped, MinOutputKW, MaxGrossRxKW);
    }
}

/// <summary>Player-set TX options. Output is the limit of gross power delivered at the receiver.</summary>
internal sealed record TxSettings(decimal OutputKW, bool ProtectBattery, decimal MinBatteryPct)
{
    public static TxSettings Default(LinkBalance balance) => new(balance.MaxGrossRxKW, false, balance.DefaultMinBatteryPct);
    public TxSettings Normalize(LinkBalance balance) =>
        new(balance.SnapOutput(OutputKW), ProtectBattery, Math.Clamp(decimal.Round(MinBatteryPct), 0, 100));
}

internal enum OpState { Off, Standby, Starting, Running, Starved }

/// <summary>
/// Local operating power of one endpoint, one all-or-nothing native consumer. Off consumes nothing. Standby draws the
/// standby value. A link wants the active value: the endpoint is Ready only after the supply held for StartHoldTicks
/// (Starting), drops to Starved when it is missing for ShutdownTicks, and recovers (supply held RecoveryHoldTicks) on its own.
/// Observation is ignored for SettleTicks after each demand change, which covers collect and solve lag.
/// </summary>
internal sealed class OperatingPower(LinkBalance balance)
{
    public const int SettleTicks = 3;
    public OpState State { get; private set; } = OpState.Off;
    /// <summary>Demand last written to the node (raw kW).</summary>
    public long Demand { get; private set; }
    /// <summary>The last observation said the node was supplied (meaningful only when Demand &gt; 0).</summary>
    public bool Supplied { get; private set; }
    public bool Ready => State == OpState.Running;
    /// <summary>True once this endpoint shut down for lack of power and has not yet recovered.</summary>
    public bool Recovering { get; private set; }
    public int Held { get; private set; }
    public long Shutdowns { get; private set; }
    private int _missing, _settle;

    /// <summary>
    /// Advance one simulated tick. Returns the demand to write when it changed, else null.
    /// counted=false (paused) freezes all counters.
    /// </summary>
    public long? Step(bool enabled, bool wantActive, long standby, long active, bool supplied, bool counted, bool restore = false)
    {
        if (!counted) return null;
        Supplied = enabled && supplied && Demand > 0;
        long target;
        if (!enabled)
        {
            State = OpState.Off;
            Recovering = false;
            Held = _missing = 0;
            target = 0;
        }
        else if (!wantActive)
        {
            if (State is OpState.Off or OpState.Starting or OpState.Running or OpState.Starved)
                Held = _missing = 0;
            State = OpState.Standby;
            Recovering = false;
            target = standby;
        }
        else
        {
            target = active;
            if (State is OpState.Off or OpState.Standby)
            {
                // A link restored from a save was already running: no start hold, supply loss is still caught by Running.
                State = restore ? OpState.Running : OpState.Starting;
                Held = _missing = 0;
            }
            if (_settle == 0 && Demand == active)
                Observe();
        }
        if (_settle > 0) _settle--;
        if (target == Demand) return null;
        Demand = target;
        _settle = SettleTicks;
        Held = _missing = 0;
        return target;
    }

    private void Observe()
    {
        switch (State)
        {
            case OpState.Starting or OpState.Starved:
                Held = Supplied ? Held + 1 : 0;
                if (Held >= (State == OpState.Starting && !Recovering ? balance.StartHoldTicks : balance.RecoveryHoldTicks))
                {
                    State = OpState.Running;
                    Recovering = false;
                    Held = _missing = 0;
                }
                break;
            case OpState.Running:
                _missing = Supplied ? 0 : _missing + 1;
                if (_missing >= balance.ShutdownTicks)
                {
                    State = OpState.Starved;
                    Recovering = true;
                    Held = _missing = 0;
                    Shutdowns++;
                }
                break;
        }
    }

    /// <summary>Why the endpoint is not running, for the terminal. Null when Ready.</summary>
    public string? Diagnostic => State switch
    {
        OpState.Off => null,
        OpState.Starting => Supplied ? "Operating power stabilising" : "Insufficient operating power",
        OpState.Starved => Supplied ? "Operating power restored, recovering" : "Insufficient operating power, shut down",
        _ => null,
    };
}

/// <summary>Battery protection: stop drawing below the minimum charge, resume above it with a margin.</summary>
internal sealed class BatteryGuard
{
    public bool Limiting { get; private set; }

    /// <summary>chargePct null = no batteries on the network (nothing to protect).</summary>
    public bool Update(bool enabled, decimal? chargePct, decimal minPct, decimal marginPct)
    {
        if (!enabled || chargePct is null) { Limiting = false; return false; }
        decimal resume = Math.Min(100m, minPct + marginPct);
        if (Limiting) { if (chargePct >= resume) Limiting = false; }
        else if (chargePct < minPct) Limiting = true;
        return Limiting;
    }
}

internal static class Units
{
    private static string F(decimal value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Raw kW to kW below 1000 and MW above. Whole watts are never needed, so three significant steps are enough.</summary>
    public static string Power(long rawKw)
    {
        decimal kw = Fx.Dec(rawKw);
        return Math.Abs(kw) >= 1000m ? F(kw / 1000m, "0.###") + " MW" : F(kw, "0.##") + " kW";
    }

    public static string PowerKw(decimal kw) => Power((long)(kw * Fx.One));

    /// <summary>Raw kJ (kW·s) to Wh-based energy: kWh below 1000, MWh above, GWh above 1000 MWh.</summary>
    public static string Energy(long rawKj)
    {
        decimal kwh = Fx.Dec(rawKj) / 3600m;
        decimal abs = Math.Abs(kwh);
        if (abs >= 1_000_000m) return F(kwh / 1_000_000m, "0.###") + " GWh";
        if (abs >= 1000m) return F(kwh / 1000m, "0.###") + " MWh";
        return F(kwh, "0.###") + " kWh";
    }

    public static string Distance(decimal metres) =>
        metres >= 1000m ? F(metres / 1000m, "0.###") + " km" : F(metres, "0.#") + " m";

    /// <summary>Simulation ticks (60 per second) as m:ss or h:mm:ss.</summary>
    public static string Duration(long ticks)
    {
        long seconds = Math.Max(0, ticks) / 60;
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }

    public static string Percent(decimal fraction) => F(fraction * 100m, "0.##") + " %";
}
#endif
