#if WIRELESS_LINK
using System.Reflection;
using Keen.Game2.Client.GameSystems.Decals;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Effects;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.Game2.Client.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.GameSystems.Decals;
using Keen.Game2.Simulation.GameSystems.ProjectileSystems;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Damage;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Physics;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Game.Components.Fractures;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Colliders.BreakableCollider;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

/// <summary>
/// Damage and impact marks on the arm and head. The game finds both through a block's cells and its child entities; these parts are
/// drawn and moved by the plugin and are neither, so their hits are routed here. The pattern is the stock piston's.
/// </summary>
internal static partial class OpticalTracking
{
    private delegate Buffer<DecalInstanceParameters> ResolveDecals(BlockDecalReceiverComponentBase receiver, BaseDecalDefinition decal, MaterialDefinition? material);
    private delegate void PlaceDecal(BlockDecalReceiverComponent receiver, DecalInstanceParameters decal, DecalPlacementParameters relativeToParent,
        DecalPlacementParameters relativeToEntity, DecalParentMethod parent, bool assignFractures, float offset);
    private static ResolveDecals? _resolveDecals;
    private static PlaceDecal? _placeDecal;
    // The stock piston's limit for moving parts; a deeper box would also mark the part behind.
    private const float MarkDepth = .15f;
    // The visible surface lies up to this far in front of the solid shape that stopped the projectile.
    private const float SurfaceSearch = .5f;
    [ThreadStatic] private static bool _walking;
    [ThreadStatic] private static List<DecalInstance>? _marking;
    private static readonly HashSet<string> LoggedHits = [];

    internal static void DeclareHits(Feature feature)
    {
        Log.Write($"Moving part check: build {typeof(OpticalTracking).Module.ModuleVersionId}.");
        _resolveDecals = (feature.NeedMethod(typeof(BlockDecalReceiverComponentBase), "ResolveDecalInstances",
            [typeof(BaseDecalDefinition), typeof(MaterialDefinition)]) as MethodInfo)?.CreateDelegate<ResolveDecals>();
        _placeDecal = (feature.NeedMethod(typeof(BlockDecalReceiverComponent), "CreateDecal") as MethodInfo)?.CreateDelegate<PlaceDecal>();
        feature.Prefix(typeof(GridProjectileWalk), nameof(GridProjectileWalk.TryGetNextBlock), typeof(OpticalTracking), nameof(BeforeProjectileStep));
        feature.Postfix(typeof(GridProjectileWalk), nameof(GridProjectileWalk.TryGetNextBlock), typeof(OpticalTracking), nameof(AfterProjectileStep));
        feature.Postfix(typeof(BlockPhysicsUtils), nameof(BlockPhysicsUtils.RaycastBlockPrecisely), typeof(OpticalTracking), nameof(AfterPreciseRaycast));
        feature.Postfix(typeof(GridHitReceiverComponent), nameof(GridHitReceiverComponent.ReceiveExplosionHit), typeof(OpticalTracking), nameof(AfterExplosion));
        feature.Prefix(typeof(BlockDecalReceiverComponent), nameof(BlockDecalReceiverComponent.OnDecalRequested), typeof(OpticalTracking), nameof(BeforeDecal));
        feature.Postfix(typeof(BlockDecalReceiverComponent), "TrackInstanceByBlockIntegrity", typeof(OpticalTracking), nameof(AfterMarkTracked));
        feature.Prefix(typeof(GridDecalReceiverComponent), "OnExplosionHit", typeof(OpticalTracking), nameof(BeforeExplosionDecal));
    }

    /// <summary>One line per kind of hit and part: the evidence that the game reached this code (see the asset skill's moving-parts gate).</summary>
    private static void LogHit(string kind, Mount mount, string part)
    {
        lock (LoggedHits)
            if (!LoggedHits.Add($"{kind}{mount.Base}{part}")) return;
        Log.Write($"Moving part check: {kind} {(mount == Tx ? "TX" : "RX")} {part}.");
    }

    private static void BeforeProjectileStep() => _walking = true;
    private static void AfterProjectileStep() => _walking = false;

    // A projectile that enters an arm or head inside the block's own cells is tested against the base mesh only and would pass through.
    // Limited to the projectile walk: the other callers read the hit as one on the base model.
    private static void AfterPreciseRaycast(Entity block, Line blockLocalRay, ref ColliderSweepQueryHit? __result)
    {
        if (!_walking || block.TryGet<CubeBlockComponent>() is not { } endpoint || !Colliders.TryGetValue(endpoint, out var collider) ||
            collider.CastMoving(blockLocalRay) is not { } moving || __result is { } own && own.Fraction <= moving.Hit.Fraction)
            return;
        __result = moving.Hit;
        LogHit("projectile damage", collider.Mount, moving.Part);
    }

    // Explosions reach a block through its cells. Arm and head stand mostly outside them: damage the block by the distance to those parts.
    private static void AfterExplosion(ExplosionHit explosion, CubeGridComponent ____grid, GridDamageReceiverComponent ____damageReceiver,
        GridHitReceiverDefinition ____definition)
    {
        var sphere = new BoundingSphereD(explosion.Center, explosion.Radius);
        foreach (var (endpoint, collider) in Colliders)
        {
            if (!ReferenceEquals(endpoint.Grid, ____grid) || endpoint.IsDestroyed)
                continue;
            var grid = ____grid.Data.GetWorldTransform();
            bool reached = false;      // by the game itself
            foreach (var cells in endpoint.GetTransformedOccupiedCellGroups())
                reached |= sphere.Contains(CubeGridCoords.GridToWorld(cells, grid)) != ContainmentType.Disjoint;
            var centre = (Vector3)WorldTransform.TransformInv(explosion.Center, endpoint.Data.GetWorldTransform());
            if (reached || collider.NearestMoving(centre, explosion.Radius) is not { } near)
                continue;
            float damage = endpoint.Definition.GetReceivedExplosionDamage(explosion.GetDamageFromDamageType(____definition.ReceivedDamageType, null) *
                explosion.GetAttenuationAtDistance(near.Distance));
            if (damage <= 0) continue;
            ____damageReceiver.DealDamage(endpoint, damage);
            LogHit("explosion damage", collider.Mount, near.Part);
        }
    }

    private static bool BeforeDecal(BlockDecalReceiverComponent __instance, BaseDecalDefinition decal, DecalPlacementParameters placementParameters,
        ref ResourceHandle<ModelAsset>? ____modelAsset)
    {
        if (AimingPart(__instance.Entity) is not { } part)
        {
            if (__instance.Entity.TryGet<CubeBlockComponent>() is { } block && GetMount(block) is { } parked)
                ____modelAsset = new ResourceHandle<ModelAsset>(parked.Fractured);
            return true;
        }
        // The game looks for the surface on the fractured model, whose parked arm and head are hidden while the real ones aim.
        ____modelAsset = new ResourceHandle<ModelAsset>(part.Mount.Base);
        return !TryMark(__instance, part, decal, placementParameters);
    }

    private static bool BeforeExplosionDecal(GridExplosionHitInfo explosion, GridDecalReceiverComponent __instance, GridPhysicsComponent ____gridPhysics)
    {
        if (explosion.ExplosionDefinition.ExplosionDecal is not { } decal || explosion.BlocksAffected == 0)
            return true;
        var grid = __instance.Entity.Data.GetWorldTransform();
        var centre = (Vector3)WorldTransform.TransformInv(explosion.Position, grid);
        var direction = explosion.ExplosionNormal is { } normal ? (Vector3)WorldTransform.TransformDirectionInv(normal, grid) : Vector3.Zero;
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderNearestQueryHit>("LaserExplosionDecal");
        ((IPhysicsColliderProvider)____gridPhysics).Collider.QueryPoint(hits, new PointQueryArgs { Position = centre + direction, MaxDistance = explosion.Radius },
            Quaternion.Identity, CollisionPreset.Closest);
        if (hits.Count == 0 || ____gridPhysics.TryGetEntityFromSubCollider(hits[0].SubCollider) is not { } block ||
            AimingPart(block) is not { } part || block.TryGet<BlockDecalReceiverComponent>() is not { } receiver)
            return true;
        var position = (Vector3)hits[0].Position;
        float left = explosion.Radius * explosion.Radius - (centre - position).LengthSquared();
        var surface = explosion.ExplosionNormal.HasValue ? direction : hits[0].SeparatingNormal;
        if (left <= 0 || surface.LengthSquared() < .5f)
            return true;
        var placement = new DecalPlacementParameters(position, surface, -surface).InvTransformBy(block.Data.Get<RelativeTransform>());
        return !TryMark(receiver, part, decal, placement, MathF.Sqrt(left));
    }

    private static void AfterMarkTracked(DecalInstance instance) => _marking?.Add(instance);

    /// <summary>
    /// Call before the arm and head models are disposed. A mark does not notice that its model is gone, and IDecals.DestroyDecalImmediately
    /// takes it off only after the simulation step, when the model no longer exists; the game's own clean-up does it at once.
    /// </summary>
    private static void RemoveMarks(RenderPart part)
    {
        DecalInstance[] marks;
        lock (part.Marks) marks = [.. part.Marks.Keys];
        part.MarksParked = false;
        foreach (var mark in marks)
        {
            var tracker = Entity.FromDataEntity(new DEntityContext(part.Block.Entity.Scene, mark.DecalTracker));
            tracker.Get<DecalTrackerComponent>().CleanUpDecal(tracker.Data.Get<DecalTrackerComponent.DecalTrackerData>(), tracker.DEntity);
        }
        Watch(part, false);
    }

    /// <summary>A mark on the arm or head: where it lies on the part, and the piece of the broken model that has this spot.</summary>
    private readonly record struct Mark(bool OnHead, RelativeTransform Local, FractureId? Piece);

    private static RelativeTransform InParkedBlock(Mount mount, Mark mark)
    {
        var parked = MakePose(mount, mount.RestAim);
        return (mark.OnHead ? parked.Transform : parked.Yoke) * mark.Local;
    }

    /// <summary>
    /// Call before the arm and head models are disposed because the block broke. The broken model shows both parked: their marks move there and
    /// hang on the grid, until the piece under them flies off or the block works again.
    /// </summary>
    private static void ParkMarks(RenderPart part)
    {
        if (part.MarksParked) return;
        if (!part.Grid.RenderRootEntity.IsValid) { RemoveMarks(part); return; }
        part.MarksParked = true;
        KeyValuePair<DecalInstance, Mark>[] marks;
        lock (part.Marks) marks = [.. part.Marks];
        var entity = part.Block.Entity;
        foreach (var (mark, spot) in marks)
        {
            entity.GetSession<IDecals>().ChangeDecalParent(mark, entity, part.Grid.RenderRootEntity);
            mark.UpdateTransform(part.Block.Data.Get<RelativeTransform>() * InParkedBlock(part.Mount, spot));
        }
        if (marks.Length > 0) LogHit("marks moved to the broken model on", part.Mount, "arm and head");
    }

    // The game moves the marks of the base to a flying piece in the same way (FracturedEntityDecalStorage). The piece starts at the block's place.
    private static void MarksFollowPiece(RenderPart part, HashSet<FractureId> pieces, Entity flying)
    {
        KeyValuePair<DecalInstance, Mark>[] marks;
        lock (part.Marks) marks = [.. part.Marks.Where(m => m.Value.Piece is { } piece && pieces.Contains(piece))];
        if (marks.Length == 0 || flying.GetClosestParentOrSelfWith<IRenderParent>() is not var (_, parent)) return;
        foreach (var (mark, spot) in marks)
        {
            lock (part.Marks) part.Marks.Remove(mark);
            mark.UnsubscribeFromDestruction(part.Block.Entity.Scene, part.Forget);
            mark.SetFlags(DecalFlags.Transparent | DecalFlags.FloatingObjects);
            flying.GetSession<IDecals>().ChangeDecalParent(mark, flying, parent.RenderRootEntity);
            mark.UpdateTransform(InParkedBlock(part.Mount, spot));
        }
        LogHit("marks moved to a flying piece of", part.Mount, "arm or head");
    }

    private static void Watch(RenderPart part, bool on)
    {
        if (part.Watched is not null == on) return;
        part.Watched?.UnsubscribeFromFractureSpawned(part.Block.Entity, part.PieceSpawned);
        part.Watched = on ? part.Block.Entity.GetSession<IFractureSpawner>() : null;
        part.Watched?.SubscribeToFractureSpawned(part.Block.Entity, part.PieceSpawned);
    }

    /// <summary>The piece of the parked arm or head nearest to a spot in the space of the block.</summary>
    private static FractureId? PieceAt(IRootBreakableCollider? shape, string[] pieces, Vector3 spot)
    {
        if (shape is null) return null;
        (float Distance, FractureId Id)? nearest = null;
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderNearestQueryHit>("LaserMarkPiece");
        foreach (var piece in shape.Fractures)
        {
            if (!pieces.Contains(piece.Id.Id.ToString())) continue;
            hits.Clear();
            piece.Collider.QueryPoint(hits, new PointQueryArgs { Position = spot, MaxDistance = 2 }, Quaternion.Identity, CollisionPreset.Closest);
            if (hits.Count > 0 && (nearest is not { } other || hits[0].SeparatingDistance < other.Distance)) nearest = ((float)hits[0].SeparatingDistance, piece.Id);
        }
        return nearest?.Id;
    }

    // The game reuses a removed mark elsewhere, so it must leave the list at that moment.
    private static void ForgetMark(RenderPart part, Entity tracker, DecalInstance mark)
    {
        lock (part.Marks) part.Marks.Remove(mark);
        mark.UnsubscribeFromDestruction(tracker.Scene, part.Forget);
    }

    private static RenderPart? AimingPart(Entity block) =>
        block.TryGet<BlockRenderComponent>() is { } render && Parts.TryGetValue(render, out var part) && part.Model.IsValid && part.Yoke.IsValid ? part : null;

    /// <summary>Marks the arm or head if it is the first visible surface along the shot. The mark hangs on that part's model and turns with it.</summary>
    private static bool TryMark(BlockDecalReceiverComponent receiver, RenderPart part, BaseDecalDefinition decal, DecalPlacementParameters inBlock, float? blast = null)
    {
        if (receiver.Entity.GetSession().TryGet<IColliderProvider>() is not { } shapes || part.Transform is not { } head || part.YokeTransform is not { } yoke)
            return false;
        // The parts are placed in the grid, the shot in the block.
        var inGrid = inBlock.TransformBy(part.Block.Data.Get<RelativeTransform>());
        if (FirstSurface(shapes, part.Mount, part.Damaged, inBlock, inGrid.InvTransformBy(yoke), inGrid.InvTransformBy(head)) is not { Part: not null } target)
            return false;
        var model = target.Part == "head" ? part.Model : part.Yoke;
        using var instances = _resolveDecals!(receiver, decal, target.Material);
        var placed = new List<DecalInstance>();
        var spots = new List<RelativeTransform>();
        _marking = placed;
        try
        {
            for (int i = 0; i < instances.Count; i++)
            {
                var mark = instances[i];
                mark.Flags &= DecalFlags.Transparent | DecalFlags.Blocks;
                if (mark.Flags == 0) continue;
                mark.Size = blast is { } scale ? mark.Size * scale : new Vector3(mark.Size.X, mark.Size.Y, MathF.Min(mark.Size.Z, MarkDepth));
                var placement = target.Placement;
                if (mark.RandomRotation)      // turned here instead of by the game, which does not tell the angle
                {
                    mark.RandomRotation = false;
                    placement.UpHint = new Vector3(Random.Shared.NextSingle() - .5f, Random.Shared.NextSingle() - .5f, Random.Shared.NextSingle() - .5f);
                }
                _placeDecal!(receiver, mark, placement, inBlock, new DecalParentMethod(receiver.Entity.DEntity, model), false, .5f);
                if (placed.Count > spots.Count) spots.Add(placement.GetTransform(0f, mark.NormalAlignment, mark.Size.Z * .5f));
            }
        }
        finally { _marking = null; }
        bool onHead = target.Part == "head";
        var piece = PieceAt(part.Block.Entity.TryGet<BreakableBlockComponent>()?.DefaultCollider, onHead ? HeadPieces : ArmPieces, InParkedBlock(part.Mount, new(onHead, new(target.Placement.Position, Quaternion.Identity), null)).Position);
        lock (part.Marks)
            foreach (var (mark, spot) in placed.Zip(spots)) part.Marks[mark] = new(onHead, spot, piece);
        foreach (var mark in placed) mark.SubscribeToDestruction(receiver.Entity.Scene, part.Forget);
        if (placed.Count > 0) Watch(part, true);
        LogHit(blast.HasValue ? "explosion mark on" : "impact mark on", part.Mount, target.Part);
        return true;
    }

    /// <summary>The first visible surface along a shot given in the space of the base, the arm and the head. Part is null for the base; the placement is in the space of the part.</summary>
    private static (string? Part, float Distance, DecalPlacementParameters Placement, MaterialDefinition? Material)? FirstSurface(IColliderProvider shapes, Mount mount,
        bool damaged, DecalPlacementParameters onBase, DecalPlacementParameters onArm, DecalPlacementParameters onHead)
    {
        (string?, float Distance, DecalPlacementParameters, MaterialDefinition?)? first = null;
        foreach (var (part, asset, shot) in new[]
        {
            (null, mount.Base, onBase),
            ("arm", damaged ? mount.YokeDamaged : mount.Yoke, onArm),
            ("head", damaged ? mount.OpticsDamaged : mount.Optics, onHead),
        })
            if (Surface(shapes, asset, shot) is { } hit && (first is not { } other || hit.Distance < other.Distance))
                first = (part, hit.Distance, hit.Placement, hit.Material);
        return first;
    }

    private static (float Distance, DecalPlacementParameters Placement, MaterialDefinition? Material)? Surface(IColliderProvider shapes, Guid asset,
        DecalPlacementParameters placement)
    {
        var handle = new ResourceHandle<ModelAsset>(asset);
        if (shapes.TryGetPreciseCollider(handle) is not ICompositeCollider mesh) return null;
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderSweepQueryHit>("LaserMarkSurface");
        mesh.CastRay(hits, new RayCastArgs { Position = placement.Position - placement.ProjectionDirection * SurfaceSearch, Direction = placement.ProjectionDirection * 5 },
            Quaternion.Identity, CollisionPreset.Closest);
        if (hits.Count == 0) return null;
        var hit = hits[0];
        MaterialDefinition? material = null;
        var materials = shapes.TryGetPreciseColliderMaterials(handle);
        if (mesh.GetSubColliderOrTriangle(hit.SubCollider, out _, out _, out ushort tag) && tag < materials.Length) material = materials[tag];
        placement.Position = (Vector3)hit.Position;
        placement.SurfaceNormal = hit.Normal;
        return ((float)hit.Fraction, placement, material);
    }
}
#endif
