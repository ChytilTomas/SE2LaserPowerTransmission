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

    internal static void Declare(Feature feature)
    {
        feature.Prefix(typeof(CubeGridComponent), "GridsConnectionChanged", typeof(WirelessLink), nameof(BeforeGridConnection));
        feature.Prefix(typeof(ConveyorSystemComponent), "OnBlocksChanged", typeof(WirelessLink), nameof(BeforeBlocksChanged));
        feature.Prefix(typeof(ConveyorSystemComponent), "LinkConveyors", typeof(WirelessLink), nameof(BeforeStockLink),
            args: [typeof(ConveyorSystemComponent), typeof(int), typeof(ConveyorSystemComponent), typeof(int)]);
    }

    internal static void Tick(Session server, bool paused)
    {
        if (_active is { } previous && !ReferenceEquals(previous.Session, server))
            _active = null;
        if (paused) { Wait("simulation paused"); return; }
        if (!TryFind(server, out var tx, out var rx)) { Wait("need exactly one enabled functional LPT TX and LPT RX"); return; }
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
        if (!double.IsFinite(distance) || distance is < 3 or > 100 ||
            !BatteryTransfer.IsClear(server, tx, rx, txGrid, rxGrid, start, end))
        {
            Wait("path obstructed or outside 3–100 m");
            return;
        }

        var wanted = new Edge(server, txSystem, a, rxSystem, b);
        foreach (var link in txSystem.ConveyorGraph.Links)
        {
            if (_active != wanted || link.localNode != a || link.foreignNode != b ||
                !ReferenceEquals(link.foreignSystem, rxSystem))
            {
                Disconnect();
                return;
            }
        }
        if (_active == wanted && (!ReferenceEquals(txSystem.ConveyorGraph.TryGetLinkedConveyorSystem(a), rxSystem) ||
            !ReferenceEquals(rxSystem.ConveyorGraph.TryGetLinkedConveyorSystem(b), txSystem)))
        {
            Disconnect();
            return;
        }
        if (txSystem.ConveyorGraph.GetNode(a).InventoryDecoration.HasValue)
        {
            Disconnect();
            return;
        }
        if (_active != wanted)
        {
            Disconnect();
            if (txSystem.GetConnectedSystems().Count != 1 || rxSystem.GetConnectedSystems().Contains(txSystem) ||
                txSystem.ConveyorGraph.GetNode(a).LinkDecoration.HasValue ||
                rxSystem.ConveyorGraph.GetNode(b).LinkDecoration.HasValue)
                return;
            _connecting = true;
            try
            {
                ConveyorSystemComponent.LinkConveyors(txSystem, a, rxSystem, b);
                _active = wanted;
                Log.Write("Wireless graph link connected.");
            }
            finally { _connecting = false; }
        }
        // These effects indicate connectivity. The shared distributor does not expose per-edge watts.
        _status = null;
        LaserBeam.Publish(server.Scene, start, end, 1m, 1m);
    }

    private static bool TryFind(Session server, out FunctionalBlockComponent tx, out FunctionalBlockComponent rx)
    {
        tx = rx = null!;
        foreach (var entity in server.GetEntitiesOfType<ConveyorComponent>())
        {
            if (entity.TryGet<FunctionalBlockComponent>() is not PowerableBlockComponent { Functional: true, Enabled: true } block)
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
            var battery = entity.TryGet<ResourceContainerInventoryComponent>();
            var conveyor = entity.TryGet<ConveyorComponent>();
            if (ReferenceEquals(block, tx))
            {
                if (entity.TryGet<InventoryComponent>() is not null || conveyor?.ConveyorSubgraph is not { } graph ||
                    graph.Nodes.Count != 1 || graph.Nodes[0].InventoryTags.Count != 0)
                    return false;
                continue;
            }
            if (conveyor is not null)
                return false;
            if (battery is not null && battery.ResourceType.Guid == new Guid("bcded093-f5c0-4997-af3a-a6fbd853ad66"))
                continue;
            if (entity.TryGet<InventoryComponent>() is not null ||
                entity.TryGet<ArmorBlockComponent>() is null && entity.TryGet<SolarGeneratorComponent>() is null &&
                entity.TryGet<LightComponent>() is null)
                return false;
        }
        return seen == blocks.CubeBlockCount;
    }

    private static bool TryNode(FunctionalBlockComponent block, ConveyorSystemComponent system, out int node)
    {
        node = -1;
        return block.Entity.TryGet<ConveyorComponent>() is { IsRegistered: true } conveyor &&
            system.ConveyorGraph.TryGetNodeIndex(conveyor.DEntity, 0, out node);
    }

    private static void BeforeBlocksChanged(ConveyorSystemComponent __instance)
    {
        if (_active is { } edge && (ReferenceEquals(edge.Tx, __instance) || ReferenceEquals(edge.Rx, __instance)))
            Disconnect();
    }

    private static void BeforeGridConnection(CubeGridComponent gridThis, CubeGridComponent gridOther)
    {
        if (_active is { } edge && (ReferenceEquals(edge.Tx.Entity, gridThis.Entity) || ReferenceEquals(edge.Tx.Entity, gridOther.Entity)))
            Disconnect();
    }

    private static void BeforeStockLink(ConveyorSystemComponent systemFirst, ConveyorSystemComponent systemSecond)
    {
        if (!_connecting && _active is { } edge &&
            (ReferenceEquals(edge.Tx, systemFirst) || ReferenceEquals(edge.Tx, systemSecond) ||
             ReferenceEquals(edge.Rx, systemFirst) || ReferenceEquals(edge.Rx, systemSecond)))
            Disconnect();
    }

    private static void Wait(string reason)
    {
        Disconnect();
        if (_status == reason)
            return;
        _status = reason;
        Log.Write($"Wireless link waiting: {reason}.");
    }

    private static void Disconnect()
    {
        LaserBeam.Hide();
        if (_active is not { } edge)
            return;
        ConveyorSystemComponent.TryUnlinkConveyors(edge.Tx, edge.A, edge.Rx, edge.B);
        _active = null;
        LinkAudio.Stop();
        Log.Write("Wireless graph link disconnected.");
    }

    private sealed record Edge(Session Session, ConveyorSystemComponent Tx, int A, ConveyorSystemComponent Rx, int B);
}
