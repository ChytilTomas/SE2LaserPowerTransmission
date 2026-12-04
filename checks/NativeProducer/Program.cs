using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.DCS;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Internal;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;

if (args.Length != 1)
    throw new ArgumentException("Pass the installed Game2 directory.");

var game = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var file = Path.Combine(game, name.Name + ".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};
Assembly.GetExecutingAssembly().GetType("NativeProducerProbe", throwOnError: true)!
    .GetMethod("Run")!.Invoke(null, null);

internal static class NativeProducerProbe
{
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private const int OfferKW = 4500;
    private static readonly StringId Electricity = StringId.Get("Electricity");
    private static Authorization? _authorization;
    private static bool _interruptAfterAuthorization;
    private delegate void AdjustCharge(ref ResourceContainerComponent.ResourceContainerData charge,
        ResourceFlow flow, Writable<ResourceNode> storage);

    public static void Run()
    {
        var convert = typeof(ResourceDistributorComponent).GetMethod("CreateDistributionNode", PrivateStatic)!;
        var nodeData = convert.ReturnType.GetGenericArguments()[0];
        typeof(NativeProducerProbe).GetMethod(nameof(Check), PrivateStatic)!
            .MakeGenericMethod(nodeData).Invoke(null, [convert]);
    }

    private static unsafe void Check<T>(MethodInfo convert) where T : unmanaged
    {
        AllocationProvenance.Check<T>(convert);
        var definition = new ResourceContainerDefinition();
        typeof(ResourceContainerDefinition).GetProperty(nameof(definition.MaxChargingRate))!
            .SetValue(definition, (FixedPoint)OfferKW);
        using var handle = new ReferenceHandle<ResourceContainerDefinition>(definition);
        var charge = new ResourceContainerComponent.ResourceContainerData
        {
            Definition = handle,
            Mode = ContainerMode.Charge,
            MaxCapacity = (FixedPoint)100000,
        };
        var receiver = ResourceNode.CreateConsumer(Electricity, OfferKW, 0, ResourceFlowType.Adaptive);
        var changed = false;
        var storage = new Writable<ResourceNode>(&receiver, &changed);
        var adjust = BindSurvivalCharge();

        var producer = ResourceNode.CreateProducer(Electricity, OfferKW, 0);
        var full = Allocate(producer, OfferKW);
        var partial = Allocate(producer, 1800);
        Equal(OfferKW, full, "full receiver assignment");
        Equal(1800, partial, "receiver allocation below offered capacity");

        var oneFrame = ResourceUnit.FlowValueToFrameValue(full);
        Equal((FixedPoint)75.0015m, oneFrame, "native conversion from kW to frame kJ");
        Apply(full);
        Equal(oneFrame, charge.CurrentChargeValue, "first application");

        // Model a published flow held across jobs while zero is requested and awaits redistribution.
        // The native charge body gets only the existing flow, independent of the current offer.
        producer.MaxResourcesOut = FixedPoint.Zero;
        for (var tick = 0; tick < 3; tick++)
            Apply(full);
        Equal(4 * oneFrame, charge.CurrentChargeValue, "same assignment applied four times");

        var zero = Allocate(producer, OfferKW);
        Equal(0, zero, "zero offer followed by redistribution");
        Apply(zero);
        Equal(4 * oneFrame, charge.CurrentChargeValue, "zero assignment adds no charge");
        Console.WriteLine($"PASS | allocated full/partial/zero: {full}/{partial}/{zero} kW | " +
            $"one paid frame: {oneFrame} kJ | four native applications: {charge.CurrentChargeValue} kJ | " +
            "receiver bounded by offer alone: FAIL");
        CheckAuthorization(ref charge, storage, full, oneFrame);

        FixedPoint Allocate(ResourceNode supply, int demand)
        {
            var sink = ResourceNode.CreateConsumer(Electricity, demand, 0, ResourceFlowType.Adaptive);
            using var nodes = new Buffer<ResourceFlowDistribution<T>.Node>(2, 2, Allocator.Heap, "Receiver probe");
            nodes.Data[0] = (ResourceFlowDistribution<T>.Node)convert.Invoke(null, [default(DEntity), sink])!;
            nodes.Data[1] = (ResourceFlowDistribution<T>.Node)convert.Invoke(null, [default(DEntity), supply])!;
            ResourceFlowDistribution<T>.RedistributeResources(nodes);
            Equal(-nodes.Data[0].CurrentFlow, nodes.Data[1].CurrentFlow, "paired allocator flows");
            return nodes.Data[0].CurrentFlow;
        }

        void Apply(FixedPoint flow)
        {
            adjust(ref charge, new ResourceFlow { CurrentFlow = flow }, storage);
        }
    }

    private static void CheckAuthorization(ref ResourceContainerComponent.ResourceContainerData charge,
        Writable<ResourceNode> storage, FixedPoint flow, FixedPoint frame)
    {
        var target = typeof(ResourceContainerComponent).GetMethod("ResourceEntity_AdjustCharge", PrivateStatic)!;
        var receiver = (ResourceContainerInventoryComponent)RuntimeHelpers.GetUninitializedObject(
            typeof(ResourceContainerInventoryComponent));
        var stock = (ResourceContainerInventoryComponent)RuntimeHelpers.GetUninitializedObject(
            typeof(ResourceContainerInventoryComponent));
        var native = BindSurvivalCharge(receiver);
        var apply = new ResourceFlow { CurrentFlow = flow };
        var harmony = new Harmony("se2lpt.offline-receiver-authorization");
        // Bind before patching, but keep the wrapper uninvoked until the entry point is patched.
        // Capture how native full-charge rounding behaves without a guard.
        var microKJ = (FixedPoint)0.000001m;
        charge.CurrentChargeValue = charge.MaxCapacity - frame - microKJ;
        var before = charge.CurrentChargeValue;
        BindSurvivalCharge(stock)(ref charge, apply, storage);
        Equal(frame + microKJ, charge.CurrentChargeValue - before, "native near-full snap exceeds nominal kJ");

        harmony.Patch(target, prefix: new HarmonyMethod(typeof(NativeProducerProbe), nameof(Authorize))
            { priority = Priority.First });
        var interrupt = new Harmony("se2lpt.offline-receiver-interruption");
        interrupt.Patch(target, prefix: new HarmonyMethod(typeof(NativeProducerProbe), nameof(Interrupt))
            { priority = Priority.Last });
        try
        {
            charge.CurrentChargeValue = FixedPoint.Zero;
            _authorization = new Authorization(receiver, flow, frame.RawValue);
            for (var tick = 1; tick <= 4; tick++)
            {
                _authorization.Tick = tick;
                _authorization.AttributedTick = tick;
                native(ref charge, apply, storage);
            }
            Equal(frame, charge.CurrentChargeValue, "four applications with one frame budget");
            Equal(0, (FixedPoint)(_authorization.Available / 1_000_000m), "budget exhausted");

            charge.CurrentChargeValue = FixedPoint.Zero;
            _authorization = new Authorization(receiver, flow, checked(2 * frame.RawValue))
                { Tick = 1, AttributedTick = 1 };
            native(ref charge, apply, storage);
            native(ref charge, apply, storage);
            Equal(frame, charge.CurrentChargeValue, "duplicate application within one authorized tick");

            _authorization.Tick = 2;
            native(ref charge, apply, storage);
            Equal(frame, charge.CurrentChargeValue, "unattributed delivery with funded balance");
            Equal(frame, (FixedPoint)(_authorization.Available / 1_000_000m), "ambiguous delivery never debited");

            var stockCharge = charge;
            BindSurvivalCharge(stock)(ref stockCharge, apply, storage);
            Equal(2 * frame, stockCharge.CurrentChargeValue, "unrelated stock receiver unaffected");

            _authorization.AttributedTick = 2;
            native(ref charge, new ResourceFlow { CurrentFlow = 1800 }, storage);
            Equal(frame, charge.CurrentChargeValue, "flow differs from authorized assignment");

            charge.CurrentChargeValue = charge.MaxCapacity - frame - microKJ;
            before = charge.CurrentChargeValue;
            native(ref charge, apply, storage);
            Equal(before, charge.CurrentChargeValue, "near-full charge denied to protect the budget");

            charge.CurrentChargeValue = charge.MaxCapacity - frame - 1;
            before = charge.CurrentChargeValue;
            _interruptAfterAuthorization = true;
            try
            {
                native(ref charge, apply, storage);
                throw new InvalidOperationException("The interrupted native call unexpectedly returned.");
            }
            catch (DeliveryInterrupted) { }
            finally { _interruptAfterAuthorization = false; }
            Equal(before, charge.CurrentChargeValue, "interrupted call did not apply native charge");
            Equal(0, (FixedPoint)(_authorization.Available / 1_000_000m), "interrupted authorization remains spent");
            native(ref charge, apply, storage);
            Equal(before, charge.CurrentChargeValue, "interrupted call cannot replay");
            Console.WriteLine(FormattableString.Invariant(
                $"PASS | Harmony: four retained applications capped at {frame} kJ | duplicate, ambiguous, mismatched, near-full and interrupted paths rejected | unrelated charge passed"));
        }
        finally
        {
            _authorization = null;
            interrupt.UnpatchAll(interrupt.Id);
            harmony.UnpatchAll(harmony.Id);
        }
    }

    private static void Authorize(ResourceContainerComponent component,
        ref ResourceContainerComponent.ResourceContainerData container, ref ResourceFlow flow)
    {
        var authorization = _authorization;
        if (authorization is null || !ReferenceEquals(authorization.Receiver, component) || flow.CurrentFlow <= 0)
            return;

        var original = flow.CurrentFlow;
        flow.CurrentFlow = FixedPoint.Zero;
        var cost = ResourceUnit.FlowValueToFrameValue(original).RawValue;
        var charge = container.CurrentChargeValue.RawValue;
        var capacity = container.MaxCapacity.RawValue;
        // Leave enough headroom and charging rate to prevent the native full-charge snap.
        if (cost <= 0 || charge < 0 || capacity < charge || cost > capacity - charge ||
            capacity - charge - cost < 1_000_000 ||
            container.Mode != ContainerMode.Charge || container.Definition.Value.MaxChargingRate < 1)
            return;

        lock (authorization)
        {
            if (authorization.Tick != authorization.AttributedTick || original != authorization.Flow ||
                authorization.SpentTick == authorization.Tick ||
                cost > authorization.Available)
                return;
            authorization.Available -= cost;
            authorization.SpentTick = authorization.Tick;
            flow.CurrentFlow = original;
        }
    }

    private static void Interrupt()
    {
        if (_interruptAfterAuthorization)
            throw new DeliveryInterrupted();
    }

    private sealed class DeliveryInterrupted : Exception;

    // AttributedTick is injected by the offline harness. The actual native flow does not carry it.
    private sealed class Authorization(ResourceContainerComponent receiver, FixedPoint flow, long available)
    {
        public readonly ResourceContainerComponent Receiver = receiver;
        public readonly FixedPoint Flow = flow;
        public long Available = available;
        public int Tick;
        public int AttributedTick;
        public int SpentTick;
    }

    private static AdjustCharge BindSurvivalCharge(ResourceContainerComponent? component = null)
    {
        var adjust = typeof(ResourceContainerComponent).GetMethod("ResourceEntity_AdjustCharge", PrivateStatic)!;
        var arguments = typeof(AdjustCharge).GetMethod("Invoke")!.GetParameters();
        var wrapper = new DynamicMethod("AdjustInSurvival", typeof(void),
            [typeof(ResourceContainerComponent), .. Array.ConvertAll(arguments, parameter => parameter.ParameterType)],
            restrictedSkipVisibility: true);
        var il = wrapper.GetILGenerator();
        // The installed method takes a ref struct that wraps a nonpublic Creative tag.
        // An initialized default Optional<CreativeTag> has no Creative tag.
        var creative = il.DeclareLocal(adjust.GetParameters()[4].ParameterType);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_3);
        il.Emit(OpCodes.Ldloc, creative);
        il.Emit(OpCodes.Call, adjust);
        il.Emit(OpCodes.Ret);
        return (AdjustCharge)wrapper.CreateDelegate(typeof(AdjustCharge), component);
    }

    private static void Equal(FixedPoint expected, FixedPoint actual, string name)
    {
        if (expected != actual)
            throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
    }
}
