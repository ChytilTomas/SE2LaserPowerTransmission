#if WIRELESS_LINK
using Keen.VRage.Library.Mathematics;
using System.Text.Json;
using Keen.VRage.DCS.Components;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Armors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Production;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using Keen.Game2.Simulation.WorldObjects.Shared.Visuals.Lights;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal sealed class WirelessLink(Guid id)
{
    private static readonly Guid TransmitterDefinition = OpticalTracking.TxDefinition;
    private static readonly Guid ReceiverDefinition = OpticalTracking.RxDefinition;
    private static readonly Dictionary<Guid, WirelessLink> Links = new();
    private static readonly Dictionary<Guid, WirelessPairing.Status> Statuses = new();
    private static readonly Dictionary<Guid, PowerableBlockComponent> Endpoints = new();
    private static readonly HashSet<Guid> Duplicates = new();
    private static Session? _session;
    private static bool _connecting;
    private Edge? _active;
    private string? _lastDisconnect;
    // Startup runs from validated alignment and LOS to activation, timed to the power-up audio peak.
    private const double StartupSeconds = LaserBeam.StartupSeconds;
    private long _startingAt;
    // Restored link: beam and audio wait for the supply, at most until the power has held past the shutdown hold (1.6 s).
    private const int ConfirmTicks = 96;
    private int _confirm;
#if DIRECTIONAL_POWER
    // A pair that was not made by the player in this session comes from the save: it resumes silently and without start holds.
    // Disconnect() clears _resume on every wait, so this separate flag lasts until the first activation.
    private bool _restored = !WirelessPairing.PairedNow.Contains(id);
#else
    private bool _restored;
#endif
    private bool _resume;
    private string _status = "Paired";
    private double _distance;
    private string _alignment = "Unavailable";
    private string _obstruction = "Not checked";
    private const int DefaultRangeMetres = 100;
    private const int MaximumRangeMetres = 50_000;
    private static int _rangeMetres = DefaultRangeMetres;
    private const int LongPathIntervalMs = 100;
    private PathCheck? _pathCheck;
    private SweepQueryHit? _loggedObstruction;

    internal static void Declare(Feature feature)
    {
        var path = Path.Combine(Path.GetDirectoryName(typeof(WirelessLink).Assembly.Location)!, "wireless.json");
        if (File.Exists(path))
        {
            using var config = JsonDocument.Parse(File.ReadAllText(path));
            _rangeMetres = config.RootElement.GetProperty("maxRangeMetres").GetInt32();
            if (_rangeMetres is < 3 or > MaximumRangeMetres)
                throw new InvalidOperationException("wireless.json maxRangeMetres must be between 3 and 50000.");
        }
        WirelessPairing.Declare(feature);
        Log.Write($"Wireless maximum range: {_rangeMetres} m.");
        feature.Prefix(typeof(CubeBlockDefinition), "ComputeRecipeAmounts", typeof(WirelessLink),
            nameof(BeforeRecipeAmounts), args: [typeof(float)]);
#if DIRECTIONAL_POWER
        // No conveyor link exists, so TX attachment, construction and stock-link restrictions are not applied.
        // Separation is checked every settlement by the funded link's same-network and cycle guard.
        FundedLink.Declare(feature);
        _rangeMetres = (int)FundedLink.Balance.MaxDistanceM;
        Log.Write($"Funded link maximum range (balance): {_rangeMetres} m.");
#else
        feature.Prefix(typeof(CubeGridComponent), "GridsConnectionChanged", typeof(WirelessLink), nameof(BeforeGridConnection));
        feature.Prefix(typeof(ConveyorSystemComponent), "OnBlocksChanged", typeof(WirelessLink), nameof(BeforeBlocksChanged));
        feature.Prefix(typeof(ConveyorSystemComponent), "LinkConveyors", typeof(WirelessLink), nameof(BeforeStockLink),
            args: [typeof(ConveyorSystemComponent), typeof(int), typeof(ConveyorSystemComponent), typeof(int)]);
#endif
    }

    // The game multiplies a recipe by block mass / recipe mass. The mass of one item keeps the amounts of both recipes as written.
    private static readonly Guid RxRecipe = new("cc05e15b-91a9-4ad0-801d-affb89d46937"), TxRecipe = new("e1fb6d9d-231a-5315-8881-864dc5b631d1");

    private static void BeforeRecipeAmounts(CubeBlockDefinition __instance, ref float mass)
    {
        if (__instance.Recipe.Guid == RxRecipe || __instance.Recipe.Guid == TxRecipe)
            mass = (float)__instance.Recipe.CriticalItems.AsReadOnlySpan()[0].Item.MassPerUnit;
    }

    /// <summary>
    /// Link feature switched off (errors): Tick no longer runs, so nothing else would stop the beam, the audio loops or the
    /// status lights. Disconnect every link once and switch the lights off; the endpoints stay inert until the next session.
    /// </summary>
    internal static void AbortAll(string reason)
    {
        foreach (var (_, link) in Links.ToArray())
            link.Disconnect(reason);
        Links.Clear();
        Statuses.Clear();
        foreach (var endpoint in Endpoints.Values)
            StatusIndicators.Set(WirelessPairing.Id(endpoint), endpoint.Data.GetWorldTransform().Position, LightState.Off, reason);
    }

    internal static void Tick(Session server, bool paused)
    {
        if (!ReferenceEquals(_session, server))
        {
            Links.Clear();
            Statuses.Clear();
#if DIRECTIONAL_POWER
            WirelessPairing.PairedNow.Clear();
#endif
            _session = server;
        }

        if (!paused)
            LaserBeam.NoteTick();   // only the first seconds of play count as 'loaded'
        Endpoints.Clear();
        Duplicates.Clear();
        foreach (var entity in server.GetEntitiesOfType<ConveyorComponent>())
        {
            if (entity.TryGet<FunctionalBlockComponent>() is not PowerableBlockComponent block ||
                block.Grid is not { GridClosing: false } ||
                !WirelessPairing.IsTx(block) && !WirelessPairing.IsRx(block))
                continue;
            var key = WirelessPairing.Id(block);
            if (!Endpoints.TryAdd(key, block))
                Duplicates.Add(key);
        }
        foreach (var duplicate in Duplicates)
            Endpoints.Remove(duplicate);

        WirelessPairing.ClearReleasedReservations(server, Endpoints.Values);
        WirelessPairing.ReadRequests(server, Endpoints, Statuses, paused);

        foreach (var (key, link) in Links)
        {
            if (!TryPair(key, out _, out _))
            {
                link.Disconnect("paired endpoint unavailable");
                Links.Remove(key);
                Statuses.Remove(key);
            }
        }

        foreach (var key in Endpoints.Keys)
        {
            if (!TryPair(key, out var tx, out var rx))
                continue;
            if (!Links.TryGetValue(key, out var link))
                Links.Add(key, link = new WirelessLink(key));
            link.Update(server, tx, rx, paused);
            Statuses[key] = new WirelessPairing.Status(link._status, link._distance, link._alignment, link._obstruction);
        }
        StatusIndicators.Retain(Endpoints.Keys);
        foreach (var endpoint in Endpoints.Values)
            StatusIndicators.Set(WirelessPairing.Id(endpoint), endpoint.Data.GetWorldTransform().Position, IndicatorState(endpoint),
                $"functional {endpoint.Functional}, enabled {endpoint.Enabled}, supplied {endpoint.Supplied}");
        OpticalTracking.Publish(server.Scene, Endpoints.Values, paused);
#if DIRECTIONAL_POWER
        // Last: an injected settlement throw must not skip status lights or optics.
        FundedLink.Tick(server, paused, Endpoints.Values);
#endif
    }

    // No glow unless built. Blinking red: switched off or no power. Cyan: powered, not paired (ready to pair), aligning or starting.
    // Amber: paired but cannot connect (path blocked, out of range, ineligible). Green: connected.
    private static LightState IndicatorState(PowerableBlockComponent block)
    {
        if (!block.Functional) return LightState.Off;
        if (!block.Enabled || !block.Supplied) return LightState.RedBlink;
        var tx = WirelessPairing.IsTx(block) ? WirelessPairing.Id(block) : WirelessPairing.Peer(block);
        if (!Links.TryGetValue(tx, out var link)) return LightState.Cyan;
        if (link._status == "Connected") return LightState.Green;
        if (link._obstruction is "Blocked" or "Query unavailable") return LightState.Amber;
        return link._status == "Starting" || link._alignment is not ("Aligned" or "Unavailable") ? LightState.Cyan : LightState.Amber;
    }

    private static bool TryPair(Guid key, out PowerableBlockComponent tx, out PowerableBlockComponent rx)
    {
        tx = rx = null!;
        if (!Endpoints.TryGetValue(key, out var transmitter) || !WirelessPairing.IsTx(transmitter) ||
            !Endpoints.TryGetValue(WirelessPairing.Peer(transmitter), out var receiver) ||
            !WirelessPairing.IsRx(receiver) || WirelessPairing.Peer(receiver) != key)
            return false;
        tx = transmitter;
        rx = receiver;
        return true;
    }

    private void Update(Session server, PowerableBlockComponent tx, PowerableBlockComponent rx, bool paused)
    {
        if (_active is { } previous &&
            (!ReferenceEquals(previous.TxBlock, tx.Entity) || !ReferenceEquals(previous.RxBlock, rx.Entity)))
            Disconnect("pair changed");
        _distance = Distance(tx, rx);
        _alignment = "Unavailable";
        _obstruction = "Not checked";
        if (paused) { _resume |= _active is not null; LaserBeam.Suspend(id); Wait("simulation paused"); return; }
        LaserBeam.NoteRunning(id);
#if DIRECTIONAL_POWER
        if (!tx.Enabled) { FundedLink.Rearm(id); Wait("LPT TX switched off"); return; }
#else
        if (!tx.Enabled) { Wait("LPT TX switched off"); return; }
#endif
        if (!rx.Enabled) { Wait("LPT RX switched off"); return; }
        if (!tx.Functional || !rx.Functional) { Wait("an endpoint is incomplete or damaged"); return; }
        if (tx.Grid is not { GridClosing: false } txGrid || rx.Grid is not { GridClosing: false } rxGrid ||
            ReferenceEquals(txGrid, rxGrid) ||
            txGrid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static ||
            rxGrid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
        { Wait("endpoints must be on two separate native static grids"); return; }
        if (server.TryGet<IGameMode>() is not { } mode || !mode.IsSurvival(tx.Entity) || !mode.IsSurvival(rx.Entity))
        { Wait("endpoints require Survival"); return; }
        var owner = WirelessPairing.Owner(tx);
        if (!owner.IsValid() || !owner.Equals(WirelessPairing.Owner(rx)))
        { Wait("endpoint grids need the same valid owner and no conflicting block owner"); return; }
#if DIRECTIONAL_POWER
        if (txGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } txSystem ||
            rxGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } rxSystem)
        { Wait("an endpoint grid has no conveyor system"); return; }
        int a = -1, b = -1;
#else
        foreach (var grid in txGrid.GetAllGridsInShip())
        {
            if (!ReferenceEquals(grid, txGrid.Entity))
            { Wait($"transmitter grid {txGrid.DEntity} is attached to grid {grid.DEntity}"); return; }
        }
        if (rx.Entity.TryGet<MechanicalConveyorComponent>() is not null)
        { Wait("LPT RX has a mechanical conveyor component"); return; }
        if (TransmitterRejection(tx, owner) is { } rejection)
        { Wait(rejection); return; }
        if (txGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } txSystem ||
            rxGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } rxSystem ||
            !TryNode(tx, txSystem, out int a) || !TryNode(rx, rxSystem, out int b))
        { Wait("an endpoint has no registered conveyor node"); return; }
#endif

        var start = EndpointPosition(tx, TransmitterDefinition);
        var end = EndpointPosition(rx, ReceiverDefinition);
        if (!double.IsFinite(_distance) || _distance < 3)
        { Wait("endpoint blocks must be at least 3 m apart"); return; }
        var trackingWait = OpticalTracking.Advance(tx, rx, ref start, ref end);
        _alignment = trackingWait ?? "Aligned";
        var distance = _distance = (end - start).Length();
        if (!double.IsFinite(distance) || distance <= .001 || distance > _rangeMetres)
        { Wait($"optical path must be positive and within {_rangeMetres} m"); return; }
        if (!CheckPath(server, tx, rx, txGrid, rxGrid, start, end, distance, out var obstruction))
        {
            _obstruction = obstruction.HasValue ? "Blocked" : "Query unavailable";
            Wait(trackingWait ?? (obstruction.HasValue ? "line of sight obstructed" : "line-of-sight query unavailable"),
                retainPathCheck: true);
            if (trackingWait is not null)
            {
                LaserBeam.Hide(id);
                return;
            }
            if (obstruction is { } hit)
            {
                LogObstruction(server, txGrid, rxGrid, start, end, hit);
                if (hit.Position != start)
                    LaserBeam.Publish(id, server.Scene, start, hit.Position, 0m, 0m, isObstruction: true, hit.Normal);
                else
                    LaserBeam.Hide(id);
            }
            else
            {
                _loggedObstruction = null;
                LaserBeam.Hide(id);
            }
            return;
        }

        _loggedObstruction = null;
        _obstruction = "Clear";
        LaserBeam.ClearObstruction(id);   // the amber guide ends the moment LOS is restored
        if (trackingWait is not null) { Wait(trackingWait); return; }
#if DIRECTIONAL_POWER
        // Both endpoints need their local operating power before the link starts, and again after a shutdown.
        FundedLink.RequestActive(tx, rx, distance, _restored);
        if (FundedLink.OperatingWait(tx, rx) is { } power)
        { Wait(power); return; }
#endif
        var wanted = new Edge(server, txSystem, a, rxSystem, b, tx.Entity, rx.Entity);
        if (_active is not null && _active != wanted)
            Disconnect("selected endpoint or conveyor node changed");
#if DIRECTIONAL_POWER
        if (_active is not null && FundedLink.Blocked(id) is { } blocked)
        { Wait(blocked); return; }
#else
        foreach (var link in txSystem.ConveyorGraph.Links)
        {
            if (_active != wanted || link.localNode != a || link.foreignNode != b ||
                !ReferenceEquals(link.foreignSystem, rxSystem))
            {
                Wait("unexpected transmitter-side conveyor edge");
                return;
            }
        }
        if (_active == wanted && (!ReferenceEquals(txSystem.ConveyorGraph.TryGetLinkedConveyorSystem(a), rxSystem) ||
            !ReferenceEquals(rxSystem.ConveyorGraph.TryGetLinkedConveyorSystem(b), txSystem)))
        {
            Wait("owned conveyor edge no longer points to both expected endpoints");
            return;
        }
        if (txSystem.ConveyorGraph.GetNode(a).InventoryDecoration.HasValue)
        {
            Wait("transmitter node exposes inventory");
            return;
        }
#endif
        if (_active != wanted)
        {
#if DIRECTIONAL_POWER
            if (FundedLink.Precheck(id, txSystem, rxSystem) is { } rejection)
            { Wait(rejection); return; }
#else
            var txNetwork = txSystem.GetConnectedSystems();
            var rxNetwork = rxSystem.GetConnectedSystems();
            if (txNetwork.Count != 1 || rxNetwork.Contains(txSystem) ||
                txSystem.ConveyorGraph.GetNode(a).LinkDecoration.HasValue ||
                rxSystem.ConveyorGraph.GetNode(b).LinkDecoration.HasValue)
            { Wait("endpoint node already linked or grids already share stock conveyor connectivity"); return; }
            if (Links.Values.Any(other => other._active is { } edge &&
                (txNetwork.Contains(edge.Tx) || rxNetwork.Contains(edge.Tx))))
            { Wait("resource network already has a wireless link"); return; }
#endif
            // Resume after pause and world load reconnect silently; every other connection runs the startup sequence.
            if (!_resume && !_restored && !LaserBeam.InLoadGrace)
            {
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                if (_startingAt == 0)
                    _startingAt = now;
                LaserBeam.BeginStartup(id, server.Scene, start, end);
                if (System.Diagnostics.Stopwatch.GetElapsedTime(_startingAt, now).TotalSeconds < StartupSeconds)
                {
                    _status = "Starting";
                    return;
                }
            }
            _startingAt = 0;
            _resume = false;
            if (_restored)
            {
                LaserBeam.MarkRestored(id);
                _confirm = ConfirmTicks;
            }
            _restored = false;
#if DIRECTIONAL_POWER
            if (FundedLink.Activate(server, id, tx, rx, txSystem, rxSystem) is { } failure)
            { Wait(failure); return; }
            _active = wanted;
            Log.Write(_lastDisconnect is null ? "Funded wireless link connected: eligible endpoints and clear path."
                : $"Funded wireless link reconnected: eligibility restored after {_lastDisconnect}.");
            _lastDisconnect = null;
#else
            _connecting = true;
            try
            {
                ConveyorSystemComponent.LinkConveyors(txSystem, a, rxSystem, b);
                _active = wanted;
                Log.Write(_lastDisconnect is null ? "Wireless graph link connected: eligible endpoints and clear path."
                    : $"Wireless graph link reconnected: eligibility restored after {_lastDisconnect}.");
                _lastDisconnect = null;
            }
            finally { _connecting = false; }
#endif
        }
        // These effects indicate connectivity. The shared distributor does not expose per-edge watts.
        _status = "Connected";
        if (_confirm > 0)
        {
            // Resumed from a save: running again as soon as both endpoints get their active power (no blip of loop sound without it).
            bool supplied = false;
#if DIRECTIONAL_POWER
            supplied = _confirm < ConfirmTicks - Electrical.OperatingPower.SettleTicks && FundedLink.OperatingSupplied(tx, rx);
#endif
            if (--_confirm > 0 && !supplied)
                return;
            _confirm = 0;
        }
        LaserBeam.Publish(id, server.Scene, start, end, 1m, 1m);
    }

    private static Vector3D EndpointPosition(FunctionalBlockComponent block, Guid dedicatedDefinition) =>
        block.Definition.Guid == dedicatedDefinition ? block.Data.GetWorldTransform().Position
            : block.Grid.GetWorldTransform(block.GetFirstOccupiedCell()).Position;

    internal static double Distance(FunctionalBlockComponent a, FunctionalBlockComponent b) =>
        (EndpointPosition(a, a.Definition.Guid == TransmitterDefinition ? TransmitterDefinition : ReceiverDefinition) -
         EndpointPosition(b, b.Definition.Guid == TransmitterDefinition ? TransmitterDefinition : ReceiverDefinition)).Length();

    private bool CheckPath(Session server, FunctionalBlockComponent tx, FunctionalBlockComponent rx,
        CubeGridComponent txGrid, CubeGridComponent rxGrid, Vector3D start, Vector3D end, double distance,
        out SweepQueryHit? obstruction)
    {
        if (distance <= DefaultRangeMetres)
        {
            _pathCheck = null;
            return BatteryTransfer.IsClear(server, tx, rx, txGrid, rxGrid, start, end, out obstruction);
        }

        long now = Environment.TickCount64;
        if (_pathCheck is { } sample && ReferenceEquals(sample.Session, server) &&
            ReferenceEquals(sample.Tx, tx.Entity) && ReferenceEquals(sample.Rx, rx.Entity) &&
            sample.Start == start && sample.End == end && now < sample.NextSample)
        {
            obstruction = sample.Obstruction;
            return sample.Clear;
        }

        bool clear = BatteryTransfer.IsClear(server, tx, rx, txGrid, rxGrid, start, end, out obstruction);
        _pathCheck = new PathCheck(server, tx.Entity, rx.Entity, start, end, now + LongPathIntervalMs, clear, obstruction);
        return clear;
    }

    private readonly record struct PathCheck(Session Session, Entity Tx, Entity Rx, Vector3D Start, Vector3D End,
        long NextSample, bool Clear, SweepQueryHit? Obstruction);

    private void LogObstruction(Session server, CubeGridComponent txGrid, CubeGridComponent rxGrid,
        Vector3D start, Vector3D end, SweepQueryHit hit)
    {
        if (_loggedObstruction is { } previous && previous.Body == hit.Body &&
            previous.SubCollider.Equals(hit.SubCollider) && (hit.Position - previous.Position).LengthSquared() < 0.0625)
            return;

        _loggedObstruction = hit;
        var body = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, hit.Body));
        var txPhysics = txGrid.Entity.TryGet<GridPhysicsComponent>();
        var rxPhysics = rxGrid.Entity.TryGet<GridPhysicsComponent>();
        var grid = hit.Body == txPhysics?.DEntity ? txPhysics : hit.Body == rxPhysics?.DEntity ? rxPhysics
            : body?.TryGet<GridPhysicsComponent>();
        var block = grid?.TryGetEntityFromSubCollider(hit.SubCollider);
        var entity = block ?? body;
        var blockDefinition = block?.FirstOrDefault<CubeBlockComponent>()?.Definition;
        string type = blockDefinition is not null ? $"block {blockDefinition.UIData.Name} ({blockDefinition.Guid})"
            : grid is not null ? "grid collider (block unresolved)"
            : entity?.FirstOrDefault<VoxelStorageComponentBase>() is { } voxel ? voxel.GetType().Name
            : entity is not null ? $"composition {entity.GetComposition().Guid}" : "unresolved physics body";
        string position = FormattableString.Invariant($"({hit.Position.X:F3}, {hit.Position.Y:F3}, {hit.Position.Z:F3})");
        Log.Write(FormattableString.Invariant(
            $"Wireless obstruction: entity={entity?.DEntity}, type={type}, body={hit.Body}, subCollider={hit.SubCollider}, position={position}, from TX={(hit.Position - start).Length():F3} m, from RX={(hit.Position - end).Length():F3} m, ray length={(end - start).Length():F3} m, fraction={hit.Fraction:G9}, inside={hit.IsInsideHit()}."));
    }

    private static string? TransmitterRejection(FunctionalBlockComponent tx, IdentityId owner)
    {
        var blocks = tx.Grid.CubeBlockStorage;
        int seen = 0;
        foreach (var block in blocks.GetAllCubeBlocks())
        {
            if (block is null)
                continue;
            seen++;
            if (!ReferenceEquals(block, tx))
            {
                if (TransmitterBlockRejection(block, owner) is { } rejection)
                    return rejection;
                continue;
            }
            var entity = block.Entity;
            if (entity.TryGet<OwnershipComponent>() is { } blockOwner && !owner.Equals(blockOwner.Owner))
                return "LPT TX block owner differs from the transmitter grid owner";
            if (entity.TryGet<MechanicalBlockComponent>() is not null ||
                entity.TryGet<MechanicalConveyorComponent>() is not null)
                return "LPT TX has a mechanical component";
            if (entity.FirstOrDefault<InventoryComponent>() is not null)
                return "LPT TX exposes inventory";
            var graph = entity.TryGet<ConveyorComponent>()?.ConveyorSubgraph;
            if (graph is null)
                return "LPT TX has no conveyor subgraph";
            if (graph.Nodes.Count != 1)
                return $"LPT TX has {graph.Nodes.Count} conveyor nodes; expected one";
            if (graph.Nodes[0].InventoryTags.Count != 0)
                return "LPT TX conveyor node has inventory tags";
        }
        return seen == blocks.CubeBlockCount ? null
            : $"transmitter grid block count mismatch: read {seen}, expected {blocks.CubeBlockCount}";
    }

    private static string? TransmitterBlockRejection(CubeBlockComponent block, IdentityId owner)
    {
        var entity = block.Entity;
        if (entity.TryGet<OwnershipComponent>() is { } blockOwner && !owner.Equals(blockOwner.Owner))
            return Describe("block owner differs from the grid owner");
        if (entity.TryGet<ConveyorComponent>() is not null)
            return Describe("has a conveyor component");
        if (entity.TryGet<MechanicalBlockComponent>() is not null ||
            entity.TryGet<MechanicalConveyorComponent>() is not null)
            return Describe("has a mechanical component");
        if (entity.TryGet<ResourceContainerInventoryComponent>() is { } battery &&
            battery.ResourceType.Guid == new Guid("bcded093-f5c0-4997-af3a-a6fbd853ad66"))
            return null;
        if (entity.FirstOrDefault<InventoryComponent>() is not null)
            return Describe("exposes inventory outside an electricity battery");
        if (entity.TryGet<ArmorBlockComponent>() is not null || entity.TryGet<SolarGeneratorComponent>() is not null ||
            entity.TryGet<LightComponent>() is not null)
            return null;
        return Describe("block type is outside the transmitter construction rules");

        string Describe(string reason)
        {
            var name = (block as FunctionalBlockComponent)?.DisplayName.RawText ?? block.GetType().Name;
            return $"transmitter block '{name}' at {block.GetFirstOccupiedCell()}: {reason}";
        }
    }

    private static bool TryNode(FunctionalBlockComponent block, ConveyorSystemComponent system, out int node)
    {
        node = -1;
        return block.Entity.TryGet<ConveyorComponent>() is { IsRegistered: true } conveyor &&
            system.ConveyorGraph.TryGetNodeIndex(conveyor.DEntity, 0, out node);
    }

    internal static void EndpointClosing(Session server, Entity block)
    {
        if (!server.Scene.IsCurrentThreadDCS() || !ReferenceEquals(_session, server))
            return;
        foreach (var link in Links.Values)
        {
            if (link._active is { } edge &&
                (ReferenceEquals(edge.TxBlock, block) || ReferenceEquals(edge.RxBlock, block)))
                link.Disconnect("endpoint permanently removed");
        }
    }

    private static void BeforeBlocksChanged(ConveyorSystemComponent __instance, CubeGridComponent.BlocksChangedArgs blocks)
    {
        foreach (var link in Links.Values)
            link.BlocksChanged(__instance, blocks);
    }

    private void BlocksChanged(ConveyorSystemComponent system, CubeGridComponent.BlocksChangedArgs blocks)
    {
        if (_active is not { } edge)
            return;
        bool transmitter = ReferenceEquals(edge.Tx, system);
        if (!transmitter && !ReferenceEquals(edge.Rx, system))
            return;

        foreach (var block in blocks.RemovedBlocks)
        {
            if (ReferenceEquals(block.Entity, transmitter ? edge.TxBlock : edge.RxBlock))
            { Disconnect(transmitter ? "transmitter endpoint removed" : "receiver endpoint removed"); return; }
        }
        if (!transmitter)
            return;
        foreach (var block in blocks.AddedBlocks)
        {
            var owner = edge.Tx.Entity.TryGet<OwnershipComponent>();
            if (owner is null)
            { Disconnect("transmitter grid ownership unavailable during construction"); return; }
            if (TransmitterBlockRejection(block, owner.Owner) is { } rejection)
            { Disconnect(rejection); return; }
        }
    }

    private static void BeforeGridConnection(CubeGridComponent gridThis, CubeGridComponent gridOther, bool connected)
    {
        if (!connected || ReferenceEquals(gridThis, gridOther))
            return;
        foreach (var link in Links.Values)
        {
            if (link._active is { } edge &&
                (ReferenceEquals(edge.Tx.Entity, gridThis.Entity) || ReferenceEquals(edge.Tx.Entity, gridOther.Entity)))
                link.Disconnect("stock grid attachment involves the transmitter");
        }
    }

    private static void BeforeStockLink(ConveyorSystemComponent systemFirst, int nodeIdxFirst,
        ConveyorSystemComponent systemSecond, int nodeIdxSecond)
    {
        if (_connecting || Links.Count == 0)
            return;
        var firstNetwork = systemFirst.GetConnectedSystems();
        var secondNetwork = systemSecond.GetConnectedSystems();
        bool merge = !firstNetwork.Contains(systemSecond);
        bool hasFirst = merge && Links.Values.Any(link => link._active is { } edge && firstNetwork.Contains(edge.Tx));
        bool hasSecond = merge && Links.Values.Any(link => link._active is { } edge && secondNetwork.Contains(edge.Tx));
        foreach (var link in Links.Values)
        {
            if (link._active is not { } edge)
                continue;
            if (ReferenceEquals(edge.Tx, systemFirst) || ReferenceEquals(edge.Tx, systemSecond) ||
                ReferenceEquals(edge.Rx, systemFirst) && edge.B == nodeIdxFirst ||
                ReferenceEquals(edge.Rx, systemSecond) && edge.B == nodeIdxSecond)
                link.Disconnect("stock conveyor link involves the transmitter or the wireless receiver node");
            else if (hasFirst && hasSecond && secondNetwork.Contains(edge.Tx))
                link.Disconnect("stock connection would join two wireless links");
        }
    }

    private void Wait(string reason, bool retainPathCheck = false)
    {
        Disconnect(reason, retainPathCheck);
        if (_status == reason)
            return;
        _status = reason;
        Log.Write($"Wireless link waiting: {reason}.");
    }

    private void Disconnect(string reason, bool retainPathCheck = false)
    {
        if (reason != "simulation paused")
            _resume = false;
        _confirm = 0;
        if (_startingAt != 0)
        {
            _startingAt = 0;
            LaserBeam.CancelStartup(id);
        }
        if (!retainPathCheck)
        {
            _pathCheck = null;
            _loggedObstruction = null;
            LaserBeam.Hide(id);
        }
        if (_active is not { } edge)
            return;
#if DIRECTIONAL_POWER
        // Paused jobs move no energy; keeping the funded link wanted preserves the silent resume.
        if (reason != "simulation paused")
            FundedLink.Release(id, reason);
        _lastDisconnect = reason;
        _active = null;
        Log.Write($"Funded wireless link disconnected: {reason}.");
#else
        bool removed = ConveyorSystemComponent.TryUnlinkConveyors(edge.Tx, edge.A, edge.Rx, edge.B);
        _lastDisconnect = reason;
        _active = null;
        Log.Write($"Wireless graph link disconnected: {reason}; native edge removed={removed}.");
#endif
    }

    private sealed record Edge(Session Session, ConveyorSystemComponent Tx, int A, ConveyorSystemComponent Rx, int B, Entity TxBlock, Entity RxBlock);
}
#endif
