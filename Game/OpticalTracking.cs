#if WIRELESS_LINK
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Builders;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Core.Model;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.Materials.Templates;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal static class OpticalTracking
{
    internal static readonly Guid TxDefinition = new("edf520bd-291f-536a-97f2-e3c45d32de24");
    internal static readonly Guid RxDefinition = new("0ddc9465-7f9d-5805-9d07-634fb630aba8");
    private const float Degree = MathF.PI / 180;
    private static readonly Vector3 BlockOffset = new(.125f);
    private static readonly Vector3 Up = new(0, 0, -1);
    private static readonly Vector3 Right = new(1, 0, 0);
    private const float MinimumElevation = -30 * Degree;
    private const float MaximumElevation = MathF.PI / 2;
    // Both pivot heights are 5.2 m above their respective mounting faces.
    private static readonly Mount Tx = new(
        new("dc09351e-a09a-4498-86b4-7acb4b1f307f"), new("75cf95d3-bc7c-46c8-a422-34379e23ee30"),
        new("2872dd1b-bdc9-5f96-9f7c-d78c5f54c61d"), new(0, 0, -2.70f), 1.964f, 1, 0);
    private static readonly Mount Rx = new(
        new("dc09351e-a09a-4498-86b4-7acb4b1f307e"), new("75cf95d3-bc7c-46c8-a422-34379e23ee31"),
        new("e5c20cee-670b-5242-9dd4-f536a904fd23"), new(0, 0, -3.95f), .42f - .362f, -1, MathF.PI / 2 - .27f);
    // Conservative bounds of the approved optical FBX, sliced along its local Y axis.
    // Each face is clipped at the slice boundaries before computing these extents.
    private static readonly BoundingBox[] TxSweep =
    [
        new(new(-1.365f,-2.301f,-1.402f), new(1.365f,-1.700f,1.099f)),
        new(new(-1.400f,-1.700f,-1.530f), new(1.400f,-0.649f,1.120f)),
        new(new(-1.400f,-0.650f,-1.495f), new(1.400f,0.450f,1.142f)),
        new(new(-1.163f,0.450f,-1.158f), new(1.163f,1.450f,1.158f)),
        new(new(-1.120f,1.450f,-1.120f), new(1.120f,2.490f,1.120f)),
    ];
    private static readonly BoundingBox[] RxSweep =
    [
        new(new(-1.978f,-2.547f,-0.452f), new(1.978f,-1.350f,0.421f)),
        new(new(-2.283f,-1.350f,-0.710f), new(2.283f,-0.649f,0.440f)),
        new(new(-2.470f,-0.650f,-1.030f), new(2.470f,0.651f,0.326f)),
        new(new(-2.206f,0.649f,-1.162f), new(2.206f,1.350f,-0.034f)),
        new(new(-1.798f,1.350f,-1.308f), new(1.798f,2.274f,-0.317f)),
    ];
    private static readonly BoundingBox[] TxYoke =
    [
        new(new(-1.59f,-.27f,2.405f),new(1.59f,.27f,2.575f)),
        new(new(-1.67f,-.30f,-.30f),new(-1.35f,.30f,2.50f)),
        new(new(1.35f,-.30f,-.30f),new(1.67f,.30f,2.50f)),
    ];
    private static readonly BoundingBox[] RxYoke =
    [
        new(new(-2.58f,-.26f,2.645f),new(2.58f,.26f,2.815f)),
        new(new(-2.70f,-.27f,-.269f),new(-2.42f,.27f,2.73f)),
        new(new(2.42f,-.27f,-.269f),new(2.70f,.27f,2.73f)),
    ];

    private sealed record Mount(Guid Optics, Guid Yoke, Guid Base, Vector3 Pivot, float CentreOffset,
        int ForwardSign, float Rest)
    {
        internal Aim RestAim => new(0, Rest);
        internal Vector3 Position => Pivot + BlockOffset;
        internal Vector3 Forward => new(0, ForwardSign * MathF.Cos(Rest), -MathF.Sin(Rest));
    }

    internal readonly record struct Aim(float Yaw, float Elevation);
    private readonly record struct Pose(RelativeTransform Transform, RelativeTransform Yoke, Vector3 Centre, Vector3 Forward);
    private readonly record struct Endpoint(Aim Aim, Pose Pose, Vector3I? ObstructingCell);
    private sealed record Motion(Aim Aim, long Time);
    private sealed record RenderPose(Mount Mount, Vector3D Origin, Pose Pose);
    private sealed record RenderSnapshot(Scene Scene, List<RenderPose> Poses);
    private static readonly ConditionalWeakTable<FunctionalBlockComponent, Motion> Motions = new();
    private static RenderSnapshot? _snapshot;
    private static readonly ConcurrentDictionary<CubeBlockComponent, AnimatedCollider> Colliders = new(ReferenceEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Guid, byte> MissingColliders = new();

    // Grid physics owns the block mapping. Use the same animated compound layout as a stock piston.
    private sealed class AnimatedCollider
    {
        internal readonly Mount Mount;
        internal bool LoggedMove;
        internal readonly ICompoundCollider Compound;
        private readonly IPhysicsCollider _yoke;
        private readonly IPhysicsCollider _head;
        private readonly uint[] _indices = new uint[2];
        private Pose _pose;

        internal AnimatedCollider(IPhysicsColliders physics, Mount mount, IPhysicsCollider body,
            IPhysicsCollider yoke, IPhysicsCollider head, Pose pose)
        {
            Mount = mount;
            _yoke = yoke;
            _head = head;
            Compound = (ICompoundCollider)physics.AllocateCollider(new DynamicCompoundColliderArgs(3, animated: true));
            Span<uint> indices = stackalloc uint[3];
            Compound.AddSubColliderList([new(body), Instance(yoke, pose.Yoke), Instance(head, pose.Transform)], indices);
            indices[1..].CopyTo(_indices);
            if (body.TryGetMassProperties(out var mass))
                Compound.SetMassProperties(in mass);
            _pose = pose;
        }

        internal bool IsMovingPart(SubColliderKey key)
        {
            var index = Compound.GetLocalColliderIndex(key);
            return index == _indices[0] || index == _indices[1];
        }

        internal void Move(Pose pose)
        {
            if (_pose == pose)
                return;
            Compound.UpdateSubColliderList(_indices, [Instance(_yoke, pose.Yoke), Instance(_head, pose.Transform)]);
            _pose = pose;
        }

        private static ICompoundCollider.CompoundInstance Instance(IPhysicsCollider collider, RelativeTransform transform) =>
            new(collider, transform.Position, transform.Orientation);
    }
    private sealed class RenderPart(CubeBlockComponent block, BlockModelRenderer renderer, GridRenderComponent grid, Mount mount)
    {
        internal readonly CubeBlockComponent Block = block;
        internal readonly BlockModelRenderer Renderer = renderer;
        internal readonly GridRenderComponent Grid = grid;
        internal readonly Mount Mount = mount;
        internal ModelEntity Model;
        internal ModelEntity Yoke;
        internal RelativeTransform? Transform;
        internal RelativeTransform? YokeTransform;
        internal ColorHSV? Color;
        internal LightState? Light;
        internal int LensStep = -1;
        internal ModelEntity LensModel;
    }
    private static readonly ConcurrentDictionary<BlockRenderComponent, RenderPart> Parts = new();

    internal static void Declare(Feature feature)
    {
        VerifyMountAxes();
        foreach (var field in new[] { "_block", "_renderer", "_gridRender" })
            feature.NeedField(typeof(BlockRenderComponent), field);
        feature.Postfix(typeof(BlockRenderComponent), "Init", typeof(OpticalTracking), nameof(AfterRenderInit), args: []);
        feature.Prefix(typeof(BlockRenderComponent), "Destroy", typeof(OpticalTracking), nameof(BeforeRenderDestroy), args: []);
        feature.Postfix(typeof(BlockPhysicsUtils), nameof(BlockPhysicsUtils.TryGetBlockCustomCollider),
            typeof(OpticalTracking), nameof(AfterCustomCollider), args: [typeof(Entity)]);
        feature.Prefix(typeof(GridPhysicsComponent), "AddCatalogColliders", typeof(OpticalTracking), nameof(BeforeAddCatalogColliders),
            args: [typeof(ReadOnlySpan<ISparseGridCollider.Block>), typeof(Span<int>), typeof(Span<CubeBlockComponent>)]);
        feature.Postfix(typeof(BlockPhysicsUtils), nameof(BlockPhysicsUtils.TryGetBlockCurrentCollider),
            typeof(OpticalTracking), nameof(AfterCurrentCollider), args: [typeof(Entity)]);
        feature.Postfix(typeof(BlockPhysicsUtils), nameof(BlockPhysicsUtils.IsHitBlockSolid),
            typeof(OpticalTracking), nameof(AfterSolidHit));
        // Placement and projection previews show only the base model plus the client prefab's subparts; ours are
        // rendered at runtime, so add them to the preview at the parking pose. Built blocks are unaffected.
        feature.NeedField(typeof(PreviewHostComponent), "_definition");
        feature.Postfix(typeof(PreviewHostComponent), "CollectBlockRenderState", typeof(OpticalTracking),
            nameof(AfterCollectBlockRenderState), args: [typeof(EntityObjectBuilder)]);
        feature.Postfix(typeof(CubeBlockComponent), "Destroy", typeof(OpticalTracking), nameof(AfterBlockDestroy), args: []);
    }

    private static bool _previewFailed;
    private static readonly HashSet<Guid> _previewSeen = [];

    private static void AfterCollectBlockRenderState(PreviewHostComponent __instance, EntityObjectBuilder block,
        EntityObjectBuilder __result, PreviewHostDefinition ____definition)
    {
        try
        {
            // EntityObjectBuilder.Definition is the prefab composite; the block definition (the GUID the mounts use)
            // is the CubeBlockComponent definition, as PreviewHostComponent itself reads it.
            var guid = block.Definition<CubeBlockComponent, CubeBlockDefinition>().Guid;
            if (_previewSeen.Add(guid)) Log.Write($"Preview hook ran for block definition {guid}.");
            var mount = guid == TxDefinition ? Tx : guid == RxDefinition ? Rx : null;
            if (mount is null || __result is null) return;
            if (!__result.Has<BlockPreviewComponent>())
            {
                if (_previewSeen.Add(mount.Base)) Log.Write($"Preview for {guid} has no BlockPreviewComponent; subparts not added.");
                return;
            }
            var cube = block.OB<CubeBlockComponent, CubeBlockObjectBuilder>();
            if (__instance.UseBuildStages && cube.BuildProgress < 1f) return;
            var pose = MakePose(mount, mount.RestAim);
            foreach (var (asset, transform) in new[] { (mount.Optics, pose.Transform), (mount.Yoke, pose.Yoke) })
            {
                var part = ____definition.BlockPreviewPrefab.Get();
                part.GetChildTransform() = transform;
                var builder = part.OB<BlockPreviewComponent, BlockPreviewObjectBuilder>();
                builder.Model = new ResourceHandle<ModelAsset>(asset);
                builder.Color = cube.Color;
                __result.AddDirectChild(part);
            }
            if (_previewSeen.Add(mount.Optics)) Log.Write($"Preview subparts added for {(mount == Tx ? "TX" : "RX")} at parking pose (build stages {__instance.UseBuildStages}).");
        }
        catch (Exception e)
        {
            if (!_previewFailed) { _previewFailed = true; Log.Write($"Placement preview subparts failed: {e.Message}"); }
        }
    }

    private static void AfterCustomCollider(Entity block, ref IPhysicsCollider? __result)
    {
        if (__result is null && block.TryGet<CubeBlockComponent>() is { } endpoint)
            __result = GetCompound(block, endpoint);
    }

    // The grid builds its sparse collider from block structs created at an inlined call site that bypasses
    // the TryGetBlockCustomCollider patch. Supply the compound where the structs are consumed.
    private static void BeforeAddCatalogColliders(ReadOnlySpan<ISparseGridCollider.Block> blocks, Span<int> indices,
        Span<CubeBlockComponent> components)
    {
        var writable = MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(blocks), blocks.Length);
        for (var i = 0; i < writable.Length; i++)
        {
            var component = components[indices[i]];
            if (GetMount(component) is null || BlockPhysicsUtils.TryGetBlockPhysicsColliderProvider(component.Entity)?.CustomCollider is not null ||
                GetCompound(component.Entity, component) is not { } compound)
                continue;
            var b = writable[i];
            writable[i] = new ISparseGridCollider.Block(b.BlockIndex, b.Position, b.Orientation, compound);
        }
    }

    private static IPhysicsCollider? GetCompound(Entity block, CubeBlockComponent endpoint)
    {
        if (GetMount(endpoint) is not { } mount)
            return null;
        lock (Colliders)
        {
            if (!Colliders.TryGetValue(endpoint, out var collider))
            {
                var session = block.GetSession();
                var provider = session.TryGet<IColliderProvider>();
                var physics = session.TryGet<IPhysics>();
                if (physics is null || provider?.TryGetCollider(new ResourceHandle<ModelAsset>(mount.Base)) is not { } body ||
                    provider.TryGetCollider(new ResourceHandle<ModelAsset>(mount.Yoke)) is not { } yoke ||
                    provider.TryGetCollider(new ResourceHandle<ModelAsset>(mount.Optics)) is not { } head)
                {
                    if (MissingColliders.TryAdd(mount.Base, 0))
                        Log.Write($"Missing SDK collision shape for optical mount {mount.Base}.");
                    return null;
                }
                collider = new AnimatedCollider(physics.Colliders, mount, body, yoke, head,
                    MakePose(mount, SavedAim(endpoint) ?? mount.RestAim));
                Colliders[endpoint] = collider;
                Log.Write($"Optical collider registered for {(mount == Tx ? "TX" : "RX")} at {block.Data.GetWorldTransform().Position}: base+yoke+head compound.");
            }
            return collider.Compound;
        }
    }
    private static void AfterCurrentCollider(Entity block, ref IPhysicsCollider? __result)
    {
        if (block.TryGet<CubeBlockComponent>() is { } endpoint && Colliders.TryGetValue(endpoint, out var collider) &&
            BlockPhysicsUtils.TryGetBlockPhysicsColliderProvider(block)?.CustomCollider is null)
            __result = collider.Compound;
    }

    private static void AfterSolidHit(Entity hitEntity, in SweepQueryHit hit, ref bool __result)
    {
        if (__result || hitEntity.TryGet<GridPhysicsComponent>() is not { } grid ||
            grid.TryGetEntityFromSubCollider(hit.SubCollider) is not { } entity ||
            entity.TryGet<CubeBlockComponent>() is not { } endpoint ||
            !Colliders.TryGetValue(endpoint, out var collider) ||
            BlockPhysicsUtils.TryGetBlockPhysicsColliderProvider(entity)?.CustomCollider is not null)
            return;
        if (grid.TryGetBlockSubColliderKey(hit.SubCollider) is { } localKey)
            __result = collider.IsMovingPart(localKey);
    }

    private static void AfterBlockDestroy(CubeBlockComponent __instance)
    {
        if (Colliders.TryRemove(__instance, out var collider))
            collider.Compound.Dispose();
    }

    internal static void UpdateClientColliders(Scene scene)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is null || !Hooks.IsOpticsClient(scene, snapshot.Scene))
            return;
        foreach (var (block, collider) in Colliders)
        {
            if (!ReferenceEquals(block.Entity.Scene, scene) || block.Grid is not { GridClosing: false })
                continue;
            var origin = block.Data.GetWorldTransform().Position;
            var pose = FindPose(collider.Mount, origin, snapshot.Poses);
            collider.Move(pose);
            if (collider.LoggedMove is false)
            {
                collider.LoggedMove = true;
                Log.Write($"Optical collider animated: {(collider.Mount == Tx ? "TX" : "RX")} head {pose.Transform.Position} yoke {pose.Yoke.Position}.");
            }
        }
    }

    private static readonly Dictionary<PowerableBlockComponent, long> UnpairedSince = new();
    private const long ParkingDelayMs = 500;

    internal static void Reset()
    {
        Volatile.Write(ref _snapshot, null);
        UnpairedSince.Clear();
    }

    internal static Aim? SavedAim(CubeBlockComponent block) =>
        block is FunctionalBlockComponent functional && Motions.TryGetValue(functional, out var motion) ? motion.Aim : null;

    internal static void RestoreAim(FunctionalBlockComponent block, Aim aim)
    {
        if (GetMount(block) is not null && float.IsFinite(aim.Yaw) && MathF.Abs(aim.Yaw) <= MathF.PI &&
            float.IsFinite(aim.Elevation) && aim.Elevation is >= MinimumElevation and <= MaximumElevation)
            Motions.AddOrUpdate(block, new Motion(aim, 0));
    }

    private static Mount? GetMount(CubeBlockComponent block) =>
        block.Definition.Guid == TxDefinition ? Tx : block.Definition.Guid == RxDefinition ? Rx : null;

    internal static void Publish(Scene scene, IEnumerable<PowerableBlockComponent> blocks, bool paused)
    {
        var poses = new List<RenderPose>();
        foreach (var block in blocks)
        {
            if (GetMount(block) is not { } mount || SavedAim(block) is not { } aim)
                continue;
            var world = block.Data.GetWorldTransform();
            var pose = MakePose(mount, aim);
            if (!paused && WirelessPairing.Peer(block) == Guid.Empty && aim != mount.RestAim)
            {
                // Mechanical delay after unpairing, then return to parking.
                long now = Environment.TickCount64;
                if (!UnpairedSince.TryGetValue(block, out long since))
                    UnpairedSince[block] = since = now;
                if (now - since >= ParkingDelayMs)
                    pose = Step(mount, block, mount.RestAim).Pose;
            }
            else
                UnpairedSince.Remove(block);
            poses.Add(new RenderPose(mount, world.Position, pose));
        }
        Volatile.Write(ref _snapshot, new RenderSnapshot(scene, poses));
    }

    internal static string? Advance(FunctionalBlockComponent tx, FunctionalBlockComponent rx,
        ref Vector3D start, ref Vector3D end)
    {
        bool dedicatedTx = tx.Definition.Guid == TxDefinition;
        bool dedicatedRx = rx.Definition.Guid == RxDefinition;
        if (!dedicatedTx && !dedicatedRx)
            return null;

        var txWorld = tx.Data.GetWorldTransform();
        var rxWorld = rx.Data.GetWorldTransform();
        // The optical centres lie on the two pivot axes, so a common pivot-to-pivot
        // line gives exact opposing aim without chasing the other head's live pose.
        var txPivot = dedicatedTx ? WorldTransform.Transform(Tx.Position, txWorld) : start;
        var rxPivot = dedicatedRx ? WorldTransform.Transform(Rx.Position, rxWorld) : end;
        var pivotDelta = rxPivot - txPivot;
        if (pivotDelta.LengthSquared() < 1e-8)
            return "optical centres overlap";
        Endpoint? txPart = dedicatedTx ? Step(Tx, tx,
            DirectionToAim(Tx, WorldTransform.TransformDirectionInv(pivotDelta, txWorld), SavedAim(tx)?.Yaw ?? 0)) : null;
        Endpoint? rxPart = dedicatedRx ? Step(Rx, rx,
            DirectionToAim(Rx, WorldTransform.TransformDirectionInv(-pivotDelta, rxWorld), SavedAim(rx)?.Yaw ?? 0)) : null;
        if (txPart is { } txOptics) start = WorldTransform.Transform(txOptics.Pose.Centre, txWorld);
        if (rxPart is { } rxOptics) end = WorldTransform.Transform(rxOptics.Pose.Centre, rxWorld);
        var delta = end - start;
        if (delta.LengthSquared() < 1e-8) return "optical centres overlap";
        var direction = Vector3D.Normalize(delta);
        return AlignmentWait("TX", Tx, txPart, txWorld, direction) ??
               AlignmentWait("RX", Rx, rxPart, rxWorld, -direction);
    }

    private static Endpoint Step(Mount mount, FunctionalBlockComponent block, Aim desired)
    {
        Motions.TryGetValue(block, out var motion);
        var previous = motion?.Aim ?? mount.RestAim;
        long now = Environment.TickCount64;
        // Bound catch-up after a stall. Yaw and elevation both slew at 30 degrees per second.
        float travel = Math.Clamp(now - (motion?.Time ?? now - 16), 0, 50) * (.030f * Degree);
        float yawDelta = MathF.IEEERemainder(desired.Yaw - previous.Yaw, 2 * MathF.PI);
        float nextYaw = MathF.Abs(yawDelta) <= travel ? desired.Yaw
            : MathF.IEEERemainder(previous.Yaw + MathF.CopySign(travel, yawDelta), 2 * MathF.PI);
        float elevation = Math.Clamp(desired.Elevation, MinimumElevation, MaximumElevation);
        float elevationDelta = elevation - previous.Elevation;
        float nextElevation = MathF.Abs(elevationDelta) <= travel ? elevation
            : previous.Elevation + MathF.CopySign(travel, elevationDelta);
        var next = new Aim(nextYaw, nextElevation);
        var pose = MakePose(mount, next);
        Vector3I? obstruction = FindSwingObstruction(block, mount, pose);
        if (obstruction.HasValue)
        {
            next = previous;
            pose = MakePose(mount, next);
        }
        Motions.AddOrUpdate(block, new Motion(next, now));
        if (Colliders.TryGetValue(block, out var collider))
            collider.Move(pose);
        return new(next, pose, obstruction);
    }

    private static Vector3I? FindSwingObstruction(FunctionalBlockComponent block, Mount mount, Pose pose)
    {
        var blockTransform = block.Data.Get<RelativeTransform>();
        return FindIntersections(block, blockTransform * pose.Transform, mount == Tx ? TxSweep : RxSweep) ??
               FindIntersections(block, blockTransform * pose.Yoke, mount == Tx ? TxYoke : RxYoke);
    }

    private static Vector3I? FindIntersections(FunctionalBlockComponent block, RelativeTransform transform, BoundingBox[] slices)
    {
        var own = block.GetTransformedOccupiedCellGroup(0);
        foreach (var slice in slices)
        {
            var head = new OrientedBoundingBox(RelativeTransform.Transform(slice.Center, transform),
                (slice.Max - slice.Min) * .5f, transform.Orientation);
            var cells = CubeGridCoords.LocalToGrid(head.GetAABB());
            if (own.Min.X <= cells.Min.X && own.Min.Y <= cells.Min.Y && own.Min.Z <= cells.Min.Z &&
                own.Max.X >= cells.Max.X && own.Max.Y >= cells.Max.Y && own.Max.Z >= cells.Max.Z)
                continue;
            for (int x = cells.Min.X; x <= cells.Max.X; x++)
            for (int y = cells.Min.Y; y <= cells.Max.Y; y++)
            for (int z = cells.Min.Z; z <= cells.Max.Z; z++)
            {
                if (x >= own.Min.X && x <= own.Max.X && y >= own.Min.Y && y <= own.Max.Y &&
                    z >= own.Min.Z && z <= own.Max.Z) continue;
                var cell = new Vector3I(x, y, z);
                var occupant = block.Grid.GetBlock(cell);
                if (occupant is not null && !ReferenceEquals(occupant, block.Entity) &&
                    head.Intersects(CubeGridCoords.CellBounds(cell)))
                    return cell;
            }
        }
        return null;
    }

    private static string? AlignmentWait(string name, Mount mount, Endpoint? endpoint,
        WorldTransform world, Vector3D direction)
    {
        if (endpoint is not { } part) return null;
        if (part.ObstructingCell is { } cell)
            return $"{name} optical swing blocked by block at grid cell {cell}";
        if (Aligned(mount, part.Pose, world, direction)) return null;
        var requested = DirectionToAim(mount, WorldTransform.TransformDirectionInv(direction, world), part.Aim.Yaw);
        if (requested.Elevation < MinimumElevation || requested.Elevation > MaximumElevation)
            return $"{name} target outside elevation limits";
        return $"{name} optical head aligning";
    }

    private static Aim DirectionToAim(Mount mount, Vector3D direction, float fallbackYaw)
    {
        double horizontal = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        return new(horizontal < 1e-7 ? fallbackYaw :
            (float)Math.Atan2(mount.ForwardSign * direction.X, mount.ForwardSign * direction.Y),
            (float)Math.Atan2(-direction.Z, horizontal));
    }

    private static bool Aligned(Mount mount, Pose pose, WorldTransform world, Vector3D direction)
    {
        var local = WorldTransform.TransformDirectionInv(direction, world);
        var desired = DirectionToAim(mount, local, 0);
        const float epsilon = .001f * Degree;
        return desired.Elevation >= MinimumElevation - epsilon && desired.Elevation <= MaximumElevation + epsilon &&
               Vector3D.Dot(local, pose.Forward) >= Math.Cos(.12 * Degree);
    }

    private static Pose MakePose(Mount mount, Aim aim)
    {
        var yaw = Quaternion.CreateFromAxisAngle(Up, aim.Yaw);
        var pitch = Quaternion.CreateFromAxisAngle(Right, -mount.ForwardSign * (aim.Elevation - mount.Rest));
        var rotation = yaw * pitch;
        var forward = Vector3.Transform(mount.Forward, rotation);
        return new(new RelativeTransform(mount.Position, rotation), new RelativeTransform(mount.Position, yaw),
            mount.Position + mount.CentreOffset * forward, forward);
    }

    private static void VerifyMountAxes()
    {
        var world = new WorldTransform { Position = new Vector3D(30, 40, 50),
            Orientation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 2, 3)), 1.7f) };
        foreach (var (mount, aim) in new[] { (Tx, new Aim(2.84f, -.3f)), (Rx, new Aim(-2.2f, 1.4f)),
            (Tx, new Aim(0, MaximumElevation)), (Rx, new Aim(0, MinimumElevation)) })
        {
            var pose = MakePose(mount, aim);
            var worldDirection = WorldTransform.TransformDirection((Vector3D)pose.Forward, world);
            var local = WorldTransform.TransformDirectionInv(worldDirection, world);
            var recovered = DirectionToAim(mount, local, 0);
            if ((aim.Elevation < MaximumElevation && Math.Abs(recovered.Yaw - aim.Yaw) > 1e-5) ||
                Math.Abs(recovered.Elevation - aim.Elevation) > 1e-5 ||
                !Aligned(mount, pose, world, worldDirection))
                throw new InvalidOperationException("Laser mount transform failed its rotated-grid alignment check.");
        }
        float txHeight = 2.5f - Tx.Position.Z;
        float rxHeight = 1.25f - Rx.Position.Z;
        if (Math.Abs(txHeight - rxHeight) > 1e-6 ||
            Math.Abs(MakePose(Tx, new Aim(0, 0)).Centre.Z - 2.5f -
                     (MakePose(Rx, new Aim(MathF.PI, 0)).Centre.Z - 1.25f)) > 1e-5)
            throw new InvalidOperationException("Laser mount centres are not level at zero elevation.");
    }

    private static void AfterRenderInit(BlockRenderComponent __instance, CubeBlockComponent ____block,
        BlockModelRenderer? ____renderer, GridRenderComponent ____gridRender)
    {
        var mount = ____block.Definition.Guid == TxDefinition ? Tx : ____block.Definition.Guid == RxDefinition ? Rx : null;
        if (mount is not null && LoggedMounts.Add(mount)) LogMountPoints(mount == Tx ? "TX" : "RX", ____block.Definition);
        if (mount is not null && ____renderer is not null)
            Parts[__instance] = new(____block, ____renderer, ____gridRender, mount);
    }

    private static readonly HashSet<Mount> LoggedMounts = [];

    private static void LogMountPoints(string role, CubeBlockDefinition definition)
    {
        try
        {
            var parts = new List<string>();
            foreach (var pair in (IReadOnlyDictionary<Base6Directions.Direction, ListReader<MountPointsGroupData>>)definition.MountPointsGroupsPerDirection)
                foreach (var group in pair.Value)
                    parts.Add($"{pair.Key}: {group.GroupBoundingBox}");
            Log.Write($"Mount points {role}: {(parts.Count == 0 ? "NONE" : string.Join("; ", parts))}.");
        }
        catch (Exception e) { Log.Write($"Mount point log failed for {role}: {e.Message}"); }
    }

    private static void BeforeRenderDestroy(BlockRenderComponent __instance)
    {
        if (Parts.TryRemove(__instance, out var part))
        {
            if (part.Model.IsValid) part.Model.Dispose();
            if (part.Yoke.IsValid) part.Yoke.Dispose();
        }
    }

    internal static void Render(Scene scene, RenderContracts render)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        var tracking = snapshot is not null && Hooks.IsOpticsClient(scene, snapshot.Scene) ? snapshot.Poses : [];
        LensGlow.BeginFrame();
        foreach (var entry in Parts)
        {
            var part = entry.Value;
            if (!ReferenceEquals(part.Block.Entity.Scene, scene)) continue;
            if (part.Renderer.CurrentFullModelHandle != new ResourceHandle<Keen.VRage.Core.Model.ModelAsset>(part.Mount.Base) ||
                !part.Grid.RenderRootEntity.IsValid)
            {
                if (part.Model.IsValid) part.Model.Dispose();
                if (part.Yoke.IsValid) part.Yoke.Dispose();
                part.Model = default;
                part.Yoke = default;
                continue;
            }
            var light = StatusIndicators.Get(part.Block.Data.GetWorldTransform().Position);
            if (part.Light != light)
            {
                StatusIndicators.Apply(entry.Key, part.Mount.Base, light);
                part.Light = light;
            }
            var origin = part.Block.Data.GetWorldTransform().Position;
            var pose = FindPose(part.Mount, origin, tracking);
            var gridLocal = part.Block.Data.Get<RelativeTransform>();
            var color = part.Block.Color;
            bool recolor = !Nullable.Equals(color, part.Color);
            UpdateRenderPart(render, part.Grid.RenderRootEntity, part.Mount.Optics, gridLocal * pose.Transform,
                ref part.Model, ref part.Transform, color, recolor);
            UpdateRenderPart(render, part.Grid.RenderRootEntity, part.Mount.Yoke, gridLocal * pose.Yoke,
                ref part.Yoke, ref part.YokeTransform, color, recolor);
            part.Color = color;
            if (part.Mount == Tx && part.Model.IsValid)
                UpdateLensGlow(part, origin, pose);
            else if (part.Mount == Tx && LensGlow.Diagnostic)
                LensGlow.Diag("nomodel", "TX part present but optics ModelEntity is not valid");
        }
    }

    // TX charging visuals: lens material step plus a glow frame at the central lens (beam origin).
    private static void UpdateLensGlow(RenderPart part, Vector3D origin, Pose pose)
    {
        var id = StatusIndicators.IdAt(origin);
        float level = id == Guid.Empty ? 0f : LaserBeam.GlowLevel(id);
        int step = LensGlow.Step(level);
        if (LensGlow.Diagnostic)
            LensGlow.Diag("part", $"TX part origin={origin} endpointId={(id == Guid.Empty ? "NONE" : id.ToString("N"))} level={level:F2} step={step} pending={LaserBeam.CurrentPending.Count} links={LaserBeam.CurrentLinks.Count}");
        if (step != part.LensStep || !part.Model.Id.Equals(part.LensModel.Id))
        {
            LensGlow.Apply(part.Model, step);
            part.LensStep = step;
            part.LensModel = part.Model;
        }
        if (level < 0.05f)
            return;
        var world = part.Block.Data.GetWorldTransform();
        var rotation = pose.Transform.Orientation;
        var right = WorldTransform.TransformDirection((Vector3D)Vector3.Transform(Vector3.UnitX, rotation), world);
        var up = WorldTransform.TransformDirection((Vector3D)Vector3.Transform(-Up, rotation), world);
        var forward = WorldTransform.TransformDirection((Vector3D)pose.Forward, world);
        // Central lens surface centre = beam origin (pivot + CentreOffset along the barrel axis).
        LensGlow.Add(new LensGlow.Frame(WorldTransform.Transform(pose.Centre, world), forward, right, up, level));
    }

    private static Pose FindPose(Mount mount, Vector3D origin, List<RenderPose> tracking)
    {
        foreach (var item in tracking)
        {
            if (mount == item.Mount && (origin - item.Origin).LengthSquared() < .0001)
                return item.Pose;
        }
        return MakePose(mount, mount.RestAim);
    }

    private static void UpdateRenderPart(RenderContracts render, RootEntity root, Guid asset,
        RelativeTransform transform, ref ModelEntity model, ref RelativeTransform? last, ColorHSV? color, bool recolor)
    {
        if (!model.IsValid)
        {
            model = render.CreateModelEntity("Laser power mount", new ResourceHandle(asset), transform,
                root, RenderFlags.Visible | RenderFlags.IsBlockGrid);
            last = transform;
            recolor = color.HasValue;
        }
        else if (last is not { } previous || !transform.Equals(previous))
        {
            model.UpdateTransform(transform);
            last = transform;
        }
        if (recolor)
            model.SetEntityCustomData<ColoringCustomData>(color is { } hsv
                ? new ColoringCustomData { PrimaryColoringHSV = hsv } : null);
    }
}
#endif
