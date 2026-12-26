// The stationary TX or RX base in the game's own physics engine, on the exported models.
//   dotnet run --project checks/BaseCollider -- <Game2 directory> <released or earlier LaserPowerTX.vrm or LaserPowerRX.vrm> <new one>
// Occupied cells and mount points must equal the earlier model's; the solid shape must follow the visible mesh.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using Keen.Game2.Simulation.GameSystems.BlockDataGenerators;
using Keen.Game2.Simulation.GameSystems.BlockDataGenerators.MountPointSamplers;
using Keen.Game2.Simulation.GameSystems.Models;
using Keen.VRage.Core.Model.Serialization;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Core.EngineComponents.Utils;
using Keen.VRage.DCS.Components;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Havok;
using Keen.VRage.Physics.Queries;

if (args.Length != 3) throw new ArgumentException("Pass the Game2 directory, the earlier and the new LaserPowerTX.vrm (or LaserPowerRX.vrm).");
var game = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    var file = Path.Combine(game, name.Name + ".dll");
    return File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;
};
AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
{
    foreach (var file in new[] { Path.Combine(game, name), Path.Combine(game, name + ".dll") })
        if (File.Exists(file)) return NativeLibrary.Load(file);
    return 0;
};
return (int)Assembly.GetExecutingAssembly().GetType("Probe", true)!.GetMethod("Run")!.Invoke(null, [args[1], args[2]])!;

internal static class Probe
{
    private sealed record Model(IPhysicsCollider Solid, IPhysicsCollider Mesh, BlockOccupancyData Occupancy, string Cells, string Mounts, int MountCount);
    private static readonly Vector3 Centre = new(.125f);      // of the block in model space, z down
    private static bool _ok = true;

    public static int Run(string before, string after)
    {
        // The engine keeps its services in the execution context it was created in.
        var engine = ((Component)VRageHavok.Create()).Entity.Get<SelfContainedEngineComponent>();
        var context = (ExecutionContext)typeof(SelfContainedEngineComponent).GetField("_context", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        ExecutionContext.Run(context, _ => Check(before, after), null);
        return _ok ? 0 : 1;
    }

    private static void Check(string before, string after)
    {
        Keen.VRage.Library.Memory.BumpAllocator.Instance.Initialize();
        var colliders = VRagePhysics.Colliders;
        // TX: 5 m cube. RX: 5 x 5 x 2.5 m. Both elevation pivots are 5.2 m above the floor.
        bool rx = Path.GetFileName(after).StartsWith("LaserPowerRX"); float half = rx ? 1.25f : 2.5f;
        Model a = Load(colliders, before), b = Load(colliders, after);
        Say(a.Cells == b.Cells, $"occupied cells unchanged: {b.Cells}");
        Say(a.Mounts == b.Mounts && b.MountCount > 0, $"mount point cells unchanged: {a.MountCount} before, {b.MountCount} now");
        string[] was = a.Mounts.Split(';'), now = b.Mounts.Split(';');
        if (a.Mounts != b.Mounts) Console.WriteLine($"     gone: {string.Join("; ", was.Except(now))}\n     new: {string.Join("; ", now.Except(was))}");
        // Mass: the plugin gives the compound the mass of a full box; it must equal what the earlier model carried.
        using (var cube = colliders.AllocateBox(new BoxColliderArgs(Centre, new Vector3(2.5f, 2.5f, half))))
        {
            colliders.SetScaledMassProperties(cube);
            cube.TryGetMassProperties(out var m); a.Solid.TryGetMassProperties(out var old); b.Solid.TryGetMassProperties(out var bare);
            Say((m.CenterOfMass - old.CenterOfMass).Length() < .001f && (m.InvInertiaTensor - old.InvInertiaTensor).Length() < .001f * old.InvInertiaTensor.Length() && MathF.Abs(m.InvMass - old.InvMass) < .001f,
                $"mass centre and inertia as before: {m.CenterOfMass} (the smaller base alone would have {bare.CenterOfMass})");
        }

        // The surface of the solid shape against the visible one, both ways, at the points where rays from the sides and from above arrive.
        // Left out: the middle of the slewing ring (0.62 m), an open bore that the turntable of the yoke covers.
        var far = (Solid: 0f, Mesh: 0f); string solidAt = "", meshAt = ""; int points = 0, thin = 0;
        void Compare(Vector3 from, Vector3 to, string at)
        {
            float solid = Hit(b.Solid, from, to), mesh = Hit(b.Mesh, from, to);
            if (!float.IsInfinity(solid))
            {
                points++;
                var off = Distance(colliders, b.Mesh, from + (to - from) * solid);
                if (off > far.Solid) (far.Solid, solidAt) = (off, at);
            }
            if (!float.IsInfinity(mesh))
            {
                points++;
                var off = Distance(colliders, b.Solid, from + (to - from) * mesh);
                if (off > .15f) thin++;
                if (off > far.Mesh) (far.Mesh, meshAt) = (off, at);
            }
        }
        for (var up = -half + .05f; up < half; up += .05f)
            for (var t = 0; t < 360; t += 3)
            {
                var d = new Vector3(MathF.Cos(t * MathF.PI / 180), MathF.Sin(t * MathF.PI / 180), 0);
                var axis = Centre + new Vector3(0, 0, -up);
                Compare(axis + d * 4, axis + d * .62f, $"from the side, {up + half:0.00} m above the floor, azimuth {t}");
            }
        for (var x = -2.45f; x <= 2.46f; x += .07f)
            for (var y = -2.45f; y <= 2.46f; y += .07f)
                if (new Vector2(x, y).Length() > .62f) Compare(Centre + new Vector3(x, y, -4), Centre + new Vector3(x, y, 3), $"from above, x {x:0.00} y {y:0.00}");
        Say(far.Solid < .20f, $"solid surface away from the visible one, over or under it: at most {far.Solid * 100:0.0} cm of {points} points ({solidAt})");
        Say(thin < .01f * points, $"visible parts more than 15 cm outside the solid shape: {100f * thin / points:0.00} % of the points, at most {far.Mesh * 100:0} cm ({meshAt})");

        // A standing player (1.8 m, 0.35 m radius) next to the pedestal, on the plinth.
        foreach (var (name, model, free) in new[] { ("before", a, false), ("now", b, true) })
        {
            int open = 0, all = 0;
            for (var t = 0; t < 360; t += 5)
            {
                var d = new Vector3(MathF.Cos(t * MathF.PI / 180), MathF.Sin(t * MathF.PI / 180), 0);
                if (MathF.Abs(d.Y) < .55f) continue;      // the service pods and the console stand there
                all++;
                if (!Overlaps(colliders, model.Solid, Centre + d * 1.95f + new Vector3(0, 0, half - .50f), 1.8f, .35f)) open++;
            }
            Say(free ? open == all : open == 0, $"standing beside the pedestal, {name}: free at {open} of {all} positions");
        }
        Say(Overlaps(colliders, b.Solid, Centre + new Vector3(0, 1.3f, half - .50f), 1.8f, .35f), "the pedestal itself still stops a player");

        // Terminal: every sight line that meets the screen (dummy TerminalRight) meets the solid right behind it, not before it.
        var screen = rx ? new Vector3(2.09f, 0, .575f) : new Vector3(2.32f, 0, 1.575f); int good = 0, seen = 0;
        for (var side = -40; side <= 40; side += 10)
            for (var pitch = -10; pitch <= 70; pitch += 10)
                for (var u = -.18f; u <= .19f; u += .09f)
                    for (var v = -.12f; v <= .13f; v += .06f)
                    {
                        float s = side * MathF.PI / 180, p = pitch * MathF.PI / 180;
                        var target = Centre + screen + new Vector3(-.566f * v, u, -.824f * v);
                        var eye = target + new Vector3(MathF.Cos(p) * MathF.Cos(s), MathF.Cos(p) * MathF.Sin(s), -MathF.Sin(p)) * 2;
                        var end = eye + (target - eye) * 1.5f;
                        float solid = Hit(b.Solid, eye, end) * 3, mesh = Hit(b.Mesh, eye, end) * 3;
                        seen++; if (MathF.Abs(solid - mesh) < .08f) good++;
                    }
        Say(good == seen, $"terminal: {good} of {seen} sight lines to the screen end on the solid console");
        // The plugin's compound (Game/OpticalTracking.cs): base, yoke and head in one animated collider. The game tells the parts apart by index.
        var compound = (ICompoundCollider)colliders.AllocateCollider(new DynamicCompoundColliderArgs(3, animated: true));
        Span<uint> indices = stackalloc uint[3];
        var pivot = Centre + new Vector3(0, 0, half - 5.20f);
        ICompoundCollider.CompoundInstance Part(string part) => new(Solid(colliders, after.Replace(".vrm", part + ".vrm")), pivot, Quaternion.Identity);
        compound.AddSubColliderList([new(b.Solid), Part("_Yoke"), Part("_Optics")], indices);
        uint At(float up, Vector3 side)
        {
            using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderSweepQueryHit>("At");
            var axis = Centre + new Vector3(0, 0, half - up);
            compound.CastRay(hits, new RayCastArgs { Position = axis + side * 4, Direction = side * -4 }, Quaternion.Identity, CollisionPreset.Closest);
            return hits.Count == 0 ? uint.MaxValue : compound.GetLocalColliderIndex(hits[0].SubCollider);
        }
        bool parts = true;
        foreach (var up in new[] { .1f, .4f, .9f, 1.6f }) parts &= At(up, new(0, 1, 0)) == indices[0] && At(up, new(1, 0, 0)) == indices[0];
        parts &= At(rx ? 2.1f : 3.4f, new(0, 1, 0)) == indices[1] && At(2.6f, new(0, 1, 0)) == indices[1] && At(5.2f, new(0, 1, 0)) == indices[2];
        Say(parts, "plugin compound: hits on plinth, pods and pedestal belong to the base, higher ones to yoke and head");
        Console.WriteLine(_ok ? "ALL PASS" : "FAILED");
    }

    private static void Say(bool good, string text) { _ok &= good; Console.WriteLine((good ? "PASS " : "FAIL ") + text); }

    private static Model Load(IPhysicsColliders colliders, string path)
    {
        using var stream = File.OpenRead(path);
        using var model = ModelSerializationHelper.GetModelReader(".vrm", stream, path);
        using var data = model.ReadColliders();
        byte[] solid = data.ReadColliderData(), precise = data.ReadColliderPreciseData();
        var occupancyShapes = ColliderLoadingHelpers.DeserializeColliders(colliders, solid, data.HasOccupancyCollider ? data.ReadColliderOccupancyData() : null);
        var occupancy = new BlockOccupancyGenerator().Generate(occupancyShapes.Colliders);
        var mesh = ColliderLoadingHelpers.TryLoadFirstCollider(colliders, precise)!;
        var surfels = BlockMountPointsGenerator.GenerateMountPointSurfels(mesh, occupancy, MountPointSamplerType.Circular8.CreateSampler(), null, Base6Directions.DirectionFlags.All);
        var mounts = surfels.SelectMany(kv => kv.Value.Select(cell => $"{kv.Key} {cell}")).Order().ToArray();
        var body = ColliderLoadingHelpers.TryLoadFirstCollider(colliders, solid)!;
        return new(body, mesh, occupancy, $"{string.Join(", ", occupancy.CellGroups)} bounds {occupancy.Bounds}", string.Join(";", mounts), mounts.Length);
    }

    private static IPhysicsCollider Solid(IPhysicsColliders colliders, string path)
    {
        using var stream = File.OpenRead(path);
        using var model = ModelSerializationHelper.GetModelReader(".vrm", stream, path);
        using var data = model.ReadColliders();
        return ColliderLoadingHelpers.TryLoadFirstCollider(colliders, data.ReadColliderData())!;
    }

    private static float Hit(IPhysicsCollider collider, Vector3 from, Vector3 to)
    {
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderSweepQueryHit>("Hit");
        collider.CastRay(hits, new RayCastArgs { Position = from, Direction = to - from }, Quaternion.Identity, CollisionPreset.Closest);
        return hits.Count == 0 ? float.PositiveInfinity : (float)hits[0].Fraction;
    }

    /// <summary>Metres from a point to a collider, 0 inside a solid one.</summary>
    private static float Distance(IPhysicsColliders colliders, IPhysicsCollider collider, Vector3 point)
    {
        const float Radius = .001f;
        using var probe = colliders.AllocateSphere(new SphereColliderArgs(Radius));
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline4<ColliderNearestQueryHit>("Distance");
        collider.QueryCollider(hits, new ColliderQueryArgs { Collider = probe, Transform = new WorldTransform(point), MaxDistance = 2 }, Quaternion.Identity, CollisionPreset.Closest);
        return hits.Count == 0 ? 2 : MathF.Max((float)hits[0].SeparatingDistance + Radius, 0);
    }

    private static bool Overlaps(IPhysicsColliders colliders, IPhysicsCollider collider, Vector3 feet, float height, float radius)
    {
        using var player = colliders.AllocateCapsule(new CapsuleColliderArgs(new(0, 0, -radius), new(0, 0, radius - height), radius));
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline4<ColliderNearestQueryHit>("Overlaps");
        collider.QueryCollider(hits, new ColliderQueryArgs { Collider = player, Transform = new WorldTransform(feet), MaxDistance = 0 }, Quaternion.Identity);
        return hits.Count > 0;
    }
}
