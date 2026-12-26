// Shots and explosions at the arm and head of TX and RX, in the game's own physics engine, on the exported models, through the code of a built plugin.
//   dotnet run --project checks/MovingParts -- <Game2 directory> <SE2LaserPowerTransmission.dll> <exported mod Content folder> <mod/LaserPowerEndpoints/Assets> [<results>.json]
// The entry point for the moving-parts gate of the se2-asset-design skill ("moving": {"probe": ...} in the rig files).
// What the game does around the plugin is written out here from build 4.1.1.97 (NativeShot, NativeMark). No scene runs: whether the
// game calls the hooks and what the result looks like is only seen in the game.
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keen.Game2.Client.GameSystems.Decals;
using Keen.Game2.Simulation.GameSystems.Models;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Models;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.EngineComponents.Utils;
using Keen.VRage.Core.Game.GameSystems.Queries;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Model.Serialization;
using Keen.VRage.Core.Physics;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Extensions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Colliders.BreakableCollider;
using Keen.VRage.Physics.Components;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Havok;
using Keen.VRage.Physics.Queries;

if (args.Length is < 4 or > 5) throw new ArgumentException("Pass the Game2 directory, the plugin, the exported Content folder and the Assets folder of the mod.");
string game = Path.GetFullPath(args[0]), plugin = Path.GetFullPath(args[1]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    foreach (var folder in new[] { Path.GetDirectoryName(plugin)!, game })
        if (Path.Combine(folder, name.Name + ".dll") is var file && File.Exists(file)) return context.LoadFromAssemblyPath(file);
    return null;
};
AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
{
    foreach (var file in new[] { Path.Combine(game, name), Path.Combine(game, name + ".dll") })
        if (File.Exists(file)) return NativeLibrary.Load(file);
    return 0;
};
return (int)Assembly.GetExecutingAssembly().GetType("Probe", true)!.GetMethod("Run")!.Invoke(null, [plugin, args[2], args[3], args.Length > 4 ? args[4] : null])!;

internal static class Probe
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const float Turn = MathF.PI / 180;
    private static readonly List<object> Results = [];
    private static readonly Dictionary<Guid, (IPhysicsCollider Solid, IPhysicsCollider Mesh)> Models = [];
    private static readonly Dictionary<Guid, string> Files = [];
    private static bool _ok = true;
    private static string _asset = "";
    private static string _build = "";
    private static string[] _hidden = [];

    public static int Run(string plugin, string content, string assets, string? results)
    {
        var engine = ((Component)VRageHavok.Create()).Entity.Get<SelfContainedEngineComponent>();
        var context = (ExecutionContext)typeof(SelfContainedEngineComponent).GetField("_context", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;
        ExecutionContext.Run(context, _ =>
        {
            Keen.VRage.Library.Memory.BumpAllocator.Instance.Initialize();
            var tracking = Assembly.LoadFrom(plugin).GetType("SE2LaserPowerTransmission.Game.OpticalTracking", true)!;
            _build = tracking.Module.ModuleVersionId.ToString();
            _hidden = [.. ((Array)tracking.GetField("ParkedParts", Any)!.GetValue(null)!).Cast<object>().Select(part => part.ToString()!)];
            foreach (var asset in new[] { "TX", "RX" }) Check(tracking, asset, Path.Combine(content, asset), Path.Combine(assets, asset));
        }, null);
        if (results is not null) File.WriteAllText(results, JsonSerializer.Serialize(new { plugin, build = _build, hidden = _hidden, results = Results }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(_ok ? "ALL PASS" : "FAILED");
        return _ok ? 0 : 1;
    }

    private static void Check(Type tracking, string asset, string content, string assets)
    {
        _asset = asset;
        object mount = tracking.GetField(asset == "TX" ? "Tx" : "Rx", Any)!.GetValue(null)!;
        T Get<T>(string name) => (T)mount.GetType().GetProperty(name, Any)!.GetValue(mount)!;
        // The plugin names models by id. Each id has to belong to the model file of that role, and that file has to be in the export.
        var wrong = new List<string>();
        foreach (var (role, suffix) in new[] { ("Base", ""), ("Yoke", "_Yoke"), ("Optics", "_Optics"), ("Fractured", "_Fractured"), ("BaseDamaged", "_Damaged"),
            ("YokeDamaged", "_Yoke_Damaged"), ("OpticsDamaged", "_Optics_Damaged") })
        {
            string file = $"LaserPower{asset}{suffix}";
            var id = Guid.Parse(Regex.Match(File.ReadAllText(Path.Combine(assets, file + ".model.meta")), "\"AssetID\": \"([^\"]+)\"").Groups[1].Value);
            if (id != Get<Guid>(role)) wrong.Add($"{role} is {Get<Guid>(role)}, {file} is {id}");
            Models[Get<Guid>(role)] = Load(Path.Combine(content, file + ".vrm"));
            Files[Get<Guid>(role)] = file;
        }
        Say("mapping", wrong.Count == 0, wrong.Count == 0 ? "the plugin's 7 model ids are the exported base, arm, head and their damaged models" : string.Join("; ", wrong));

        var makePose = tracking.GetMethod("MakePose", Any)!;
        var aimType = tracking.GetNestedType("Aim", Any)!;
        var colliderType = tracking.GetNestedType("AnimatedCollider", Any)!;
        object rest = mount.GetType().GetProperty("RestAim", Any)!.GetValue(mount)!;
        object Pose(float yaw, float elevation) => makePose.Invoke(null, [mount, Activator.CreateInstance(aimType, yaw * Turn, elevation * Turn)])!;
        RelativeTransform Part(object pose, string part) => (RelativeTransform)pose.GetType().GetProperty(part == "arm" ? "Yoke" : "Transform", Any)!.GetValue(pose)!;
        Guid @base = Get<Guid>("Base"), arm = Get<Guid>("Yoke"), head = Get<Guid>("Optics");
        object collider = Activator.CreateInstance(colliderType, Any, null, [VRagePhysics.Colliders, mount, Models[@base].Solid, Models[arm].Solid, Models[head].Solid,
            makePose.Invoke(null, [mount, rest])], null)!;
        var compound = (IPhysicsCollider)colliderType.GetField("Compound", Any)!.GetValue(collider)!;
        var move = colliderType.GetMethod("Move", Any)!;
        var isMoving = colliderType.GetMethod("IsMovingPart", Any)!;
        var castMoving = colliderType.GetMethod("CastMoving", Any);
        var nearestMoving = colliderType.GetMethod("NearestMoving", Any);
        var firstSurface = tracking.GetMethod("FirstSurface", Any);
        var depth = (float)(tracking.GetField("MarkDepth", Any)?.GetRawConstantValue() ?? .15f);

        // The block's own cells: TX 5 m cube, RX half as high, z down, centre at an eighth of a metre.
        var own = new BoundingBox(new Vector3(.125f - 2.5f, .125f - 2.5f, .125f - (asset == "TX" ? 2.5f : 1.25f)), new Vector3(2.625f, 2.625f, .125f + (asset == "TX" ? 2.5f : 1.25f)));
        var shapes = new Shapes();
        int shots = 0, inside = 0, dropped = 0, late = 0, solidMiss = 0, marks = 0, unmarked = 0, wrongPart = 0, off = 0, lost = 0, blasts = 0, unhurt = 0;
        string dropAt = "", markAt = "", lostAt = "";
        foreach (float yaw in new[] { 0f, 37, 120, 205, 310 })
            foreach (float elevation in new[] { -30f, 10, 45, 90 })
            {
                var pose = Pose(yaw, elevation);
                move.Invoke(collider, [pose]);
                for (int i = 0; i < 240; i++)
                {
                    // Evenly spread directions from above the horizon; aimed at points around the pivot.
                    float z = 1 - 1.3f * (i + .5f) / 240, a = i * 2.39996f, r = MathF.Sqrt(MathF.Max(0, 1 - z * z));
                    var toward = new Vector3(MathF.Cos(a) * r, MathF.Sin(a) * r, -z);
                    var pivot = Part(pose, "head").Position;
                    var target = pivot + new Vector3(MathF.Sin(i * 1.7f) * 1.6f, MathF.Cos(i * 2.3f) * 1.6f, MathF.Sin(i * 3.1f) * 1.6f + .4f);
                    var shot = new Line(target + toward * 12, target - toward * 6);
                    // What a player sees at this place: the first visible surface.
                    var seen = See(shot, [(null, @base, null), ("arm", arm, Part(pose, "arm")), ("head", head, Part(pose, "head"))]);
                    var solid = Cast(compound, shot);
                    if (seen is not { Part: not null } visible) continue;
                    if (solid is not { } entry) { solidMiss++; continue; }
                    if (!(bool)isMoving.Invoke(collider, [entry.SubCollider])!) continue;      // stopped by the base before it
                    shots++;

                    // Damage. Outside the own cells the game asks IsSubpart; inside it casts against the base model.
                    var point = (Vector3)entry.Position;
                    if (own.Contains(point))
                    {
                        inside++;
                        float? hit = NativeShot(compound, Models[@base].Mesh, shot);
                        if (castMoving?.Invoke(collider, [shot]) is { } moving)
                        {
                            var result = (ColliderSweepQueryHit)moving.GetType().GetField("Item1")!.GetValue(moving)!;
                            if (hit is null || (float)result.Fraction < hit) hit = (float)result.Fraction;
                        }
                        if (hit is null) { dropped++; dropAt = $"yaw {yaw:0}, elevation {elevation:0}, entry {point}"; }
                        else if (MathF.Abs(hit.Value - (float)entry.Fraction) * 18 > .05f) late++;
                    }

                    // The mark, as the server sends it: the point on the solid shape, the direction of the shot.
                    marks++;
                    var direction = Vector3.Normalize(shot.To - shot.From);
                    var request = new DecalPlacementParameters(point, (Vector3)entry.Normal, direction);
                    // The solid shape stands a little in front of the visible one; the mark belongs on what is seen from the hit on.
                    var expected = See(new Line(point - direction * .5f, point + direction * 4.5f), [(null, @base, null), ("arm", arm, Part(pose, "arm")), ("head", head, Part(pose, "head"))]);
                    string? on; DecalPlacementParameters placed;
                    if (firstSurface is null)      // left to the game: fractured model, hung on the grid
                    {
                        if (NativeMark(Get<Guid>("Fractured"), request) is not { } native) unmarked++;
                        else if ((native - visible.Point).Length() > .3f) { off++; markAt = $"yaw {yaw:0}, elevation {elevation:0}: {(native - visible.Point).Length():0.0} m beside the hit"; }
                        lost++; lostAt = "it hangs on the grid and stays behind when the part turns";
                        continue;
                    }
                    if (firstSurface.Invoke(null, [shapes, mount, false, request, request.InvTransformBy(Part(pose, "arm")), request.InvTransformBy(Part(pose, "head"))]) is not { } found)
                    {
                        if (expected is not null) unmarked++;      // else the shot grazed the solid shape and there is nothing to mark
                        continue;
                    }
                    on = (string?)found.GetType().GetField("Item1")!.GetValue(found);
                    placed = (DecalPlacementParameters)found.GetType().GetField("Item3")!.GetValue(found)!;
                    if (expected is not { } right || right.Part != on) { wrongPart++; continue; }
                    if (on is null) { if ((placed.Position - right.Point).Length() > .02f) off++; continue; }      // past the edge of the part, onto the base
                    var transform = Part(pose, on!);
                    if ((RelativeTransform.Transform(placed.Position, transform) - right.Point).Length() > .02f) off++;
                    // The renderer keeps a mark at its place in the space of the model it hangs on. That place has to be on the part's own surface,
                    // else the mark leaves it with the first turn; and its box has to reach the dented surface once the damaged model is shown.
                    if (Distance(Models[on == "arm" ? arm : head].Mesh, placed.Position) > .02f) { lost++; lostAt = "not on the surface of the part itself"; }
                    else if (Distance(Models[Get<Guid>(on == "arm" ? "YokeDamaged" : "OpticsDamaged")].Mesh, placed.Position) > depth / 2) { lost++; lostAt = $"more than {depth / 2:0.000} m from the dented surface"; }
                }
                // Explosions half a metre off the head, outside the block's cells by more than their radius.
                foreach (var side in new[] { new Vector3(0, 0, -1), new Vector3(1, 0, 0), new Vector3(-1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, -1, 0) })
                {
                    var from = Part(pose, "head").Position + side * 8;
                    if (Cast(compound, new Line(from, Part(pose, "head").Position)) is not { } surface) continue;
                    var centre = (Vector3)surface.Position + side * .5f;
                    if (new BoundingSphere(centre, .8f) is var ball && own.Intersects(ball)) continue;
                    blasts++;
                    if (nearestMoving?.Invoke(collider, [centre, .8f]) is null) unhurt++;
                }
            }
        Say("damage", dropped == 0 && inside > 0, $"{inside} of {shots} shots at arm and head enter them inside the block's own cells: {dropped} go through without damage" + (dropped > 0 ? $" ({dropAt})" : ""));
        Say("damage", late < .02f * Math.Max(inside, 1), $"{late} of {inside} of those shots are counted more than 5 cm from the point where the solid shape stops them");
        Say("damage", unhurt == 0 && blasts > 0, $"{blasts} explosions at arm or head that do not reach the block's cells: {unhurt} do no damage");
        Say("mapping", solidMiss < .06f * (shots + solidMiss), $"{solidMiss} of {shots + solidMiss} shots at a visible part of arm or head meet no solid shape");
        Say("decal", unmarked == 0 && off == 0, $"{marks} impact marks on arm and head: {unmarked} are not placed, {off} lie beside the hit" + (markAt.Length > 0 ? $" ({markAt})" : ""));
        Say("decal", wrongPart < .01f * marks, $"{wrongPart} of {marks} marks go to another part than the visible one at that place");
        // The same shots through the shape of a whole grid, set up as GridPhysicsComponent does, with the block added in the parked pose before the head turns.
        int aimed = 0, passed = 0; string passAt = "";
        foreach (var cell in new[] { new Vector3I(0, 0, 0), new Vector3I(16, 16, 16), new Vector3I(-3, 29, 7) })
        {
            move.Invoke(collider, [makePose.Invoke(null, [mount, rest])]);
            using var catalog = VRagePhysics.Colliders.CreateBlockCatalog();
            int kind = catalog.Add(CubeGridCoords.LocalToGrid(own), Models[@base].Solid);
            using var grid = (ISparseGridCollider)VRagePhysics.Colliders.AllocateCollider<SparseGridColliderArgs>(new SparseGridColliderArgs(catalog, .25f, 65536, 32, -.125f, 0, 2));
            var ids = new uint[1];
            grid.AddBlocks([new ISparseGridCollider.Block(kind, cell, new IntegerOrientation(Quaternion.Identity), compound)], ids);
            var offset = CubeGridCoords.GridToLocal(cell);
            foreach (float yaw in new[] { 0f, 120, 205 })
                foreach (float elevation in new[] { 90f, -30, 45 })
                {
                    var pose = Pose(yaw, elevation);
                    move.Invoke(collider, [pose]);
                    grid.GetType().GetMethod("DispatchDeferredMutation", Any)!.Invoke(grid, null);      // the physics step does this
                    for (int i = 0; i < 240; i++)
                    {
                        float z = 1 - 2 * (i + .5f) / 240, a = i * 2.39996f, r = MathF.Sqrt(MathF.Max(0, 1 - z * z));
                        var toward = new Vector3(MathF.Cos(a) * r, MathF.Sin(a) * r, -z);
                        var target = Part(pose, "head").Position + new Vector3(MathF.Sin(i * 1.7f), MathF.Cos(i * 2.3f), MathF.Sin(i * 3.1f)) * 1.6f;
                        var shot = new Line(target + toward * 12, target - toward * 6);
                        if (Cast(compound, shot) is not { } alone || !(bool)isMoving.Invoke(collider, [alone.SubCollider])!) continue;
                        aimed++;
                        if (Cast(grid, new Line(shot.From + offset, shot.To + offset)) is { } hit && MathF.Abs((float)(hit.Fraction - alone.Fraction)) * 18 < .05f) continue;
                        passed++; passAt = $"block at {cell}, yaw {yaw:0}, elevation {elevation:0}";
                    }
                }
        }
        Say("damage", passed == 0 && aimed > 0, $"{aimed} shots at arm or head of a block in a grid after the head has turned: {passed} pass through" + (passed > 0 ? $" ({passAt})" : ""));
        // Pieces destroyed. Without a piece of the plinth the block works on: its arm and head stay whole and turn. Without a critical piece it is broken and
        // shows what is left of the parked arm and head. Either way exactly that has to be solid, and every shot at the arm or head has to do damage.
        var root = (IRootBreakableCollider)Models[Get<Guid>("Fractured")].Solid;
        var pieces = root.Fractures.ToArray();
        bool Critical(FractureId id) => int.Parse(id.Id.ToString().Substring(9, 2)) >= 9;
        var breakTo = colliderType.GetMethod("Break", Any)!;
        int aimedAt = 0, harmless = 0, compared = 0, differ = 0, cases = 0; string harmlessAt = "", differAt = "";
        var losses = pieces.Select(piece => new[] { piece.Id }).ToList();
        foreach (string part in new[] { "_Arm", "_Head" }) losses.Add([.. pieces.Select(piece => piece.Id).Where(id => id.Id.ToString().EndsWith(part))]);
        foreach (var gone in losses)
        {
            cases++;
            bool dead = gone.Any(Critical);
            breakTo.Invoke(collider, [root, Array.Empty<FractureId>(), false]);
            move.Invoke(collider, [Pose(120, 30)]);
            breakTo.Invoke(collider, [root, gone, dead]);
            var now = Pose(205, 10);
            move.Invoke(collider, [now]);      // a broken block does not turn
            // GridProjectileWalk: from the entry in steps of 5 cm; outside the block's cells only a moving part counts, inside them the precise cast.
            bool Hurt(Line shot)
            {
                if (Cast(compound, shot) is not { } entry) return false;
                if (!own.Contains((Vector3)entry.Position) && (bool)isMoving.Invoke(collider, [entry.SubCollider])!) return true;
                var step = Vector3.Normalize(shot.To - shot.From) * .05f;
                var at = (Vector3)entry.Position;
                for (int n = 0; n < 400 && !own.Contains(at); n++) at += step;
                return own.Contains(at) && (NativeShot(compound, Models[@base].Mesh, shot) is not null || castMoving?.Invoke(collider, [shot]) is not null);
            }
            for (int i = 0; i < 400; i++)
            {
                float z = 1 - 1.3f * (i + .5f) / 400, a = i * 2.39996f, r = MathF.Sqrt(MathF.Max(0, 1 - z * z));
                var toward = new Vector3(MathF.Cos(a) * r, MathF.Sin(a) * r, -z);
                var target = Part(now, "head").Position * (i % 3 == 0 ? .2f : 1) + new Vector3(MathF.Sin(i * 1.7f) * 1.6f, MathF.Cos(i * 2.3f) * 1.6f, MathF.Sin(i * 3.1f) * 1.6f + .4f);
                var shot = new Line(target + toward * 12, target - toward * 6);
                (float Fraction, bool Moving)? first = null;
                void Meet(IPhysicsCollider shape, bool moving, RelativeTransform? at)
                {
                    var line = at is { } t ? new Line(RelativeTransform.TransformInv(shot.From, t), RelativeTransform.TransformInv(shot.To, t)) : shot;
                    if (Cast(shape, line) is { } hit && (first is not { } other || hit.Fraction < other.Fraction)) first = ((float)hit.Fraction, moving);
                }
                foreach (var piece in pieces)
                {
                    bool turning = piece.Id.Id.ToString().Length > 11;
                    if (!gone.Contains(piece.Id) && (dead || !turning)) Meet(piece.Collider, turning, null);
                }
                if (!dead) { Meet(Models[arm].Solid, true, Part(now, "arm")); Meet(Models[head].Solid, true, Part(now, "head")); }
                compared++;
                var solid = Cast(compound, shot);
                if (solid.HasValue != first.HasValue || solid is { } hitNow && MathF.Abs((float)hitNow.Fraction - first!.Value.Fraction) * 18 > .05f) { differ++; differAt = $"without {string.Join(", ", gone)}"; }
                if (first is not { Moving: true }) continue;
                aimedAt++;
                if (!Hurt(shot)) { harmless++; harmlessAt = $"without {string.Join(", ", gone)}"; }
            }
        }
        // A piece is only repaired next to a living one, so all have to hang together.
        var reached = new HashSet<FractureId> { pieces[0].Id };
        for (int n = 0; n < pieces.Length; n++) foreach (var id in reached.ToArray()) reached.UnionWith(root.GetConnectedFractures(id));
        Say("states", reached.Count == pieces.Length, $"{reached.Count} of {pieces.Length} pieces hang together, so welding reaches every one");
        // A mark flies off with the piece under it: the plugin's choice against the smallest distance of all pieces of that part. The shapes have few corners and stay up to .25 m inside round ones.
        var pieceAt = tracking.GetMethod("PieceAt", Any)!;
        int spots = 0, astray = 0;
        var parkedPose = makePose.Invoke(null, [mount, rest])!;
        foreach (var (part, model, field) in new[] { ("arm", arm, "ArmPieces"), ("head", head, "HeadPieces") })
            for (int i = 0; i < 400; i++)
            {
                float z = 1 - 2 * (i + .5f) / 400, a = i * 2.39996f, r = MathF.Sqrt(1 - z * z);
                var centre = Part(parkedPose, part).Position + new Vector3(MathF.Sin(i * 1.7f), MathF.Cos(i * 2.3f), MathF.Sin(i * 3.1f)) * .8f;
                if (See(new Line(centre + new Vector3(MathF.Cos(a) * r, MathF.Sin(a) * r, z) * 12, centre), [(part, model, Part(parkedPose, part))]) is not { } spot) continue;
                spots++;
                var names = (string[])tracking.GetField(field, Any)!.GetValue(null)!;
                float Far(FractureId id) => Distance(root.GetFracture(id).Collider, spot.Point);
                var best = pieces.Where(piece => names.Contains(piece.Id.Id.ToString())).Min(piece => Far(piece.Id));
                if (pieceAt.Invoke(null, [root, names, spot.Point]) is not FractureId chosen || !names.Contains(chosen.Id.ToString()) || Far(chosen) > best + .001f || best > .3f) astray++;
            }
        Say("decal", astray < .02f * spots && spots > 100, $"{spots} marks on the parked arm and head: {astray} would not fly off with the piece under them");
        breakTo.Invoke(collider, [root, Array.Empty<FractureId>(), false]);
        Say("damage", harmless == 0 && aimedAt > 0, $"{cases} ways to lose pieces: {aimedAt} shots at what is left of the arm and head, {harmless} do no damage" + (harmless > 0 ? $" (e.g. {harmlessAt})" : ""));
        Say("damage", differ < .005f * compared, $"{cases} ways to lose pieces: {differ} of {compared} shots meet something else than the pieces that are left" + (differ > 0 ? $" (e.g. {differAt})" : ""));
        // The dents are up to 15 cm deep. In the deepest a mark made on the intact part is out of reach; a deeper box would also mark the rear of the thin dish.
        Say("attachment", lost < .05f * marks, $"{lost} of {marks} marks do not follow their part through a turn and the change to the damaged model" + (lost > 0 ? $" ({lostAt})" : ""));

        // Grinding and welding: the game shows a base model without arm and head from 100 % down to the least functional progress. There the plugin has to draw them.
        var stages = new List<(float From, Guid? Model)>();
        foreach (var stage in JsonDocument.Parse(File.ReadAllText(Path.Combine(assets, $"LaserPower{asset}_BlockModelDefinition.partialdef"))).RootElement
            .GetProperty("$Value").GetProperty("Manipulator").GetProperty("BuildProgressModels").EnumerateArray().Select(entry => entry.GetProperty("Value")))
            stages.Add((stage.GetProperty("BuildRatioLowerBound").GetSingle(), stage.TryGetProperty("Model", out var model) && model.GetString() is { } id ? Guid.Parse(id.Replace("{G}", "")) : null));
        var drawn = tracking.GetMethod("ShowsComplete", Any);      // plugins before December 2026 drew them at 100 % only
        int bare = 0, twice = 0, steps = 0; string bareAt = "";
        foreach (float least in new[] { .35f, .6f, .75f, .9f, 1f })
        {
            var block = (CubeBlockDefinition)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(CubeBlockDefinition));
            typeof(CubeBlockDefinition).GetProperty("MinFunctionalBuildProgress", Any)!.SetValue(block, least);
            for (int i = 0; i <= 1000; i++, steps++)
            {
                float progress = i / 1000f, at = BlockModelComponentDefinition.RemapBlockBuildProgressToModelStageProgress(block, progress);
                bool noParts = stages.Last(stage => stage.Model is not null && stage.From <= at).Model == @base;      // BlockModelComponentDefinition.GetChangesInformation
                bool draws = drawn is null ? progress >= 1 : (bool)drawn.Invoke(null, [block, progress])!;
                if (noParts && !draws) { bare++; bareAt = $"e.g. at {100 * progress:0.0} % of a block that works from {100 * least:0} %"; }
                if (!noParts && draws) twice++;
            }
        }
        Say("states", bare == 0 && twice == 0, $"{steps} steps of grinding and welding: at {bare} a working block stands there without arm and head, at {twice} they are drawn twice" + (bare > 0 ? $" ({bareAt})" : ""));

        // What stands behind it in the plugin: without these the results above never happen in the game.
        var feature = tracking.Assembly.GetType("SE2Core.Feature", true)!;
        feature.GetProperty("Offline", Any)!.SetValue(null, true);
        var one = Activator.CreateInstance(feature, Any, null, ["probe", (object)(Action<object>)(_ => { }), Array.CreateInstance(feature, 0)], null)!;
        tracking.GetMethod("Declare", Any)!.Invoke(null, [one]);
        tracking.GetMethod("DeclareHits", Any)?.Invoke(null, [one]);
        var missing = (List<string>)feature.GetField("_missing", Any)!.GetValue(one)!;
        var hooks = new HashSet<string>();
        foreach (var spec in (System.Collections.IEnumerable)feature.GetField("_specs", Any)!.GetValue(one)!)
        {
            spec.GetType().GetMethod("Resolve", Any)!.Invoke(spec, [missing]);
            foreach (var hooked in (List<MethodBase>)spec.GetType().GetProperty("Targets", Any)!.GetValue(spec)!) hooks.Add(hooked.Name);
        }
        foreach (var (check, target) in new[] { ("damage", "RaycastBlockPrecisely"), ("damage", "IsSubpart"), ("damage", "ReceiveExplosionHit"), ("decal", "OnDecalRequested"), ("decal", "OnExplosionHit"), ("states", "TrackInstanceByBlockIntegrity") })
            Say(check, hooks.Contains(target), $"the plugin hooks {target} of the installed game");
        Say("states", missing.Count == 0, missing.Count == 0 ? "every game member the plugin needs for this exists" : string.Join("; ", missing));
        // The model has to be exchanged inside its entity; a new entity drops the marks. Read from the compiled code.
        var update = tracking.GetMethod("UpdateRenderPart", Any)!;
        Say("states", Calls(update, "UpdateModel"), "the change between intact and damaged arm and head keeps the drawn part, and with it the marks");
    }

    /// <summary>BlockPhysicsUtils.RaycastBlockPrecisely: the solid shape, then the precise one of the base model. Null: the projectile goes on.</summary>
    private static float? NativeShot(IPhysicsCollider current, IPhysicsCollider precise, Line shot)
    {
        if (Cast(current, shot) is not { } solid || Cast(precise, shot) is not { } mesh) return null;
        return solid.IsBackSideHit() && solid.Fraction + .01 > mesh.Fraction || solid.IsFrontSideHit() && solid.Fraction - .01 < mesh.Fraction ? (float)mesh.Fraction : null;
    }

    /// <summary>BlockDecalReceiverComponent.RaycastPrecise: up to 5 m along the shot on the fractured model.</summary>
    private static Vector3? NativeMark(Guid fractured, DecalPlacementParameters request) =>
        Cast(Models[fractured].Mesh, new Line(request.Position, request.Position + request.ProjectionDirection * 5)) is { } hit ? (Vector3)hit.Position : null;

    private static (string? Part, Vector3 Point)? See(Line shot, (string? Part, Guid Model, RelativeTransform? At)[] parts)
    {
        (string?, Vector3)? first = null; double nearest = double.MaxValue;
        foreach (var (part, model, at) in parts)
        {
            var line = at is { } t ? new Line(RelativeTransform.TransformInv(shot.From, t), RelativeTransform.TransformInv(shot.To, t)) : shot;
            if (Cast(Models[model].Mesh, line) is not { } hit || hit.Fraction >= nearest) continue;
            nearest = hit.Fraction;
            first = (part, shot.From + (shot.To - shot.From) * (float)hit.Fraction);
        }
        return first;
    }

    private static ColliderSweepQueryHit? Cast(IPhysicsCollider collider, Line line)
    {
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline1<ColliderSweepQueryHit>("Cast");
        collider.CastRay(hits, new RayCastArgs { Position = line.From, Direction = line.To - line.From }, Quaternion.Identity, CollisionPreset.Closest);
        return hits.Count == 0 ? null : hits[0];
    }

    private static float Distance(IPhysicsCollider collider, Vector3 point)
    {
        const float Radius = .001f;
        using var probe = VRagePhysics.Colliders.AllocateSphere(new SphereColliderArgs(Radius));
        using var hits = Keen.VRage.Library.Memory.Buffer.Inline4<ColliderNearestQueryHit>("Distance");
        collider.QueryCollider(hits, new ColliderQueryArgs { Collider = probe, Transform = new WorldTransform(point), MaxDistance = 2 }, Quaternion.Identity, CollisionPreset.Closest);
        return hits.Count == 0 ? 2 : MathF.Max((float)hits[0].SeparatingDistance + Radius, 0);
    }

    private static bool Calls(MethodInfo method, string name)
    {
        var code = method.GetMethodBody()!.GetILAsByteArray()!;
        for (int i = 0; i + 4 < code.Length; i++)
            if (code[i] is 0x28 or 0x6F)
                try { if (method.Module.ResolveMethod(BitConverter.ToInt32(code, i + 1))?.Name == name) return true; }
                catch (Exception e) when (e is ArgumentException or BadImageFormatException) { }
        return false;
    }

    private static (IPhysicsCollider, IPhysicsCollider) Load(string path)
    {
        using var stream = File.OpenRead(path);
        using var model = ModelSerializationHelper.GetModelReader(".vrm", stream, path);
        using var data = model.ReadColliders();
        return (ColliderLoadingHelpers.TryLoadFirstCollider(VRagePhysics.Colliders, data.ReadColliderData())!,
            ColliderLoadingHelpers.TryLoadFirstCollider(VRagePhysics.Colliders, data.ReadColliderPreciseData())!);
    }

    private static void Say(string check, bool good, string text)
    {
        _ok &= good;
        Results.Add(new { asset = _asset, check, state = good ? "PASS" : "FAIL", text });
        Console.WriteLine($"{(good ? "PASS" : "FAIL")} {_asset} {check}: {text}");
    }

    private sealed class Shapes : IColliderProvider
    {
        public IPhysicsCollider? TryGetCollider(ResourceHandle<ModelAsset> handle, IDesignTimeResourceLocator? locator = null) => Models[handle.GetGuid()].Solid;
        public IPhysicsCollider? TryGetPreciseCollider(ResourceHandle<ModelAsset> handle, IDesignTimeResourceLocator? locator = null) => Models[handle.GetGuid()].Mesh;
        public IPhysicsCollider? TryGetExtraMountPointCollider(ResourceHandle<ModelAsset> handle, IDesignTimeResourceLocator? locator = null) => null;
        public ReadOnlySpan<MaterialDefinition?> TryGetPreciseColliderMaterials(ResourceHandle<ModelAsset> handle, IDesignTimeResourceLocator? locator = null) => default;
    }
}
