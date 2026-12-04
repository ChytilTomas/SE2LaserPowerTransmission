using System.Reflection;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;

internal static class AllocationProvenance
{
    private const int OfferKW = 4500;
    private static DEntity _producer;
    private static DEntity _receiver;
    private static bool _paid;
    private static int _solves;
    private static int _pairedGeneration;
    private static Publication? _lastReceiverPublication;
    private delegate void Publish<T>(Span<ResourceFlowDistribution<T>.Node> nodes, EntityData<ResourceFlow> flow)
        where T : unmanaged;

    internal static void Check<T>(MethodInfo convert) where T : unmanaged
    {
        using var scene = new Scene([], [], []);
        var electricity = StringId.Get("Electricity");
        var load = ResourceNode.CreateConsumer(electricity, OfferKW, 0, ResourceFlowType.Adaptive);
        var zero = ResourceNode.CreateProducer(electricity, 0, 0);
        var stock = ResourceNode.CreateProducer(electricity, OfferKW, 0);
        var receiver = scene.AddEntity(load, new ResourceFlow());
        var producer = scene.AddEntity(zero, new ResourceFlow());
        var externalReceiver = scene.AddEntity(load, new ResourceFlow());
        var externalProducer = scene.AddEntity(stock, new ResourceFlow());
        _receiver = receiver.Entity;
        _producer = producer.Entity;
        var publicationTarget = typeof(ResourceDistributorComponent)
            .GetMethod("NotifyEntities", BindingFlags.Static | BindingFlags.NonPublic)!;
        var publish = publicationTarget.CreateDelegate<Publish<T>>();
        var flows = new EntityData<ResourceFlow>(scene);
        var target = typeof(ResourceFlowDistribution<T>).GetMethod("RedistributeResources",
            [typeof(ResourceFlowDistribution<T>.NodeSystem)])!;
        HarmonyMethod Patch(string name) => new(typeof(AllocationProvenance)
            .GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(typeof(T)));
        var harmony = new Harmony("se2lpt.offline-solver-provenance");
        harmony.Patch(target, Patch(nameof(BeforeSolve)), Patch(nameof(AfterSolve)), finalizer: Patch(nameof(AfterFailure)));
        try
        {
            harmony.Patch(publicationTarget, Patch(nameof(ObservePublication)));
            using var local = new Buffer<ResourceFlowDistribution<T>.Node>(2, 2, Allocator.Heap, "Receiver island");
            using var external = new Buffer<ResourceFlowDistribution<T>.Node>(2, 2, Allocator.Heap, "Connected island");
            local.Data[0] = Convert(_receiver, load);
            local.Data[1] = Convert(_producer, zero);
            external.Data[0] = Convert(externalReceiver.Entity, load);
            external.Data[1] = Convert(externalProducer.Entity, stock);

            var island = new ResourceFlowDistribution<T>.NodeSystem([local]);
            _paid = true;
            ResourceFlowDistribution<T>.RedistributeResources(island);
            Assert(_pairedGeneration == 1 && local.Data[0].CurrentFlow == OfferKW &&
                local.Data[1].CurrentFlow == -OfferKW && local.Data[1].MinFlow == 0,
                "The isolated solve must identify both endpoints and restore zero offer before publication.");
            using (scene.OpenCommandBufferIfNeeded())
                publish(local.Data, flows);
            Assert(_lastReceiverPublication == new Publication(scene, _receiver, _producer, 1, OfferKW) &&
                flows.ReadFrom(_receiver).CurrentFlow == OfferKW, "The actual publication must carry the exact pair in the probe.");

            var connected = new ResourceFlowDistribution<T>.NodeSystem([local, external]);
            _paid = true;
            ResourceFlowDistribution<T>.RedistributeResources(connected);
            Assert(_pairedGeneration == 0 && local.Data[1].CurrentFlow == 0 &&
                external.Data[1].CurrentFlow == -OfferKW && local.Data[0].CurrentFlow > 0 &&
                external.Data[0].CurrentFlow > 0 && local.Data[0].CurrentFlow + external.Data[0].CurrentFlow == OfferKW,
                "A multi-buffer solve must preserve stock power and exclude plugin power.");
            using (scene.OpenCommandBufferIfNeeded())
                publish(external.Data, flows);
            Assert(_lastReceiverPublication?.LaserGeneration == 1 && flows.ReadFrom(_receiver).CurrentFlow == OfferKW,
                "Publication for a different subnetwork does not revoke the previous sink assignment.");

            // Replace the producer row with an ordinary native producer and compare the
            // old and new receiver payloads using the real publisher and DCS command replay.
            local.Data[1] = external.Data[1];
            ResourceFlowDistribution<T>.RedistributeResources(island);
            Assert(_pairedGeneration == 0 && local.Data[0].CurrentFlow == OfferKW &&
                local.Data[1].CurrentFlow == -OfferKW && _solves == 3,
                "An identical stock assignment must never acquire laser provenance.");
            using (scene.OpenCommandBufferIfNeeded())
                publish(local.Data, flows);
            Assert(_lastReceiverPublication == new Publication(scene, _receiver, default, 0, OfferKW) &&
                flows.ReadFrom(_receiver).CurrentFlow == OfferKW && flows.ReadFrom(_producer).CurrentFlow == -OfferKW,
                "The old producer flow can coexist with an identical receiver payload from a different solve.");

            Console.WriteLine("PASS | solver sees all connected buffers | exact pair attributed | " +
                "joined solver excludes plugin power | publication hook records provenance | native payload has no expiry or provenance");
        }
        finally
        {
            _paid = false;
            _lastReceiverPublication = null;
            harmony.UnpatchAll(harmony.Id);
        }

        ResourceFlowDistribution<T>.Node Convert(DEntity id, ResourceNode node) =>
            (ResourceFlowDistribution<T>.Node)convert.Invoke(null, [id, node])!;
    }

    private static void BeforeSolve<T>(ResourceFlowDistribution<T>.NodeSystem system, out bool __state) where T : unmanaged
    {
        _solves++;
        _pairedGeneration = 0;
        __state = false;
        if (!_paid || system.NodeBuffers.Length != 1)
            return;
        var nodes = system.NodeBuffers[0].Data;
        if (nodes.Length != 2 || RowIdentity<T>.Read(nodes[0].Data) != _receiver ||
            RowIdentity<T>.Read(nodes[1].Data) != _producer || nodes[0].MinFlow != 0 ||
            nodes[1].MinFlow != 0 || nodes[1].MaxFlow != 0)
            return;
        _paid = false;
        __state = true;
        nodes[1].MinFlow = -OfferKW;
    }

    private static void AfterSolve<T>(ResourceFlowDistribution<T>.NodeSystem system, bool __state) where T : unmanaged
    {
        if (!__state)
            return;
        system.NodeBuffers[0].Data[1].MinFlow = FixedPoint.Zero;
        _pairedGeneration = _solves;
    }

    private static void AfterFailure<T>(ResourceFlowDistribution<T>.NodeSystem system, bool __state, Exception? __exception)
        where T : unmanaged
    {
        if (__state && __exception is not null)
        {
            system.NodeBuffers[0].Data[1].MinFlow = FixedPoint.Zero;
            _pairedGeneration = 0;
        }
    }

    private static void ObservePublication<T>(Span<ResourceFlowDistribution<T>.Node> nodes,
        EntityData<ResourceFlow> distributedFlow) where T : unmanaged
    {
        foreach (var node in nodes)
        {
            if (RowIdentity<T>.Read(node.Data) != _receiver)
                continue;
            var scene = (Scene)FlowScene.GetValue(distributedFlow)!;
            var paired = _pairedGeneration != 0 && nodes.Length == 2 &&
                RowIdentity<T>.Read(nodes[1].Data) == _producer;
            _lastReceiverPublication = new Publication(scene, _receiver, paired ? _producer : default,
                paired ? _pairedGeneration : 0, node.CurrentFlow);
            return;
        }
    }

    private static readonly PropertyInfo FlowScene = typeof(EntityData<ResourceFlow>)
        .GetProperty("Scene", BindingFlags.Instance | BindingFlags.NonPublic)!;

    private sealed record Publication(Scene Scene, DEntity Receiver, DEntity LaserProducer, int LaserGeneration, FixedPoint Flow);

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static class RowIdentity<T> where T : unmanaged
    {
        private static readonly PropertyInfo Entity = typeof(T).GetProperty("Entity")!;
        internal static DEntity Read(T row) => (DEntity)Entity.GetValue(row)!;
    }
}
