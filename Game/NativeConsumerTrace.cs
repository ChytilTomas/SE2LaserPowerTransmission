using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

#if NATIVE_CONSUMER_TRACE
internal static class NativeConsumerTrace
{
    private const string Zero = "LPT TRACE 0";
    private const string Demand = "LPT TRACE 5";
    private const string LowDemand = "LPT TRACE 100";
    private const string PauseRetire = "LPT TRACE PAUSE RETIRE";
    private const string Retire = "LPT TRACE RETIRE";
    private const int DemandKW = 5000;
    private const int RetirementTimeoutTicks = 120;
    private static readonly Guid Electricity = new("bcded093-f5c0-4997-af3a-a6fbd853ad66");
    private static readonly HashSet<ConveyorSystemComponent> Connected = new();
    private static Fixture? _fixture;
    private static Scene? _scene;
    private static long _tick;
    private static string? _status;
    private static bool _cleanRetirement;

    public static void Declare(Feature feature)
    {
        feature.Prefix(typeof(Scene), "Tick", typeof(NativeConsumerTrace), nameof(BeforeTick), args: [typeof(bool)]);
        feature.Postfix(typeof(Scene), "Tick", typeof(NativeConsumerTrace), nameof(AfterTick), args: [typeof(bool)]);
        feature.Prefix(typeof(ResourceContainerComponent), "ResourceEntity_AdjustCharge",
            typeof(NativeConsumerTrace), nameof(BeforeDebit));
        feature.Postfix(typeof(ResourceContainerComponent), "ResourceEntity_AdjustCharge",
            typeof(NativeConsumerTrace), nameof(AfterDebit));
        feature.Postfix(typeof(ResourceDistributorComponent), "OnNodeChangedInternal",
            typeof(NativeConsumerTrace), nameof(OnDemandCollected));
        feature.Postfix(typeof(ResourceDistributorComponent), "Redistribute",
            typeof(NativeConsumerTrace), nameof(OnRedistribution));
    }

    private static void BeforeTick(Scene __instance)
    {
        if (!Hooks.IsTraceServer(__instance, out bool paused) || !__instance.IsCurrentThreadDCS())
            return;
        if (!ReferenceEquals(_scene, __instance))
        {
            if (_fixture is not null)
                Log.Write("Trace previous scene ended; outstanding observations discarded.");
            Volatile.Write(ref _fixture, null);
            _scene = __instance;
            _tick = 0;
            _status = null;
            Volatile.Write(ref _cleanRetirement, false);
        }
        _tick++;
        if (_fixture is not { } fixture)
            return;

        fixture.Prepare(_tick, paused);
        if (!__instance.IsEntityAlive(fixture.Node.Entity) || fixture.CloseRequested)
            return;

        var server = (Session)__instance.UserObject!;
        var (command, failure) = ReadFixture(server, fixture.Battery);
        if (failure is not null)
            Trace($"fixture invalid: {failure}; withdrawing demand and rejecting attribution");
        if (command == PauseRetire && !fixture.RetireRequested && !paused)
            Trace("pause-retirement armed; open the pause menu to request zero");
        if (command == Retire || (command == PauseRetire && paused))
            fixture.RetireRequested = true;
        if (paused || command is null || fixture.RetireRequested)
        {
            fixture.Suspended = paused || command is null;
            fixture.RequireZeroCommand = true;
        }
        else if (command == Zero)
        {
            fixture.RequireZeroCommand = false;
        }
        fixture.Command = command;
        int demand = command switch
        {
            Demand => DemandKW,
            LowDemand => 100,
            PauseRetire => fixture.RequestedKW,
            _ => 0
        };
        fixture.Request(!fixture.RequireZeroCommand && !fixture.Suspended &&
            !fixture.RetireRequested && fixture.CanRequestPower ? demand : 0);
        fixture.RememberRequest();
    }

    private static void AfterTick(Scene __instance)
    {
        if (!Hooks.IsTraceServer(__instance, out bool paused) || !__instance.IsCurrentThreadDCS() ||
            !ReferenceEquals(_scene, __instance) || __instance.UserObject is not Session server)
            return;
        if (_fixture is not { } fixture)
        {
            if (!paused)
                TryAttach(server);
            return;
        }
        if (!__instance.IsEntityAlive(fixture.Node.Entity))
        {
            if (fixture.CloseRequested)
            {
                Volatile.Write(ref _cleanRetirement, true);
                Volatile.Write(ref _fixture, null);
                Log.Write($"Trace tick={_tick} controlled retirement complete; owned consumer gone.");
            }
            else
            {
                fixture.ObserveLostConsumer(server, paused);
            }
            return;
        }
        if (fixture.CloseRequested)
            return;

        var (command, failure) = ReadFixture(server, fixture.Battery);
        if (paused || command is null)
        {
            if (failure is not null)
                Trace($"fixture invalid: {failure}; withdrawing demand and rejecting attribution");
            fixture.Suspended = true;
            fixture.RequireZeroCommand = true;
            fixture.Request(0);
        }
        if (!fixture.ConsumeTick(server, command, paused))
            return;

        server.MarkEntityForClose(fixture.Node.Entity);
        fixture.CloseRequested = true;
        Log.Write($"Trace tick={_tick} requested consumer close after zero redistribution and quiet tick; ledger credit=0.");
    }

    public static void OnWorldDetached(Scene scene)
    {
        if (!ReferenceEquals(Volatile.Read(ref _scene), scene))
            return;
        bool clean = Volatile.Read(ref _cleanRetirement) && Volatile.Read(ref _fixture) is null;
        Log.Write(clean
            ? "Trace session detached after confirmed consumer retirement; ledger credit=0."
            : "Trace session detached without a confirmed retirement; observations discarded; ledger credit=0.");
    }

    private static void TryAttach(Session server)
    {
        ResourceContainerInventoryComponent? selected = null;
        foreach (var entity in server.GetEntitiesOfType<ResourceContainerInventoryComponent>())
        {
            var candidate = entity.TryGet<ResourceContainerInventoryComponent>();
            if (candidate is null || ReadFixture(server, candidate).Command != Zero)
                continue;
            if (selected is not null)
            {
                Trace("multiple eligible stock batteries named LPT TRACE 0");
                return;
            }
            selected = candidate;
        }
        if (selected is null)
        {
            Trace("waiting for one eligible Survival static battery named LPT TRACE 0");
            return;
        }
        var grid = selected.Entity.TryGet<FunctionalBlockComponent>()!.Grid;
        var distributor = grid.Entity.TryGet<ResourceDistributorComponent>();
        if (distributor is null || selected.CurrentChargeFlowRate != FixedPoint.Zero)
        {
            Trace("waiting for a native distributor and zero initial supplier flow");
            return;
        }

        var node = ResourceNode.CreateConsumer(selected.ResourceType.Name, FixedPoint.Zero, 1, ResourceFlowType.Adaptive)
            .AttachTo(selected.Entity);
        Volatile.Write(ref _cleanRetirement, false);
        Volatile.Write(ref _fixture, new Fixture(selected, distributor, node));
        Trace("attached one consumer at zero demand; ledger credit=0");
    }

    private static (string? Command, string? Failure) ReadFixture(Session server, ResourceContainerInventoryComponent battery)
    {
        var entity = battery.Entity;
        if (!server.Scene.IsEntityAlive(entity.DEntity) || !server.IsEntityInScene(entity))
            return (null, "supplier no longer in scene");
        if (entity.TryGet<FunctionalBlockComponent>() is not { Functional: true } block || block.Data.Has<DisabledTag>())
            return (null, "supplier disabled or nonfunctional");
        if (block.Grid is not { GridClosing: false } grid || grid.CubeBlockStorage.CubeBlockCount != 1 ||
            grid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static ||
            grid.Entity.TryGet<ConveyorSystemComponent>() is not { } system)
            return (null, "grid closing, dynamic, or no longer a one-block fixture");
        if (battery.Mode != ContainerMode.Discharge || battery.ResourceType.Guid != Electricity ||
            server.TryGet<IGameMode>() is not { } gameMode || !gameMode.IsSurvival(entity))
            return (null, "requires a Survival electricity battery in Empty mode");

        Connected.Clear();
        system.ConveyorGroupConnections.GetConnectedSystems(system,
            new IConveyorGroupConnections.LinkFilterArgs(battery.ResourceType), Connected);
        foreach (var connected in Connected)
        {
            if (!ReferenceEquals(connected, system))
                return (null, "native electrical network no longer isolated");
        }

        string name = block.DisplayName.RawText;
        return name is Zero or Demand or LowDemand or Retire or PauseRetire
            ? (name, null) : (null, "unrecognized diagnostic name");
    }

    private static void BeforeDebit(ResourceContainerComponent component,
        ref ResourceContainerComponent.ResourceContainerData container, out long? __state)
    {
        __state = ReferenceEquals(Volatile.Read(ref _fixture)?.Battery, component)
            ? container.CurrentChargeValue.RawValue : null;
    }

    private static void AfterDebit(ResourceContainerComponent component,
        ref ResourceContainerComponent.ResourceContainerData container, ResourceFlow flow, long? __state)
    {
        var fixture = Volatile.Read(ref _fixture);
        if (__state is long before && fixture is not null && ReferenceEquals(fixture.Battery, component))
            fixture.RecordDebit(flow.CurrentFlow, before - container.CurrentChargeValue.RawValue);
    }

    private static void OnDemandCollected(ResourceDistributorComponent __instance, DEntity entity)
    {
        var fixture = Volatile.Read(ref _fixture);
        if (fixture is not null && entity == fixture.Node.Entity && ReferenceEquals(fixture.Distributor, __instance))
            Interlocked.Increment(ref fixture.DemandCollections);
    }

    private static void OnRedistribution(ResourceDistributorComponent __instance)
    {
        var fixture = Volatile.Read(ref _fixture);
        if (fixture is not null && ReferenceEquals(fixture.Distributor, __instance))
            Interlocked.Increment(ref fixture.Redistributions);
    }

    private static void Trace(string message)
    {
        if (_status == message)
            return;
        _status = message;
        Log.Write($"Trace {message}.");
    }

    private sealed class Fixture(ResourceContainerInventoryComponent battery,
        ResourceDistributorComponent distributor, DEntityContext node)
    {
        public ResourceContainerInventoryComponent Battery { get; } = battery;
        public ResourceDistributorComponent Distributor { get; } = distributor;
        public DEntityContext Node { get; } = node;
        public int Redistributions;
        public int DemandCollections;
        public bool Suspended;
        public bool RequireZeroCommand;
        public bool RetireRequested;
        public bool CloseRequested;
        public int RequestedKW => (int)_requested;
        private int _lostConsumerTicks;
        private bool _lossObservationEnded;
        public string? Command;
        public bool CanRequestPower => !_timedOut && (_requested > FixedPoint.Zero ? _grant is not null : _zeroConfirmed);
        private bool _draining = true;
        private bool _zeroConfirmed;
        private bool _timedOut;
        private bool _wasPaused;
        private int _drainTicks;
        private long _zeroPublicationTick;
        private FixedPoint _requested;
        private FixedPoint _requestAtTickStart;
        private int _samples;
        private long _supplierDebit;
        private FixedPoint _sampledFlow;
        private long _preparedTick;
        private long _lastConsumedTick;
        private long _generation;
        private Grant? _grant;

        public void Prepare(long tick, bool paused)
        {
            _preparedTick = tick;
            _samples = 0;
            _supplierDebit = 0;
            _sampledFlow = FixedPoint.Zero;
            Redistributions = 0;
            DemandCollections = 0;
            Suspended = paused;
            if (paused && !_wasPaused)
                Log.Write($"Trace tick={tick} paused; pending grant stays unconfirmed.");
            if (!paused && _wasPaused)
                Log.Write($"Trace tick={tick} resumed; retirement-pending={RetireRequested}; no paused interval accepted.");
            _wasPaused = paused;
        }

        public void RememberRequest() => _requestAtTickStart = _requested;

        public void Request(int kW)
        {
            if (_requested == kW)
                return;
            ref var nodeData = ref Node.GetWritePtr<ResourceNode>();
            nodeData.MaxResourcesIn = kW;
            _requested = kW;
            _draining = kW == 0;
            _zeroConfirmed = false;
            _zeroPublicationTick = 0;
            _drainTicks = 0;
            Log.Write($"Trace tick={_tick} request={kW} kW; previous allocation generation={_generation}.");
        }

        public void RecordDebit(FixedPoint flow, long debit)
        {
            _sampledFlow = flow;
            Interlocked.Add(ref _supplierDebit, debit);
            Interlocked.Increment(ref _samples);
        }

        public void ObserveLostConsumer(Session server, bool paused)
        {
            if (_lossObservationEnded)
                return;
            bool supplierAlive = server.Scene.IsEntityAlive(Battery.Entity.DEntity) && server.IsEntityInScene(Battery.Entity);
            FixedPoint? supplier = supplierAlive ? Battery.CurrentChargeFlowRate : null;
            if (_lostConsumerTicks == 0 || _samples != 0)
                Log.Write(FormattableString.Invariant(
                    $"Trace tick={_tick} unexpected consumer loss; supplier-alive={supplierAlive} supplier={supplier?.ToString() ?? "unavailable"} kW debit-raw={_supplierDebit}; no retirement acknowledgement or ledger credit."));
            if (paused)
                return;
            _lostConsumerTicks++;
            if (!supplierAlive || (supplier == FixedPoint.Zero && _supplierDebit == 0) || _lostConsumerTicks >= RetirementTimeoutTicks)
            {
                _lossObservationEnded = true;
                Log.Write($"Trace tick={_tick} lost-consumer observation ended; replacement blocked until a new session.");
            }
        }

        public bool ConsumeTick(Session server, string? command, bool paused)
        {
            if (_lastConsumedTick == _tick || _preparedTick != _tick)
            {
                Log.Write($"Trace tick={_tick} repeated or unmatched tick callback.");
                RequireZeroCommand = true;
                Request(0);
                return false;
            }
            _lastConsumedTick = _tick;

            if (!server.Scene.IsEntityAlive(Battery.Entity.DEntity) || !server.IsEntityInScene(Battery.Entity))
            {
                RetireRequested = true;
                Request(0);
                Trace("supplier ended; pending grant cannot be verified");
                return false;
            }
            var sink = Node.TryGet<ResourceFlow>(out var flow) ? flow.CurrentFlow : FixedPoint.Zero;
            var supplier = Battery.CurrentChargeFlowRate;
            int samples = Volatile.Read(ref _samples);
            var prior = _grant;
            var requestAtPublication = _requestAtTickStart;
            string result;
            if (paused || Suspended || command != Command ||
                (prior is { } p && p.Request != _requested))
                result = "stale or suspended";
            else if (samples > 1)
                result = "repeated supplier callback";
            else if (prior is { Sink.RawValue: > 0 } active)
            {
                long expected = ResourceUnit.FlowValueToFrameValue(active.Sink).RawValue;
                result = samples == 1 && active.Supplier == -active.Sink &&
                    _sampledFlow == active.Supplier && _supplierDebit == expected
                    ? "supplier debit matched prior assignment" : "unmatched supplier debit";
            }
            else
                result = _supplierDebit != 0 ? "unmatched supplier debit" : "no positive prior grant";

            int redistributions = Volatile.Read(ref Redistributions);
            int collections = Volatile.Read(ref DemandCollections);
            bool bothZero = sink == FixedPoint.Zero && supplier == FixedPoint.Zero;
            bool validFixture = command is not null && !paused && !Suspended && command == Command;
            bool solverObserved = redistributions > 0;
            bool drainTick = _draining && !paused && !_timedOut;
            var nativeDemand = Node.TryGet<ResourceNode>(out var nodeData) ? nodeData.MaxResourcesIn : (FixedPoint)(-1);

            if (solverObserved)
            {
                _generation += redistributions;
                bool accepted = validFixture && redistributions == 1;
                _grant = accepted ? new Grant(_generation, _tick, requestAtPublication, sink, supplier) : null;
                string supply = sink <= FixedPoint.Zero ? "zero" : sink >= requestAtPublication ? "full" : "partial";
                Log.Write(FormattableString.Invariant(
                    $"Trace tick={_tick} publication generation={_generation} redistribution-events={redistributions} demand-collections={collections} requested={requestAtPublication} kW native-demand={nativeDemand} kW consumer={sink} kW supplier={supplier} kW allocation={supply} eligible={accepted} command={command ?? "invalid"}."));
            }
            else if (prior is { } old && (sink != old.Sink || supplier != old.Supplier))
            {
                _grant = null;
                Log.Write($"Trace tick={_tick} assignment changed without an observed publication; generation invalidated.");
            }

            if (samples > 1 || result == "unmatched supplier debit" ||
                (_requested > FixedPoint.Zero && (redistributions > 1 || _grant is null)))
            {
                RequireZeroCommand = true;
                Request(0);
            }

            if (samples != 0 || solverObserved || collections != 0 || drainTick || _tick % 60 == 0)
                Log.Write(FormattableString.Invariant(
                    $"Trace tick={_tick} prior-generation={prior?.Generation ?? 0} generation={_generation} requested={_requested} kW native-demand={nativeDemand} kW prior-consumer={prior?.Sink ?? FixedPoint.Zero} kW prior-supplier={prior?.Supplier ?? FixedPoint.Zero} kW consumer={sink} kW supplier={supplier} kW observed-supplier={_sampledFlow} kW debit-raw={_supplierDebit} debit-kJ={_supplierDebit / 1_000_000m} samples={samples} redistribution-events={redistributions} demand-collections={collections} result={result}; ledger credit=0."));

            if (!bothZero || nativeDemand != FixedPoint.Zero)
            {
                _zeroPublicationTick = 0;
                _zeroConfirmed = false;
            }

            if (drainTick)
            {
                _drainTicks++;
                // A zero view alone is insufficient. Observe a native redistribution
                // with zero demand, then a later tick with no assigned flow or debit.
                if (bothZero && nativeDemand == FixedPoint.Zero && requestAtPublication == FixedPoint.Zero &&
                    solverObserved && _zeroPublicationTick == 0)
                {
                    _zeroPublicationTick = _tick;
                    Log.Write($"Trace tick={_tick} zero assignments published; generation={_generation}.");
                }
                if (_zeroPublicationTick != 0 && _zeroPublicationTick < _tick && _supplierDebit == 0 &&
                    _sampledFlow == FixedPoint.Zero && samples <= 1)
                {
                    _draining = false;
                    _zeroConfirmed = true;
                    Log.Write($"Trace tick={_tick} zero redistribution confirmed after quiet tick; publication tick={_zeroPublicationTick}.");
                }
                else if (_drainTicks >= RetirementTimeoutTicks)
                {
                    _timedOut = true;
                    RequireZeroCommand = true;
                    Log.Write($"Trace tick={_tick} zero-demand observation timed out after {_drainTicks} unpaused ticks; consumer retained at zero, no retirement.");
                }
            }

            return validFixture && (command is Retire or PauseRetire) && RetireRequested && !_timedOut && _zeroConfirmed &&
                _requested == FixedPoint.Zero && nativeDemand == FixedPoint.Zero && bothZero &&
                _supplierDebit == 0 && _sampledFlow == FixedPoint.Zero && samples <= 1;
        }
    }

    private sealed record Grant(long Generation, long Tick, FixedPoint Request, FixedPoint Sink, FixedPoint Supplier);
}
#endif
