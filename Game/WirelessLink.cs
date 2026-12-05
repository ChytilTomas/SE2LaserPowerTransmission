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
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal static class WirelessLink
{
    private static Edge? _active;
    private static bool _connecting;
    private static string? _status;
    private static string? _lastDisconnect;
    private const int DefaultRangeMetres = 100;
    private const int MaximumRangeMetres = 50_000;
    private static int _rangeMetres = DefaultRangeMetres;
    private const int LongPathIntervalMs = 100;
    private static PathCheck? _pathCheck;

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
        feature.Prefix(typeof(CubeGridComponent), "GridsConnectionChanged", typeof(WirelessLink), nameof(BeforeGridConnection));
        feature.Prefix(typeof(ConveyorSystemComponent), "OnBlocksChanged", typeof(WirelessLink), nameof(BeforeBlocksChanged));
        feature.Prefix(typeof(ConveyorSystemComponent), "LinkConveyors", typeof(WirelessLink), nameof(BeforeStockLink),
            args: [typeof(ConveyorSystemComponent), typeof(int), typeof(ConveyorSystemComponent), typeof(int)]);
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
        if (!TryFind(server, out var tx, out var rx)) { Wait("need exactly one LPT TX and LPT RX"); return; }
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
        if (txGrid.GetAllGridsInShip().Any(entity => !ReferenceEquals(entity, txGrid.Entity)) ||
            rx.Entity.TryGet<MechanicalConveyorComponent>() is not null || !ValidTransmitter(tx, owner.Owner))
        { Wait("transmitter construction or mechanical endpoint rejected; use inventory-free sorters"); return; }
        if (txGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } txSystem ||
            rxGrid.Entity.TryGet<ConveyorSystemComponent>() is not { } rxSystem ||
            !TryNode(tx, txSystem, out int a) || !TryNode(rx, rxSystem, out int b))
        { Wait("an endpoint has no registered conveyor node"); return; }

        var start = txGrid.GetWorldTransform(tx.GetFirstOccupiedCell()).Position;
        var end = rxGrid.GetWorldTransform(rx.GetFirstOccupiedCell()).Position;
        var distance = (end - start).Length();
        if (!double.IsFinite(distance) || distance < 3 || distance > _rangeMetres)
        { Wait($"endpoint distance is outside 3–{_rangeMetres} m"); return; }
        if (!CheckPath(server, tx, rx, txGrid, rxGrid, start, end, distance))
        { Wait("line of sight obstructed or unavailable", retainPathCheck: true); return; }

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

    private static bool TryFind(Session server, out PowerableBlockComponent tx, out PowerableBlockComponent rx)
    {
        tx = rx = null!;
        foreach (var entity in server.GetEntitiesOfType<ConveyorComponent>())
        {
            if (entity.TryGet<FunctionalBlockComponent>() is not PowerableBlockComponent block)
                continue;
            switch (block.DisplayName.RawText)
            {
                case "LPT TX" when tx is null: tx = block; break;
                case "LPT RX" when rx is null: rx = block; break;
                case "LPT TX" or "LPT RX": return false;
            }
        }
        return tx is not null && rx is not null;
    }

    private static bool CheckPath(Session server, FunctionalBlockComponent tx, FunctionalBlockComponent rx,
        CubeGridComponent txGrid, CubeGridComponent rxGrid, Vector3D start, Vector3D end, double distance)
    {
        if (distance <= DefaultRangeMetres)
        {
            _pathCheck = null;
            return BatteryTransfer.IsClear(server, tx, rx, txGrid, rxGrid, start, end);
        }

        long now = Environment.TickCount64;
        if (_pathCheck is { } sample && ReferenceEquals(sample.Session, server) &&
            ReferenceEquals(sample.Tx, tx.Entity) && ReferenceEquals(sample.Rx, rx.Entity) &&
            sample.Start == start && sample.End == end && now < sample.NextSample)
            return sample.Clear;

        bool clear = BatteryTransfer.IsClear(server, tx, rx, txGrid, rxGrid, start, end);
        _pathCheck = new PathCheck(server, tx.Entity, rx.Entity, start, end, now + LongPathIntervalMs, clear);
        return clear;
    }

    private readonly record struct PathCheck(Session Session, Entity Tx, Entity Rx, Vector3D Start, Vector3D End,
        long NextSample, bool Clear);

    private static bool HasConflictingOwner(FunctionalBlockComponent block, IdentityId owner) =>
        block.Entity.TryGet<OwnershipComponent>() is { } explicitOwner && !owner.Equals(explicitOwner.Owner);

    private static bool ValidTransmitter(FunctionalBlockComponent tx, IdentityId owner)
    {
        var blocks = tx.Grid.CubeBlockStorage;
        int seen = 0;
        foreach (var block in blocks.GetAllCubeBlocks())
        {
            if (block is null)
                continue;
            seen++;
            var entity = block.Entity;
            if (entity.TryGet<OwnershipComponent>() is { } blockOwner && !owner.Equals(blockOwner.Owner))
                return false;
            if (entity.TryGet<MechanicalBlockComponent>() is not null ||
                entity.TryGet<MechanicalConveyorComponent>() is not null)
                return false;
            var conveyor = entity.TryGet<ConveyorComponent>();
            if (ReferenceEquals(block, tx))
            {
                if (entity.TryGet<InventoryComponent>() is not null || conveyor?.ConveyorSubgraph is not { } graph ||
                    graph.Nodes.Count != 1 || graph.Nodes[0].InventoryTags.Count != 0)
                    return false;
                continue;
            }
            if (!AllowedTransmitterBlock(entity, owner))
                return false;
        }
        return seen == blocks.CubeBlockCount;
    }

    private static bool AllowedTransmitterBlock(Entity entity, IdentityId owner)
    {
        if (entity.TryGet<OwnershipComponent>() is { } blockOwner && !owner.Equals(blockOwner.Owner) ||
            entity.TryGet<ConveyorComponent>() is not null ||
            entity.TryGet<MechanicalBlockComponent>() is not null ||
            entity.TryGet<MechanicalConveyorComponent>() is not null)
            return false;
        if (entity.TryGet<ResourceContainerInventoryComponent>() is { } battery &&
            battery.ResourceType.Guid == new Guid("bcded093-f5c0-4997-af3a-a6fbd853ad66"))
            return true;
        return entity.TryGet<InventoryComponent>() is null &&
            (entity.TryGet<ArmorBlockComponent>() is not null || entity.TryGet<SolarGeneratorComponent>() is not null ||
             entity.TryGet<LightComponent>() is not null);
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
            var entity = block.Entity;
            var owner = edge.Tx.Entity.TryGet<OwnershipComponent>();
            if (owner is null || !AllowedTransmitterBlock(entity, owner.Owner))
            { Disconnect($"transmitter construction introduced disallowed block {block.GetType().Name}"); return; }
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
            _pathCheck = null;
        LaserBeam.Hide();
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
