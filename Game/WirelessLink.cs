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

internal static class WirelessLink
{
    private static readonly Guid TransmitterDefinition = new("edf520bd-291f-536a-97f2-e3c45d32de24");
    private static readonly Guid ReceiverDefinition = new("0ddc9465-7f9d-5805-9d07-634fb630aba8");
    private static Edge? _active;
    private static bool _connecting;
    private static string? _status;
    private static string? _lastDisconnect;
    private const int DefaultRangeMetres = 100;
    private const int MaximumRangeMetres = 50_000;
    private static int _rangeMetres = DefaultRangeMetres;
    private const int LongPathIntervalMs = 100;
    private static PathCheck? _pathCheck;
    private static SweepQueryHit? _loggedObstruction;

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
        Log.Write($"Wireless maximum range: {_rangeMetres} m.");
        feature.Prefix(typeof(CubeBlockDefinition), "ComputeRecipeAmounts", typeof(WirelessLink),
            nameof(BeforeRecipeAmounts), args: [typeof(float)]);
        feature.Prefix(typeof(CubeGridComponent), "GridsConnectionChanged", typeof(WirelessLink), nameof(BeforeGridConnection));
        feature.Prefix(typeof(ConveyorSystemComponent), "OnBlocksChanged", typeof(WirelessLink), nameof(BeforeBlocksChanged));
        feature.Prefix(typeof(ConveyorSystemComponent), "LinkConveyors", typeof(WirelessLink), nameof(BeforeStockLink),
            args: [typeof(ConveyorSystemComponent), typeof(int), typeof(ConveyorSystemComponent), typeof(int)]);
    }

    private static void BeforeRecipeAmounts(CubeBlockDefinition __instance, ref float mass)
    {
        if (__instance.Recipe.Guid == new Guid("cc05e15b-91a9-4ad0-801d-affb89d46937"))
            mass = (float)__instance.Recipe.CriticalItems.AsReadOnlySpan()[0].Item.MassPerUnit;
    }

    internal static void Tick(Session server, bool paused)
    {
        if (_active is { } previous && !ReferenceEquals(previous.Session, server))
        {
            _active = null;
            _lastDisconnect = "previous server session ended";
            Log.Write($"Wireless graph link ended: {_lastDisconnect}.");
        }
        if (paused) { Wait("simulation paused"); return; }
        if (!TryFind(server, out var tx, out var rx)) { Wait("need one transmitter and one receiver (dedicated blocks or named LPT TX/LPT RX sorters)"); return; }
        if (!tx.Enabled) { Wait("LPT TX switched off"); return; }
        if (!rx.Enabled) { Wait("LPT RX switched off"); return; }
        if (!tx.Functional || !rx.Functional) { Wait("an endpoint is incomplete or damaged"); return; }
        if (tx.Grid is not { GridClosing: false } txGrid || rx.Grid is not { GridClosing: false } rxGrid ||
            ReferenceEquals(txGrid, rxGrid) ||
            txGrid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static ||
            rxGrid.Entity.TryGet<GridPhysicsComponent>()?.GridMotionType != BodyArgs.Motion.Static)
        { Wait("endpoints must be on two separate native static grids"); return; }
        if (server.TryGet<IGameMode>() is not { } mode || !mode.IsSurvival(tx.Entity) || !mode.IsSurvival(rx.Entity))
        { Wait("endpoints require Survival"); return; }
        if (txGrid.Entity.TryGet<OwnershipComponent>() is not { } owner || !owner.Owner.IsValid() ||
            rxGrid.Entity.TryGet<OwnershipComponent>() is not { } rxOwner || !owner.Owner.Equals(rxOwner.Owner) ||
            HasConflictingOwner(tx, owner.Owner) || HasConflictingOwner(rx, owner.Owner))
        { Wait("endpoint grids need the same valid owner and no conflicting block owner"); return; }
        foreach (var grid in txGrid.GetAllGridsInShip())
        {
            if (!ReferenceEquals(grid, txGrid.Entity))
            { Wait($"transmitter grid {txGrid.DEntity} is attached to grid {grid.DEntity}"); return; }
        }
        if (rx.Entity.TryGet<MechanicalConveyorComponent>() is not null)
        { Wait("LPT RX has a mechanical conveyor component"); return; }
        if (TransmitterRejection(tx, owner.Owner) is { } rejection)
        { Wait(rejection); return; }
        if (txGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } txSystem ||
            rxGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } rxSystem ||
            !TryNode(tx, txSystem, out int a) || !TryNode(rx, rxSystem, out int b))
        { Wait("an endpoint has no registered conveyor node"); return; }

        var start = EndpointPosition(tx, TransmitterDefinition);
        var end = EndpointPosition(rx, ReceiverDefinition);
        var distance = (end - start).Length();
        if (!double.IsFinite(distance) || distance < 3 || distance > _rangeMetres)
        { Wait($"endpoint distance is outside 3–{_rangeMetres} m"); return; }
        if (!CheckPath(server, tx, rx, txGrid, rxGrid, start, end, distance, out var obstruction))
        {
            Wait(obstruction.HasValue ? "line of sight obstructed" : "line-of-sight query unavailable", retainPathCheck: true);
            if (obstruction is { } hit)
            {
                LogObstruction(server, txGrid, rxGrid, start, end, hit);
                if (hit.Position != start)
                    LaserBeam.Publish(server.Scene, start, hit.Position, 0m, 0m, isObstruction: true);
                else
                    LaserBeam.Hide();
            }
            else
            {
                _loggedObstruction = null;
                LaserBeam.Hide();
            }
            return;
        }

        _loggedObstruction = null;
        var wanted = new Edge(server, txSystem, a, rxSystem, b, tx.Entity, rx.Entity);
        if (_active is not null && _active != wanted)
            Disconnect("selected endpoint or conveyor node changed");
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
        if (_active != wanted)
        {
            if (txSystem.GetConnectedSystems().Count != 1 || rxSystem.GetConnectedSystems().Contains(txSystem) ||
                txSystem.ConveyorGraph.GetNode(a).LinkDecoration.HasValue ||
                rxSystem.ConveyorGraph.GetNode(b).LinkDecoration.HasValue)
            { Wait("endpoint node already linked or grids already share stock conveyor connectivity"); return; }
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
        }
        // These effects indicate connectivity. The shared distributor does not expose per-edge watts.
        _status = null;
        LaserBeam.Publish(server.Scene, start, end, 1m, 1m);
    }

    private static Vector3D EndpointPosition(PowerableBlockComponent block, Guid dedicatedDefinition) =>
        block.Definition.Guid == dedicatedDefinition ? block.Data.GetWorldTransform().Position
            : block.Grid.GetWorldTransform(block.GetFirstOccupiedCell()).Position;

    private static bool TryFind(Session server, out PowerableBlockComponent tx, out PowerableBlockComponent rx)
    {
        tx = rx = null!;
        PowerableBlockComponent? legacyTx = null, legacyRx = null;
        int legacyTxCount = 0, legacyRxCount = 0;
        foreach (var entity in server.GetEntitiesOfType<ConveyorComponent>())
        {
            if (entity.TryGet<FunctionalBlockComponent>() is not PowerableBlockComponent block)
                continue;
            if (block.Definition.Guid == TransmitterDefinition)
            {
                if (tx is not null)
                    return false;
                tx = block;
            }
            else if (block.Definition.Guid == ReceiverDefinition)
            {
                if (rx is not null)
                    return false;
                rx = block;
            }
            else if (block.DisplayName.RawText == "LPT TX")
            {
                legacyTx = block;
                legacyTxCount++;
            }
            else if (block.DisplayName.RawText == "LPT RX")
            {
                legacyRx = block;
                legacyRxCount++;
            }
        }
        tx ??= legacyTxCount == 1 ? legacyTx! : null!;
        rx ??= legacyRxCount == 1 ? legacyRx! : null!;
        return tx is not null && rx is not null;
    }

    private static bool CheckPath(Session server, FunctionalBlockComponent tx, FunctionalBlockComponent rx,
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

    private static void LogObstruction(Session server, CubeGridComponent txGrid, CubeGridComponent rxGrid,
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

    private static bool HasConflictingOwner(FunctionalBlockComponent block, IdentityId owner) =>
        block.Entity.TryGet<OwnershipComponent>() is { } explicitOwner && !owner.Equals(explicitOwner.Owner);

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

    private static void BeforeBlocksChanged(ConveyorSystemComponent __instance, CubeGridComponent.BlocksChangedArgs blocks)
    {
        if (_active is not { } edge)
            return;
        bool transmitter = ReferenceEquals(edge.Tx, __instance);
        if (!transmitter && !ReferenceEquals(edge.Rx, __instance))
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
        if (connected && !ReferenceEquals(gridThis, gridOther) && _active is { } edge &&
            (ReferenceEquals(edge.Tx.Entity, gridThis.Entity) || ReferenceEquals(edge.Tx.Entity, gridOther.Entity)))
            Disconnect("stock grid attachment involves the transmitter");
    }

    private static void BeforeStockLink(ConveyorSystemComponent systemFirst, int nodeIdxFirst,
        ConveyorSystemComponent systemSecond, int nodeIdxSecond)
    {
        if (!_connecting && _active is { } edge &&
            (ReferenceEquals(edge.Tx, systemFirst) || ReferenceEquals(edge.Tx, systemSecond) ||
             ReferenceEquals(edge.Rx, systemFirst) && edge.B == nodeIdxFirst ||
             ReferenceEquals(edge.Rx, systemSecond) && edge.B == nodeIdxSecond))
            Disconnect("stock conveyor link involves the transmitter or the wireless receiver node");
    }

    private static void Wait(string reason, bool retainPathCheck = false)
    {
        Disconnect(reason, retainPathCheck);
        if (_status == reason)
            return;
        _status = reason;
        Log.Write($"Wireless link waiting: {reason}.");
    }

    private static void Disconnect(string reason, bool retainPathCheck = false)
    {
        if (!retainPathCheck)
        {
            _pathCheck = null;
            _loggedObstruction = null;
            LaserBeam.Hide();
        }
        if (_active is not { } edge)
            return;
        bool removed = ConveyorSystemComponent.TryUnlinkConveyors(edge.Tx, edge.A, edge.Rx, edge.B);
        _lastDisconnect = reason;
        _active = null;
        LinkAudio.Stop();
        Log.Write($"Wireless graph link disconnected: {reason}; native edge removed={removed}.");
    }

    private sealed record Edge(Session Session, ConveyorSystemComponent Tx, int A, ConveyorSystemComponent Rx, int B, Entity TxBlock, Entity RxBlock);
}
