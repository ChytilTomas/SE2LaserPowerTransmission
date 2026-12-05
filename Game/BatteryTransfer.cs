using System.Reflection;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Items.ResourceContainers;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using SE2Core;
using SE2LaserPowerTransmission.Electrical;

namespace SE2LaserPowerTransmission.Game;

internal sealed class BatteryTransfer(Limits limits, FieldInfo? itemsConfiguration)
{
    private static readonly Guid ElectricityResourceId = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    private const string SourceName = "LPT TX";
    private const string AtmosphereSourceName = "LPT TX ATM";
    private const string DestinationName = "LPT RX";
    private const int TicksPerInterval = 60;
    internal const decimal FixtureInputMW = 5m;
    private const long RatioScale = 1_000_000;
    private readonly Allocation _allocation = new(limits);
    private readonly HashSet<ConveyorSystemComponent> _connectedSystems = new();
    private Session? _session;
    private Entity? _source;
    private Entity? _destination;
    private bool _atmosphere;
    private int _validTicks;
    private bool _mutationFailed;
    private string? _status;
    private long _nextBatteryDiagnostic;

    public void Tick(Session server, bool paused)
    {
        if (!ReferenceEquals(_session, server))
        {
            _session = server;
            _mutationFailed = false;
            _nextBatteryDiagnostic = 0;
            _status = null;
            Suspend("waiting for one LPT TX and one LPT RX");
            Log.Write($"Battery transfer server hook attached on DCS thread {Environment.CurrentManagedThreadId}.");
        }
        if (_mutationFailed)
            return;

        if (paused)
        {
            Suspend("server simulation paused");
            return;
        }

        FunctionalBlockComponent? source = null;
        FunctionalBlockComponent? destination = null;
        bool atmosphere = false;
        foreach (var entity in server.GetEntitiesOfType<ResourceContainerInventoryComponent>())
        {
            var block = entity.TryGet<FunctionalBlockComponent>();
            switch (block?.DisplayName.RawText)
            {
                case SourceName:
                case AtmosphereSourceName:
                    if (source is not null)
                    {
                        Suspend("duplicate source battery names");
                        return;
                    }
                    source = block;
                    atmosphere = block.DisplayName.RawText == AtmosphereSourceName;
                    break;
                case DestinationName:
                    if (destination is not null)
                    {
                        Suspend("duplicate destination battery names");
                        return;
                    }
                    destination = block;
                    break;
            }
        }

        if (source is null || destination is null)
        {
            Suspend("waiting for one LPT TX and one LPT RX");
            return;
        }
        var sourceGrid = source.Grid;
        var destinationGrid = destination.Grid;
        if (sourceGrid is null || destinationGrid is null || ReferenceEquals(sourceGrid, destinationGrid) ||
            !IsStationaryBatteryGrid(sourceGrid) || !IsStationaryBatteryGrid(destinationGrid))
        {
            Suspend("requires two distinct stationary grids");
            return;
        }
        bool sourceValid = TryReadBattery(source, ContainerMode.Discharge, out var from, out var sourceFailure);
        bool destinationValid = TryReadBattery(destination, ContainerMode.Charge, out var to, out var destinationFailure);
        if (!sourceValid || !destinationValid)
        {
            Suspend("battery validation failed");
            long now = Environment.TickCount64;
            if (now >= _nextBatteryDiagnostic)
            {
                _nextBatteryDiagnostic = now + 5000;
                LogBatteryValidation("Source", source, ContainerMode.Discharge, sourceFailure);
                LogBatteryValidation("Destination", destination, ContainerMode.Charge, destinationFailure);
            }
            return;
        }

        if (!AreElectricallySeparate(sourceGrid, destinationGrid, from.Container.ResourceType))
        {
            Suspend("requires separate native electrical networks");
            return;
        }

        var start = sourceGrid.GetWorldTransform(source.GetFirstOccupiedCell()).Position;
        var end = destinationGrid.GetWorldTransform(destination.GetFirstOccupiedCell()).Position;
        var metres = (end - start).Length();
        if (!double.IsFinite(metres) || metres < 3 || metres > 100 ||
            !IsClear(server, source, destination, sourceGrid, destinationGrid, start, end, out _))
        {
            Suspend("requires a clear path between 3 and 100 metres");
            return;
        }

        decimal efficiency = _allocation.Efficiency((decimal)metres / 1000m, atmosphere);
        decimal supplyKJ = Math.Min(from.FirstChargeKJ, from.TotalKJ - from.CapacityKJ * limits.DefaultSourceBatteryReserveFraction);
        decimal roomKJ = Math.Min(to.FirstCapacityKJ - to.FirstChargeKJ, to.CapacityKJ - to.TotalKJ);
        if (supplyKJ <= 0 || roomKJ <= 0 || efficiency <= 0 ||
            limits.DefaultSourceBatteryReserveFraction is < 0 or > 1)
        {
            Suspend("source reserve or destination capacity reached");
            return;
        }

        if (!ReferenceEquals(_source, source.Entity) || !ReferenceEquals(_destination, destination.Entity) ||
            _atmosphere != atmosphere)
        {
            LaserBeam.Hide();
            _source = source.Entity;
            _destination = destination.Entity;
            _atmosphere = atmosphere;
            _validTicks = 0;
        }
        Report("ready");
        if (++_validTicks < TicksPerInterval)
            return;
        _validTicks = 0;

        // Native rates are kW. One 60-tick interval can spend that many kJ.
        decimal inputKJ = Math.Min(FixtureInputMW, limits.MaxTransmitterInputMW) * 1000m;
        inputKJ = Math.Min(inputKJ, (decimal)from.Container.Definition.MaxDischargeRate);
        decimal outputKJ = Math.Min(roomKJ, Math.Min(limits.MaxReceiverOutputMW * 1000m,
            (decimal)to.Container.Definition.MaxChargingRate));
        decimal requestedKJ = Math.Min(supplyKJ, Math.Min(inputKJ, outputKJ / efficiency));
        long debitSteps = RatioSteps(requestedKJ, from.FirstCapacityKJ);
        if (debitSteps == 0 || RatioSteps(debitSteps * from.FirstCapacityKJ / RatioScale * efficiency,
                to.FirstCapacityKJ) == 0)
        {
            LaserBeam.Hide();
            return;
        }

        // The module metadata is the saved energy. Its tracked setter makes the next
        // native inventory job recalculate the container. A confirmed debit funds this
        // one credit only, with no pending balance to carry into a later interval.
        if (!TryWriteCharge(from, from.FirstRatio.RawValue - debitSteps, out decimal sourceAfterKJ))
            return;
        decimal debitedKJ = from.TotalKJ - sourceAfterKJ;
        if (debitedKJ <= 0 || debitedKJ > requestedKJ)
        {
            StopAfterWriteFailure($"source debit {debitedKJ} kJ outside requested {requestedKJ} kJ");
            return;
        }
        long creditSteps = RatioSteps(Math.Min(outputKJ, debitedKJ * efficiency), to.FirstCapacityKJ);
        if (!TryWriteCharge(to, to.FirstRatio.RawValue + creditSteps, out decimal destinationAfterKJ))
            return;
        decimal creditedKJ = destinationAfterKJ - to.TotalKJ;
        if (creditedKJ <= 0 || creditedKJ > outputKJ || creditedKJ > debitedKJ * efficiency)
        {
            StopAfterWriteFailure($"destination credit {creditedKJ} kJ outside confirmed debit budget");
            return;
        }
        LaserBeam.Publish(server.Scene, start, end, creditedKJ / 1000m, debitedKJ / 1000m);
        Log.Write(FormattableString.Invariant(
            $"Battery transfer: {metres:F2} m, atmosphere={atmosphere}, eta={efficiency:F6}, source {from.TotalKJ:F3}->{from.TotalKJ - debitedKJ:F3} kJ, destination {to.TotalKJ:F3}->{to.TotalKJ + creditedKJ:F3} kJ, debit={debitedKJ:F3} kJ, credit={creditedKJ:F3} kJ, loss={debitedKJ - creditedKJ:F3} kJ."));
    }

    private bool TryReadBattery(FunctionalBlockComponent block, ContainerMode mode, out Battery battery, out string? failure)
    {
        battery = default;
        failure = "block.Functional is false";
        if (!block.Functional)
            return false;
        failure = "block has DisabledTag";
        if (block.Data.Has<DisabledTag>())
            return false;
        var container = block.Entity.TryGet<ResourceContainerInventoryComponent>();
        var slots = block.Entity.TryGet<InventorySlotsServerComponent>();
        failure = "battery resource container missing";
        if (container is null)
            return false;
        failure = "inventory slots component missing";
        if (slots is null)
            return false;
        failure = "inventory slots empty or uninitialized";
        if (slots.Inventories.IsDefaultOrEmpty)
            return false;
        failure = "resource definition GUID differs from electricity";
        if (container.ResourceType.Guid != ElectricityResourceId)
            return false;
        failure = "internal mode differs from expected";
        if (container.Mode != mode)
            return false;
        failure = "CurrentChargeFlowRate is nonzero";
        if (container.CurrentChargeFlowRate != FixedPoint.Zero)
            return false;
        failure = "resource container item configuration unavailable";
        if (itemsConfiguration?.GetValue(container) is not ResourceContainerItemsConfiguration config)
            return false;

        // The native setter matches the first occurrence across the shared inventory.
        var first = slots.Inventories[0];
        failure = "slot 0 does not contain exactly one item stack";
        if (first.Items.Length != 1)
            return false;
        var firstItem = first.Items[0];
        ref readonly var inventory = ref first.Data.GetReadPtr<InventoryComponent.InventoryData>();
        int firstIndex = inventory.PerInventoryData[first.InventoryIndex].StartingIndex;
        for (int i = 0; i < firstIndex; i++)
        {
            failure = "matching item precedes slot 0 in shared inventory";
            if (inventory.Items[i].Definition == firstItem.Definition)
                return false;
        }
        failure = "slot 0 definition missing from configuration";
        if (!config.Containers.TryGetValue(firstItem.Definition, out var firstDefinition))
            return false;
        failure = "slot 0 MaxStored is nonpositive";
        if (firstDefinition.MaxStored <= FixedPoint.Zero)
            return false;
        failure = "slot 0 MaxStored is not a whole kJ";
        if (firstDefinition.MaxStored.RawValue % RatioScale != 0)
            return false;
        failure = "slot 0 is missing charge metadata";
        if (firstItem.MetaData is not ResourceContainerItemMetaData firstMetadata)
            return false;

        decimal capacity = 0;
        decimal total = 0;
        foreach (var slot in slots.Inventories)
        {
            foreach (var item in slot.Items)
            {
                failure = "module stack amount is not one";
                if (item.Amount != FixedPoint.One)
                    return false;
                failure = "module charge metadata missing";
                if (item.MetaData is not ResourceContainerItemMetaData metadata)
                    return false;
                failure = "module FillRatio is outside [0, 1]";
                if (metadata.FillRatio < FixedPoint.Zero || metadata.FillRatio > FixedPoint.One)
                    return false;
                failure = "module definition missing from configuration";
                if (!config.Containers.TryGetValue(item.Definition, out var definition))
                    return false;
                failure = "module resource differs from battery resource";
                if (definition.Resource != container.ResourceType)
                    return false;
                failure = "module MaxStored is nonpositive";
                if (definition.MaxStored <= FixedPoint.Zero)
                    return false;
                capacity += (decimal)definition.MaxStored;
                total += (decimal)(definition.MaxStored * metadata.FillRatio);
            }
        }
        // Confirm that the last native sync finished before spending any more energy.
        failure = "module capacity sum differs from MaxChargeValue";
        if (capacity != (decimal)container.MaxChargeValue)
            return false;
        failure = "module charge sum differs from CurrentChargeValue";
        if (total != (decimal)container.CurrentChargeValue)
            return false;

        battery = new Battery(container, first, firstItem, firstMetadata.FillRatio, (decimal)firstDefinition.MaxStored,
            capacity, total);
        failure = null;
        return true;
    }

    private void LogBatteryValidation(string endpoint, FunctionalBlockComponent block,
        ContainerMode expected, string? failure)
    {
        var container = block.Entity.TryGet<ResourceContainerInventoryComponent>();
        var slots = block.Entity.TryGet<InventorySlotsServerComponent>();
        string modules = "unavailable";
        if (slots is not null && !slots.Inventories.IsDefault)
        {
            decimal count = 0;
            foreach (var slot in slots.Inventories)
            {
                foreach (var item in slot.Items)
                {
                    if (item.MetaData is ResourceContainerItemMetaData)
                        count += (decimal)item.Amount;
                }
            }
            modules = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        string mode = container is null ? "unavailable" : $"{container.Mode} ({(int)container.Mode})";
        string resource = container is null ? "unavailable" : container.ResourceType.Guid.ToString("D");
        string flow = "native flow unavailable";
        if (container is not null)
        {
            decimal raw = container.CurrentChargeFlowRate.RawValue;
            decimal input = Math.Max(0, raw);
            decimal output = Math.Max(0, -raw);
            flow = FormattableString.Invariant(
                $"native input={input / RatioScale} kW (raw={input}), output={output / RatioScale} kW (raw={output}), signed raw={raw}, scale={RatioScale} raw/kW");
        }
        Log.Write($"Battery validation [{endpoint}]: enabled={!block.Data.Has<DisabledTag>()}, functional={block.Functional}, internal mode={mode}, expected={expected} ({(int)expected}), installed modules={modules}, resource ID={resource}, expected electricity ID={ElectricityResourceId:D}, {flow}, condition={failure ?? "passed"}.");
        if (failure == "module charge sum differs from CurrentChargeValue" &&
            container is not null && slots is not null &&
            itemsConfiguration?.GetValue(container) is ResourceContainerItemsConfiguration config)
        {
            var charges = new List<string>();
            decimal sumRaw = 0;
            for (int slotIndex = 0; slotIndex < slots.Inventories.Length; slotIndex++)
            {
                var items = slots.Inventories[slotIndex].Items;
                for (int itemIndex = 0; itemIndex < items.Length; itemIndex++)
                {
                    var item = items[itemIndex];
                    var metadata = (ResourceContainerItemMetaData)item.MetaData!;
                    long chargeRaw = (config.Containers[item.Definition].MaxStored * item.Amount * metadata.FillRatio).RawValue;
                    sumRaw += chargeRaw;
                    charges.Add(FormattableString.Invariant($"slot {slotIndex} item {itemIndex}={chargeRaw}"));
                }
            }
            long aggregateRaw = container.CurrentChargeValue.RawValue;
            Log.Write(FormattableString.Invariant(
                $"Battery charge sync [{endpoint}]: modules raw=[{string.Join(", ", charges)}], sum raw={sumRaw}, aggregate raw={aggregateRaw}, difference raw (sum - aggregate)={sumRaw - aggregateRaw}, scale={RatioScale} raw/kJ."));
        }
    }

    private bool TryWriteCharge(Battery battery, long ratio, out decimal storedKJ)
    {
        storedKJ = battery.TotalKJ;
        try
        {
            if (ratio is < 0 or > RatioScale)
                throw new InvalidOperationException("Battery ratio outside storage bounds.");
            battery.FirstSlot.SetItemMetadataByDefinition(battery.FirstItem.Definition,
                new ResourceContainerItemMetaData { FillRatio = new FixedPoint(ratio) });
            if (battery.FirstSlot.TryGetItemMetadataByDefinition(battery.FirstItem.Definition)
                is not ResourceContainerItemMetaData confirmed || confirmed.FillRatio.RawValue != ratio)
                throw new InvalidOperationException("Battery charge readback did not confirm the requested ratio.");
            storedKJ = battery.TotalKJ - battery.FirstChargeKJ + battery.FirstCapacityKJ * (decimal)confirmed.FillRatio;
            return true;
        }
        catch (Exception exception)
        {
            StopAfterWriteFailure($"storage write could not be confirmed ({exception.Message})");
            return false;
        }
    }

    private static long RatioSteps(decimal kJ, decimal capacityKJ) =>
        kJ <= 0 ? 0 : (long)decimal.Floor(kJ * RatioScale / capacityKJ);

    private static bool IsStationaryBatteryGrid(CubeGridComponent grid) =>
        grid.Data.TryGet(out RigidBodyData motion) &&
        motion.LinearVelocity.LengthSquared() <= 0.0001f && motion.AngularVelocity.LengthSquared() <= 0.0001f;

    private bool AreElectricallySeparate(CubeGridComponent sourceGrid, CubeGridComponent destinationGrid,
        ResourceTypeDefinition electricity)
    {
        var sourceSystem = sourceGrid.Entity.TryGet<ConveyorSystemComponent>();
        var destinationSystem = destinationGrid.Entity.TryGet<ConveyorSystemComponent>();
        if (sourceSystem is null || destinationSystem is null || ReferenceEquals(sourceSystem, destinationSystem))
            return false;

        // Electricity traverses the same resource-filtered links used by the native distributor.
        _connectedSystems.Clear();
        sourceSystem.ConveyorGroupConnections.GetConnectedSystems(sourceSystem,
            new IConveyorGroupConnections.LinkFilterArgs(electricity), _connectedSystems);
        return !_connectedSystems.Contains(destinationSystem);
    }

    internal static bool IsClear(Session server, FunctionalBlockComponent source, FunctionalBlockComponent destination,
        CubeGridComponent sourceGrid, CubeGridComponent destinationGrid, Vector3D start, Vector3D end,
        out SweepQueryHit? obstruction)
    {
        obstruction = null;
        var physics = server.Get<IPhysics>();
        var sourcePhysics = sourceGrid.Entity.TryGet<GridPhysicsComponent>();
        var destinationPhysics = destinationGrid.Entity.TryGet<GridPhysicsComponent>();
        if (physics is null || sourcePhysics is null || destinationPhysics is null)
            return false;

        using var ray = RayCastArgs.CreateFromTo(start, end);
        Buffer<SweepQueryHit> hits = default;
        try
        {
            // Request sub-collider hits so that a battery hit cannot hide another block
            // on the same body. Unknown hits block the link.
            physics.CastRay(hits, in ray, CollisionPresetType.AllHits);
            bool clear = true;
            double closest = double.PositiveInfinity;
            var direction = end - start;
            foreach (ref readonly var hit in hits.ReadOnlyData)
            {
                // Native all-hit queries can report terrain past the requested endpoint.
                if (Vector3D.Dot(hit.Position - end, direction) > 0)
                    continue;
                if (hit.Body == sourcePhysics.DEntity &&
                    ReferenceEquals(sourcePhysics.TryGetEntityFromSubCollider(hit.SubCollider), source.Entity))
                    continue;
                if (hit.Body == destinationPhysics.DEntity &&
                    ReferenceEquals(destinationPhysics.TryGetEntityFromSubCollider(hit.SubCollider), destination.Entity))
                    continue;
                clear = false;
                if (hit.Fraction < closest && double.IsFinite(hit.Fraction) &&
                    double.IsFinite(hit.Position.X) && double.IsFinite(hit.Position.Y) && double.IsFinite(hit.Position.Z))
                {
                    closest = hit.Fraction;
                    obstruction = hit;
                }
            }
            return clear;
        }
        finally
        {
            hits.Dispose();
        }
    }

    private void Suspend(string reason)
    {
        LaserBeam.Hide();
        _source = null;
        _destination = null;
        _validTicks = 0;
        Report(reason);
    }

    private void StopAfterWriteFailure(string reason)
    {
        _mutationFailed = true;
        Suspend(reason);
    }

    private void Report(string status)
    {
        if (_status == status)
            return;
        _status = status;
        Log.Write($"Battery link: {status}.");
    }

    private readonly record struct Battery(ResourceContainerInventoryComponent Container, InventoryComponent FirstSlot,
        ItemStack FirstItem, FixedPoint FirstRatio, decimal FirstCapacityKJ, decimal CapacityKJ, decimal TotalKJ)
    {
        public decimal FirstChargeKJ => FirstCapacityKJ * (decimal)FirstRatio;
    }
}
