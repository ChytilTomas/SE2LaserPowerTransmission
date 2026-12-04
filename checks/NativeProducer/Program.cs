using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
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

    private static AdjustCharge BindSurvivalCharge()
    {
        var adjust = typeof(ResourceContainerComponent).GetMethod("ResourceEntity_AdjustCharge", PrivateStatic)!;
        var arguments = typeof(AdjustCharge).GetMethod("Invoke")!.GetParameters();
        var wrapper = new DynamicMethod("AdjustInSurvival", typeof(void),
            Array.ConvertAll(arguments, parameter => parameter.ParameterType), restrictedSkipVisibility: true);
        var il = wrapper.GetILGenerator();
        // The installed method takes a ref struct that wraps a nonpublic Creative tag.
        // An initialized default Optional<CreativeTag> has no Creative tag.
        var creative = il.DeclareLocal(adjust.GetParameters()[4].ParameterType);
        il.Emit(OpCodes.Ldnull); // Installed body does not use the component argument.
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldloc, creative);
        il.Emit(OpCodes.Call, adjust);
        il.Emit(OpCodes.Ret);
        return wrapper.CreateDelegate<AdjustCharge>();
    }

    private static void Equal(FixedPoint expected, FixedPoint actual, string name)
    {
        if (expected != actual)
            throw new InvalidOperationException($"{name}: expected {expected}, got {actual}");
    }
}
