namespace SE2LaserPowerTransmission.Electrical;

// Pure reference allocator. The caller must provide measurements from one settled
// simulation interval. No game adapter is enabled on build 4.0.0.3169.
internal sealed record Limits(decimal MaxRangeKm, decimal MaxTransmitterInputMW,
    decimal MaxReceiverOutputMW, decimal NearEfficiency, decimal FarEfficiency,
    decimal AtmosphereEfficiencyMultiplier, decimal DefaultSourceBatteryReserveFraction);

internal sealed record Pair(long TxGrid, long RxGrid, string TxTag, string RxTag, long TxBlock, long RxBlock, long Generation);
internal sealed record TestPath(decimal Km, bool Authorized, bool BothWorking,
    bool ShortClearPathConfirmed, bool ManualAtmosphere);
internal sealed record Supply(decimal CapacityMW, decimal LocalDemandMW,
    decimal? StoredMJ, decimal? StorageCapacityMJ);
internal readonly record struct Grant(decimal RequestMW, decimal Efficiency, Pair? Connection);
internal readonly record struct MeteredDebit(Pair Connection, long Frame, decimal MJ);

internal sealed class Allocation(Limits limits)
{
    // One explicitly matched pair per disposable world. Ambiguous extra links
    // are all rejected; no grid can relay or participate in two allocations.
    internal static Pair? Select(IReadOnlyList<Pair> pairs) =>
        pairs.Count == 1 && pairs[0].TxGrid != pairs[0].RxGrid &&
        !string.IsNullOrWhiteSpace(pairs[0].TxTag) && pairs[0].TxTag == pairs[0].RxTag
        ? pairs[0] : null;

    internal decimal Efficiency(decimal km, bool manualAtmosphere)
    {
        if (limits.MaxRangeKm <= 0 || limits.FarEfficiency is <= 0 or > 1 ||
            limits.NearEfficiency < limits.FarEfficiency || limits.NearEfficiency > 1 ||
            limits.AtmosphereEfficiencyMultiplier is <= 0 or > 1 ||
            km < 0 || km > limits.MaxRangeKm) return 0;
        decimal vacuum = limits.NearEfficiency +
            (limits.FarEfficiency - limits.NearEfficiency) * km / limits.MaxRangeKm;
        return vacuum * (manualAtmosphere ? limits.AtmosphereEfficiencyMultiplier : 1);
    }

    internal Grant Request(Pair? pair, TestPath path, Supply supply, decimal seconds,
        decimal demandMW, decimal inputCapMW, decimal receiverCapMW, decimal reserveFraction)
    {
        // Short controlled fixture only. Range curve above can be tested independently.
        if (pair is null || Select([pair]) is null || !path.Authorized || !path.BothWorking ||
            !path.ShortClearPathConfirmed || path.Km > 0.1m || seconds <= 0 ||
            reserveFraction is < 0 or > 1 || supply.LocalDemandMW < 0) return default;
        decimal eta = Efficiency(path.Km, path.ManualAtmosphere);
        if (eta <= 0) return default;
        decimal spare = supply.CapacityMW - supply.LocalDemandMW;
        if (supply.StoredMJ.HasValue || supply.StorageCapacityMJ.HasValue)
        {
            if (supply.StoredMJ is not decimal charge || supply.StorageCapacityMJ is not decimal capacity ||
                capacity <= 0 || charge < 0 || charge > capacity) return default;
            // Pessimistically attribute all local draw and all link draw to storage.
            spare = Math.Min(spare, (charge - capacity * reserveFraction) / seconds - supply.LocalDemandMW);
        }
        decimal output = Math.Min(demandMW, Math.Min(receiverCapMW, limits.MaxReceiverOutputMW));
        return new(Math.Max(0, Math.Min(Math.Min(spare, output / eta),
            Math.Min(inputCapMW, limits.MaxTransmitterInputMW))), eta, pair);
    }
}

// One instance per world, advanced even for disabled frames. Each settled source
// interval can fund at most one output interval. Unused energy is discarded.
internal sealed class Settlement
{
    private long lastFrame = -1;
    internal decimal BudgetMJ(long frame, Grant grant, decimal elapsedSeconds, MeteredDebit debit,
        decimal remainingDemandMJ, decimal receiverLimitMJ, Pair? activeConnection)
    {
        if (frame <= lastFrame) return 0;
        lastFrame = frame;
        if (activeConnection is null || activeConnection != grant.Connection ||
            debit.Connection != activeConnection || debit.Frame != frame || elapsedSeconds <= 0 || grant.Efficiency is <= 0 or > 1) return 0;
        decimal paid = Math.Min(grant.RequestMW * elapsedSeconds, debit.MJ);
        return Math.Max(0, Math.Min(paid * grant.Efficiency, Math.Min(remainingDemandMJ, receiverLimitMJ)));
    }
}