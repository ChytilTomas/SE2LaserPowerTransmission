#if WIRELESS_LINK
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Keen.Game2.Client.GameSystems.BlockPlacement.BlockPlacer;
using Keen.Game2.Client.GameSystems.Render;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.GameSystems.BlockPlacement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Builders;
using Keen.VRage.DCS.ObjectBuilders;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Physics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Colliders.BreakableCollider;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Game.Systems;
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

internal static partial class OpticalTracking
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
        new("2872dd1b-bdc9-5f96-9f7c-d78c5f54c61d"), new(0, 0, -2.70f), 1.964f, 1, 0,
        new("a75f0a8c-4a83-52ea-844e-92ca3a873423"), new("1f06af6f-6367-57e5-83e9-8a5f11b9f9e8"),
        new("c0e4fc82-f8f9-5e51-8d62-697d878e051c"), new("328d2826-c457-50d4-896c-dd5c3a85c5d1"));
    private static readonly Mount Rx = new(
        new("dc09351e-a09a-4498-86b4-7acb4b1f307e"), new("75cf95d3-bc7c-46c8-a422-34379e23ee31"),
        new("e5c20cee-670b-5242-9dd4-f536a904fd23"), new(0, 0, -3.95f), .42f - .362f, -1, MathF.PI / 2 - .27f,
        new("e3a0d078-a706-52df-8387-e4a093e4637d"), new("acdf47ca-7f4a-5b17-845b-b203ac80fce1"),
        new("998ed1a5-b3cd-5c76-93a0-cb53a91e7d70"), new("5c0835d8-f036-5102-8463-16efe9e84b5c"));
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
        new(new(-1.742f,-2.212f,-0.220f), new(1.742f,-1.348f,0.362f)),
        new(new(-2.082f,-1.352f,-0.414f), new(2.082f,-0.647f,0.670f)),
        new(new(-2.462f,-0.653f,-0.774f), new(2.462f,0.653f,0.793f)),
        new(new(-1.996f,0.648f,-0.968f), new(1.996f,1.352f,0.500f)),
        new(new(-1.516f,1.348f,-1.115f), new(1.516f,1.961f,-0.034f)),
    ];
    // The TX C-arm: left arm with its bearing, right bearing, carriage, neck. mod/gimbal/check_colliders.py checks both
    // TX lists against the exported meshes.
    private static readonly BoundingBox[] TxYoke =
    [
        new(new(-1.98f,-.51f,-1.33f),new(-.82f,.51f,1.10f)),
        new(new(1.08f,-.45f,-.37f),new(1.83f,.45f,1.10f)),
        new(new(-1.53f,-.55f,1.00f),new(1.53f,.55f,2.05f)),
        new(new(-1.03f,-1.03f,2.00f),new(1.03f,1.03f,3.27f)),
    ];
    // The RX C-arm: the long left horn in three steps, both lower quarters, right bearing and short horn, carriage with the
    // turntable. mod/collector/check_colliders.py --fit measures both RX lists on the exported meshes and checks them.
    private static readonly BoundingBox[] RxYoke =
    [
        new(new(-2.245f,-.15f,-2.00f),new(-1.32f,.15f,-1.00f)),
        new(new(-2.745f,-.395f,-1.00f),new(-2.065f,.395f,.60f)),
        new(new(-2.475f,-.24f,.60f),new(-1.54f,.24f,1.70f)),
        new(new(2.21f,-.30f,-.37f),new(2.585f,.30f,.60f)),
        new(new(1.54f,-.24f,.60f),new(2.41f,.24f,1.70f)),
        new(new(-1.975f,-.25f,1.70f),new(1.94f,.25f,2.00f)),
        new(new(-1.69f,-1.00f,2.00f),new(1.67f,1.00f,3.27f)),
    ];

    private sealed record Mount(Guid Optics, Guid Yoke, Guid Base, Vector3 Pivot, float CentreOffset,
        int ForwardSign, float Rest, Guid OpticsDamaged, Guid YokeDamaged, Guid Fractured, Guid BaseDamaged)
    {
        internal readonly Guid[] Models = [Base, Fractured, BaseDamaged];
        internal Aim RestAim => new(0, Rest);
        internal Vector3 Position => Pivot + BlockOffset;
        internal Vector3 Forward => new(0, ForwardSign * MathF.Cos(Rest), -MathF.Sin(Rest));
    }

    internal readonly record struct Aim(float Yaw, float Elevation);
    private readonly record struct Pose(RelativeTransform Transform, RelativeTransform Yoke, Vector3 Centre, Vector3 Forward);
    private readonly record struct Endpoint(Aim Aim, Pose Pose, Vector3I? ObstructingCell);
    private const float DegreesPerMs = .030f;
    // Left: seconds until the head arrives, 0 while it stands or only creeps after a drifting partner.
    private sealed record Motion(Aim Aim, long Time, float Left = 0);
    private sealed record RenderPose(Mount Mount, Vector3D Origin, Pose Pose, Guid Id, float Left);
    internal readonly record struct Head(Guid Id, bool Transmitter, Vector3D Position, float Left);
    private sealed record RenderSnapshot(Scene Scene, List<RenderPose> Poses);
    private static readonly ConditionalWeakTable<FunctionalBlockComponent, Motion> Motions = new();
    private static RenderSnapshot? _snapshot;
    // The pieces of the fractured and damaged models (mod/pieces.py). The TX has one head piece less; a name a model lacks has no effect.
    internal static readonly string[] BasePieces = PieceNames(1, 10, "");
    private static readonly string[] ArmPieces = PieceNames(11, 2, "_Arm"), HeadPieces = PieceNames(13, 3, "_Head");
    private static string[] PieceNames(int first, int count, string part) => [.. Enumerable.Range(first, count).Select(i => $"Fracture_{i:00}{part}")];
    private static readonly ConcurrentDictionary<CubeBlockComponent, AnimatedCollider> Colliders = new(ReferenceEqualityComparer.Instance);
    private static readonly ConcurrentDictionary<Guid, byte> MissingColliders = new();

    // Grid physics owns the block mapping. Use the same animated compound layout as a stock piston.
    private sealed class AnimatedCollider
    {
        internal readonly Mount Mount;
        internal bool LoggedMove;
        internal readonly ICompoundCollider Compound;
        private readonly (IPhysicsCollider Body, IPhysicsCollider Yoke, IPhysicsCollider Head) _whole;
        private IPhysicsCollider _yoke;
        private IPhysicsCollider _head;
        private FractureId[] _lost = [];
        private bool _broken;
        private readonly List<IPhysicsCollider> _remains = [];
        private readonly uint[] _indices = new uint[3];     // base, arm, head
        private Pose _pose;
        private Pose _aimed;

        internal AnimatedCollider(IPhysicsColliders physics, Mount mount, IPhysicsCollider body,
            IPhysicsCollider yoke, IPhysicsCollider head, Pose pose)
        {
            Mount = mount;
            _whole = (body, yoke, head);
            _yoke = yoke;
            _head = head;
            Compound = (ICompoundCollider)physics.AllocateCollider(new DynamicCompoundColliderArgs(3, animated: true));
            Compound.AddSubColliderList([new(body), Instance(yoke, pose.Yoke), Instance(head, pose.Transform)], _indices);
            // The solid bases are smaller than their blocks. The mass stays spread over the full block (TX 5 m cube, RX half
            // as high) as released, so the balance of existing ships does not change.
            using var full = physics.AllocateBox(new BoxColliderArgs(BlockOffset, new Vector3(2.5f, 2.5f, mount == Tx ? 2.5f : 1.25f)));
            physics.SetScaledMassProperties(full);
            if (full.TryGetMassProperties(out var mass))
                Compound.SetMassProperties(in mass);
            _pose = _aimed = pose;
        }

        /// <summary>
        /// Follows the pieces the block has lost. It works without some of its plinth: then only the base shrinks and the arm and head stay whole
        /// and aim. Without a critical piece it is broken: the model shows what is left of the parked arm and head, and the same pieces stay solid.
        /// </summary>
        internal void Break(IRootBreakableCollider pieces, FractureId[] lost, bool broken)
        {
            if (lost.AsSpan().SequenceEqual(_lost) || lost.Length == pieces.Fractures.Length)
                return;
            var old = _remains.ToArray();
            _remains.Clear();
            _lost = lost;
            _broken = broken;
            var body = lost.Length == 0 ? _whole.Body : Remains(pieces, BasePieces);
            (_yoke, _head, _pose) = (_whole.Yoke, _whole.Head, _aimed);
            if (_broken)      // the shapes of the pieces stand in the space of the block, already parked
                (_yoke, _head, _pose) = (Remains(pieces, ArmPieces), Remains(pieces, HeadPieces),
                    _pose with { Yoke = RelativeTransform.Identity, Transform = RelativeTransform.Identity });
            Compound.UpdateSubColliderList(_indices, [new(body), Instance(_yoke, _pose.Yoke), Instance(_head, _pose.Transform)]);
            foreach (var shape in old) shape.Dispose();
        }

        // The compound needs all three parts: one that is gone completely repeats a piece that is still there.
        private IPhysicsCollider Remains(IRootBreakableCollider shape, string[] pieces)
        {
            var left = shape.Fractures.ToArray().Select(f => f.Id).Where(id => !_lost.Contains(id)).ToArray();
            var own = left.Where(id => pieces.Contains(id.Id.ToString())).ToArray();
            using Keen.VRage.Library.Memory.Buffer<IPhysicsCollider> parts = default;
            foreach (var id in own.Length > 0 ? own : left[..1])
                parts.Add(shape.MakePiece([id]));
            var group = Keen.Game2.Simulation.GameSystems.Models.ColliderLoadingHelpers.GroupColliders(parts);
            foreach (var part in parts.Data) part.Dispose();
            _remains.Add(group);
            return group;
        }

        internal void Dispose()
        {
            Compound.Dispose();
            foreach (var shape in _remains) shape.Dispose();
        }

        internal bool IsMovingPart(SubColliderKey key)
        {
            var index = Compound.GetLocalColliderIndex(key);
            return index == _indices[1] || index == _indices[2];
        }

        /// <summary>The first point of the arm or head on a line, in block space like the line.</summary>
        internal (ColliderSweepQueryHit Hit, string Part)? CastMoving(Line line)
        {
            var pose = _pose;
            (ColliderSweepQueryHit Hit, string Part)? first = null;
            foreach (var (collider, transform, part) in new[] { (_yoke, pose.Yoke, "arm"), (_head, pose.Transform, "head") })
            {
                using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderSweepQueryHit>("LaserMovingPart");
                var from = RelativeTransform.TransformInv(line.From, transform);
                collider.CastRay(hits, new RayCastArgs { Position = from, Direction = RelativeTransform.TransformInv(line.To, transform) - from },
                    Quaternion.Identity, CollisionPreset.Closest);
                if (hits.Count == 0 || first is { } other && other.Hit.Fraction <= hits[0].Fraction) continue;
                var hit = hits[0];
                hit.Position = RelativeTransform.Transform((Vector3)hit.Position, transform);
                hit.Normal = RelativeTransform.TransformDirection(hit.Normal, transform);
                first = (hit, part);
            }
            return first;
        }

        internal (float Distance, string Part)? NearestMoving(Vector3 point, float within)
        {
            var pose = _pose;
            (float Distance, string Part)? nearest = null;
            foreach (var (collider, transform, part) in new[] { (_yoke, pose.Yoke, "arm"), (_head, pose.Transform, "head") })
            {
                using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderNearestQueryHit>("LaserMovingPart");
                collider.QueryPoint(hits, new PointQueryArgs { Position = RelativeTransform.TransformInv(point, transform), MaxDistance = within },
                    Quaternion.Identity, CollisionPreset.Closest);
                if (hits.Count > 0 && (nearest is not { } other || hits[0].SeparatingDistance < other.Distance))
                    nearest = (MathF.Max(0, (float)hits[0].SeparatingDistance), part);
            }
            return nearest;
        }

        internal void Move(Pose pose)
        {
            _aimed = pose;
            if (_pose == pose || _broken)      // a broken block does not turn
                return;
            Compound.UpdateSubColliderList(_indices.AsSpan(1), [Instance(_yoke, pose.Yoke), Instance(_head, pose.Transform)]);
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
        internal bool Damaged;
        internal bool ParkedHidden;
        internal RelativeTransform? Transform;
        internal RelativeTransform? YokeTransform;
        internal ColorHSV? Color;
        internal LightState? Light;
        internal readonly Dictionary<Keen.Game2.Client.GameSystems.Decals.DecalInstance, Mark> Marks = [];
        internal bool MarksParked;
        internal Keen.VRage.Game.Components.Fractures.IFractureSpawner? Watched;
        internal void PieceSpawned(HashSet<FractureId> pieces, Entity flying) => MarksFollowPiece(this, pieces, flying);
        internal void Forget(Entity tracker, Keen.Game2.Client.GameSystems.Decals.DecalInstance mark) => ForgetMark(this, tracker, mark);
    }
    private static readonly ConcurrentDictionary<BlockRenderComponent, RenderPart> Parts = new();
    // Mesh parts of the arm and head inside the fractured and damaged models, "<group>-<material>" (mod/far_models.py). A name a model lacks has no effect.
    private static readonly StringId[] ParkedParts =
    [
        .. from name in ArmPieces.Concat(HeadPieces)
           from material in new[]
           {
               "LaserPowerTXMetal", "LaserPowerRXMetal", "LaserPowerTXMetalB", "LaserPowerRXMetalB", "LaserPowerTXFar", "LaserPowerRXFar", "KitGunmetal", "KitSteel", "PaintedMetalDarker", "PaintedMetalColorable", "LaserPowerPaint", "LaserPowerPaintDark", "LaserPowerLetters", "PaintedMetalGrey", "PaintedMetalYellow", "MetalDull", "BrushedMetal", "Chrome", "Rubber",
               "EmissiveOff", "LaserPowerCyanLens", "LaserPowerTXGlass", "AtlasDecal_Stickers02", "FracturedMaterial01",
           }
           select StringId.Get($"{name}-{material}"),
    ];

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
        // Projectile damage walks the grid by cell; the dish and yoke lie outside the block's cells, so the hit is
        // only attributed to the block when its provider reports the sub-collider as a subpart (as the piston does).
        feature.Postfix(typeof(BreakableBlockComponent), nameof(BreakableBlockComponent.IsSubpart),
            typeof(OpticalTracking), nameof(AfterIsSubpart), args: [typeof(SubColliderKey)]);
        // Placement and projection previews show only the base model plus the client prefab's subparts; ours are
        // rendered at runtime, so add them to the preview at the parking pose. Built blocks are unaffected.
        feature.NeedField(typeof(PreviewHostComponent), "_definition");
        feature.Postfix(typeof(PreviewHostComponent), "CollectBlockRenderState", typeof(OpticalTracking),
            nameof(AfterCollectBlockRenderState), args: [typeof(EntityObjectBuilder)]);
        feature.Postfix(typeof(CubeBlockComponent), "Destroy", typeof(OpticalTracking), nameof(AfterBlockDestroy), args: []);
        // A block in the hand gets its colour from the palette before the preview is loaded, and once more when it starts a new grid.
        feature.Prefix(typeof(BlockPlacerEntityComponent), "LoadBundleToPreview", typeof(OpticalTracking), nameof(BeforeLoadPreview));
        feature.Postfix(typeof(BlockPlacerEntityComponent), "ApplyColor", typeof(OpticalTracking), nameof(AfterApplyColor));
    }

    // The game starts every new block in the first grey of the palette; these blocks start in its white. Any other colour the player picked stays.
    private static readonly ColorHSV PaletteGrey = new(0, 0, .45f, 1), PaletteWhite = new(0, 0, .85f, 1);

    private static void BeforeLoadPreview(BlockPlacerEntityComponent __instance, BlockPlacerEntityBundle bundle)
    {
        if (!__instance.IsPasteMode) StartWhite(bundle.Bundle);      // copies keep their colours
    }

    private static void AfterApplyColor(EntityBundle bundle) => StartWhite(bundle);

    private static void StartWhite(EntityBundle bundle)
    {
        for (int i = bundle.Roots; i < bundle.Builders.Count; i++)
        {
            var block = bundle.Builders[i];
            if (!block.Has<CubeBlockComponent>()) continue;
            var definition = block.Definition<CubeBlockComponent, CubeBlockDefinition>().Guid;
            if (definition != TxDefinition && definition != RxDefinition) continue;
            var cube = block.OB<CubeBlockComponent, CubeBlockObjectBuilder>();
            if (cube.Color == PaletteGrey) cube.Color = PaletteWhite;
        }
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
            if (__instance.UseBuildStages && !ShowsComplete(block.Definition<CubeBlockComponent, CubeBlockDefinition>(), cube.BuildProgress)) return;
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
        if (block.TryGet<CubeBlockComponent>() is { } endpoint && GetCompound(block, endpoint) is { } compound)
            __result = compound;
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
            if (GetCompound(component.Entity, component) is not { } compound)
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
            if (block.TryGet<BreakableBlockComponent>() is { DefaultCollider: { } pieces } breakable)
                collider.Break(pieces, [.. breakable.EnumerateDestroyedFractures()], breakable.IsBroken());
            return collider.Compound;
        }
    }
    private static void AfterCurrentCollider(Entity block, ref IPhysicsCollider? __result)
    {
        if (block.TryGet<CubeBlockComponent>() is { } endpoint && Colliders.TryGetValue(endpoint, out var collider))
            __result = collider.Compound;
    }

    private static void AfterSolidHit(Entity hitEntity, in SweepQueryHit hit, ref bool __result)
    {
        if (__result || hitEntity.TryGet<GridPhysicsComponent>() is not { } grid ||
            grid.TryGetEntityFromSubCollider(hit.SubCollider) is not { } entity ||
            entity.TryGet<CubeBlockComponent>() is not { } endpoint ||
            !Colliders.TryGetValue(endpoint, out var collider))
            return;
        if (grid.TryGetBlockSubColliderKey(hit.SubCollider) is { } localKey)
            __result = collider.IsMovingPart(localKey);
    }

    private static void AfterIsSubpart(BreakableBlockComponent __instance, SubColliderKey key, ref bool __result)
    {
        if (!__result && __instance.Entity.TryGet<CubeBlockComponent>() is { } endpoint &&
            Colliders.TryGetValue(endpoint, out var collider) && collider.IsMovingPart(key))
        {
            __result = true;
            if (_walking) LogHit("projectile damage", collider.Mount, "outside the block's cells");
        }
    }

    private static void AfterBlockDestroy(CubeBlockComponent __instance)
    {
        if (Colliders.TryRemove(__instance, out var collider))
            collider.Dispose();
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
            // Step does not run while a link waits for something else: the head stands then.
            // A block that is switched off or without power parks silently.
            float left = block is { Functional: true, Enabled: true, Supplied: true } && Motions.TryGetValue(block, out var motion) && Environment.TickCount64 - motion.Time < 100 ? motion.Left : 0;
            poses.Add(new RenderPose(mount, world.Position, pose, WirelessPairing.Id(block), left));
        }
        Volatile.Write(ref _snapshot, new RenderSnapshot(scene, poses));
    }

    /// <summary>The heads of the published server scene for the drive sounds.</summary>
    internal static Head[] Heads(Scene clientScene, out Scene? serverScene)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        serverScene = snapshot?.Scene;
        return snapshot is null || !Hooks.IsOpticsClient(clientScene, snapshot.Scene) ? []
            : [.. snapshot.Poses.Select(item => new Head(item.Id, item.Mount == Tx, item.Origin, item.Left))];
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
        float travel = Math.Clamp(now - (motion?.Time ?? now - 16), 0, 50) * (DegreesPerMs * Degree);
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
        float turned = MathF.Max(MathF.Abs(MathF.IEEERemainder(next.Yaw - previous.Yaw, 2 * MathF.PI)), MathF.Abs(next.Elevation - previous.Elevation));
        float left = travel <= 0 ? motion?.Left ?? 0   // two ticks within one clock step
            : turned <= travel / 6 ? 0
            : MathF.Max(0, MathF.Max(MathF.Abs(yawDelta), MathF.Abs(elevationDelta)) - turned) / (1000 * DegreesPerMs * Degree);
        Motions.AddOrUpdate(block, new Motion(next, now, left));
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
            RemoveMarks(part);
            if (part.Model.IsValid) part.Model.Dispose();
            if (part.Yoke.IsValid) part.Yoke.Dispose();
        }
    }

    internal static void Render(Scene scene, RenderContracts render)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        var tracking = snapshot is not null && Hooks.IsOpticsClient(scene, snapshot.Scene) ? snapshot.Poses : [];
        foreach (var entry in Parts)
        {
            var part = entry.Value;
            if (!ReferenceEquals(part.Block.Entity.Scene, scene)) continue;
            // A damaged block shows its fractured model. While it is complete and still works, the arm and head keep aiming and the
            // parked copies inside that model stay hidden; under construction and once broken the model shows them itself.
            var full = part.Renderer.CurrentFullModelHandle;
            bool aiming = part.Grid.RenderRootEntity.IsValid && ShowsComplete(part.Block.Definition, part.Block.BuildProgress) &&
                (full == new ResourceHandle<ModelAsset>(part.Mount.Base) || full == new ResourceHandle<ModelAsset>(part.Mount.Fractured)) &&
                part.Block.Entity.TryGet<BreakableBlockComponent>()?.IsBroken() != true;
            if (aiming != part.ParkedHidden)
            {
                part.Renderer.SetMeshPartsVisibility(ParkedParts, !aiming);
                part.ParkedHidden = aiming;
            }
            if (aiming && part.MarksParked) RemoveMarks(part);
            if (!aiming)
            {
                if (part.Light is not null) StatusIndicators.Apply(entry.Key, part.Mount.Models, LightState.Off);
                part.Light = null;
                ParkMarks(part);
                if (part.Model.IsValid) part.Model.Dispose();
                if (part.Yoke.IsValid) part.Yoke.Dispose();
                part.Model = default;
                part.Yoke = default;
                continue;
            }
            var light = StatusIndicators.Get(part.Block.Data.GetWorldTransform().Position);
            bool relight = part.Light != light;
            if (relight)
            {
                StatusIndicators.Apply(entry.Key, part.Mount.Models, light);
                part.Light = light;
            }
            var origin = part.Block.Data.GetWorldTransform().Position;
            // The moving parts are plugin-rendered, so they follow the block's damage state themselves.
            // The models are swapped in place: impact marks hang on them and would be lost with the entity.
            var damaged = part.Renderer.DamagedRenderModel.IsValid;
            bool swap = damaged != part.Damaged;
            if (swap && damaged) LogHit("damaged model shown on", part.Mount, "arm and head");
            part.Damaged = damaged;
            var pose = FindPose(part.Mount, origin, tracking);
            var gridLocal = part.Block.Data.Get<RelativeTransform>();
            var color = part.Block.Color;
            bool recolor = !Nullable.Equals(color, part.Color);
            UpdateRenderPart(render, part.Grid.RenderRootEntity, damaged ? part.Mount.OpticsDamaged : part.Mount.Optics, gridLocal * pose.Transform,
                ref part.Model, ref part.Transform, color, recolor, light, relight, swap);
            UpdateRenderPart(render, part.Grid.RenderRootEntity, damaged ? part.Mount.YokeDamaged : part.Mount.Yoke, gridLocal * pose.Yoke,
                ref part.Yoke, ref part.YokeTransform, color, recolor, light, relight, swap);
            part.Color = color;
        }
    }

    /// <summary>The game shows the complete base model, which has no arm and head, from 100 % down to the least progress at which the block works.</summary>
    private static bool ShowsComplete(CubeBlockDefinition block, float buildProgress) =>
        BlockModelComponentDefinition.RemapBlockBuildProgressToModelStageProgress(block, buildProgress) >= 1;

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
        RelativeTransform transform, ref ModelEntity model, ref RelativeTransform? last, ColorHSV? color, bool recolor,
        LightState light, bool relight, bool swap)
    {
        if (swap && model.IsValid)
        {
            model.UpdateModel(new ResourceHandle(asset));
            recolor = relight = true;
        }
        if (!model.IsValid)
        {
            model = render.CreateModelEntity("Laser power mount", new ResourceHandle(asset), transform,
                root, RenderFlags.Visible | RenderFlags.IsBlockGrid);
            last = transform;
            recolor = color.HasValue;
            relight = true;
        }
        else if (last is not { } previous || !transform.Equals(previous))
        {
            model.UpdateTransform(transform);
            last = transform;
        }
        if (recolor)
            model.SetEntityCustomData<ColoringCustomData>(color is { } hsv
                ? new ColoringCustomData { PrimaryColoringHSV = hsv } : null);
        // The accent lights on the moving parts follow the block's status light.
        if (relight)
            StatusIndicators.Apply(model, light);
    }
}
#endif
