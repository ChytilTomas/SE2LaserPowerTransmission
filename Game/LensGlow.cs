#if WIRELESS_LINK
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Core;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Materials;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

/// <summary>
/// TX optical charging visuals, driven by LaserBeam.GlowLevel: the optics model's lens part is swapped between native
/// emissive PBR materials (mod defs LaserPowerLensGlow1..7), plus a few thin converging filaments in front of each lens
/// drawn with the same UI3D line mechanism as the beam. Everything stays within the lens ring.
/// </summary>
internal static class LensGlow
{
    private static readonly Guid[] Materials =
    [
        new("ff165156-02de-5247-9b49-f79b433442f0"), new("d9600557-1f11-5c55-8c6d-3d240e72c286"),
        new("e57bf4c5-28d9-5e0d-9651-9d87b6f8a062"), new("a342791b-1df3-5234-9167-97b3bf2a8271"),
        new("2f44d24f-162f-5c2b-b09e-6f2818528cfe"), new("da883901-638e-546a-a415-93450a335cea"),
        new("5179b051-398f-59cf-bd26-4e9b79687602"),
    ];
    private static readonly MaterialDefinition?[] Loaded = new MaterialDefinition?[Materials.Length];
    private static readonly StringId Lens = StringId.Get("EmissiveOff");
    private static bool _logged;
    internal readonly record struct Frame(Vector3D Centre, Vector3D Forward, Vector3D Right, Vector3D Up, float Level);
    private static readonly List<Frame> Frames = new();

    // Diagnostic switch (off): logging and test discs that isolated the invisibility cause (see STATUS 2026-12-06).
    internal static readonly bool Diagnostic = true;
    // Reference disc: the round-3 disc that was seen stable (r 0.12 m, alpha 1, double-sided, 0.15 m out along the lens axis),
    // drawn 0.35 m to the side of the intended sphere so the two can be compared in the same view.
    private const bool ReferenceDisc = true;
    private static readonly Dictionary<string, long> LastLog = new();

    internal static void Diag(string key, string message)
    {
        long now = Environment.TickCount64;
        if (LastLog.TryGetValue(key, out long last) && now - last < 1000)
            return;
        LastLog[key] = now;
        Log.Write("LensGlow diag: " + message);
    }

    internal static void BeginFrame() => Frames.Clear();
    internal static void Add(Frame frame) => Frames.Add(frame);

    // 0 = native dark lens; 1..6 = glow ladder; 7 = ignition flash.
    internal static int Step(float level) => level < 0.03f ? 0 : level >= 0.97f ? 7 : Math.Clamp((int)MathF.Ceiling(level * 6f), 1, 6);

    internal static void Apply(ModelEntity model, int step)
    {
        try
        {
            if (step <= 0) { model.ResetMaterial(Lens); return; }
            ref var slot = ref Loaded[step - 1];
            if (slot is null && Singleton<DefinitionManager>.Instance.TryGetDefinition<MaterialDefinition>(Materials[step - 1], out var material))
                slot = material;
            if (slot is not null) model.SetMaterial(Lens, slot);
            else if (!_logged) { _logged = true; Log.Write($"Lens glow material {Materials[step - 1]} is not loaded."); }
        }
        catch (Exception e)
        {
            if (_logged) return;
            _logged = true;
            Log.Write($"Lens glow update failed: {e.GetType().Name}: {e.Message}");
        }
    }

    // Central lens: camera-facing soft sphere (double-sided radial gradient quads, white-hot core, cyan halo) with a few
    // streaks converging on it across the lens face. Level follows LaserBeam.GlowLevel: grows during the power-up,
    // peaks at ignition, then settles to a smaller steady glow; shutdown decay shrinks and fades it.
    private const double MaxRadius = 0.15;      // diameter ~30% of the 1.0 m central lens
    private static readonly double[] Rings = [0, 0.15, 0.3, 0.5, 0.75, 1];
    private const int Segments = 20;

    internal static void Draw(UI3DSessionComponent ui, RenderContracts render)
    {
        if (Frames.Count == 0)
        {
            if (Diagnostic && (LaserBeam.CurrentPending.Count > 0 || LaserBeam.CurrentLinks.Count > 0))
                Diag("noframes", $"Draw ran with 0 frames while transmission state exists (pending={LaserBeam.CurrentPending.Count}, links={LaserBeam.CurrentLinks.Count}); TX part not producing a frame");
            return;
        }
        var camForward = (Vector3D)render.GetSettings().CameraTransform.Orientation.GetForward();
        if (Diagnostic)
        {
            var link = LaserBeam.CurrentLinks.FirstOrDefault(l => !l.Value.IsObstruction).Value;
            var pend = LaserBeam.CurrentPending.FirstOrDefault().Value;
            var reference = link?.Start ?? pend?.Start;
            foreach (var f in Frames)
                Diag("draw", $"Draw frames={Frames.Count} level={f.Level:F2} centre={f.Centre} cameraDist={(f.Centre - ui.CameraTransform).Length():F1} " +
                    $"camForward={camForward} beamStart={(reference.HasValue ? reference.Value.ToString() : "none")} " +
                    $"deltaToBeamStart={(reference.HasValue ? (f.Centre - reference.Value).Length().ToString("F3") : "n/a")} source={(link is not null ? "active" : pend is not null ? "pending" : "none")}");
        }
        double time = Environment.TickCount64 / 1000.0;
        foreach (var f in Frames)
        {
            if (f.Level < 0.03f || (f.Centre - ui.CameraTransform).LengthSquared() > 90 * 90)
                continue;
            float level = Math.Clamp(f.Level, 0f, 1f);
            float size = level <= 0.85f ? 0.1f + 0.8f * level / 0.85f : 0.9f + 0.1f * (level - 0.85f) / 0.15f;
            float alpha = Math.Clamp(level * 1.3f, 0f, 1f);
            // Round 3 evidence: discs on the lens plane vanished with viewing angle (cut by the lens surface in depth) and
            // single-winding discs vanished/changed opacity (culling). So: double-sided, centred one radius out along the
            // lens axis, which keeps the camera-facing disc clear of the lens plane from any angle and inside the barrel lip.
            double radius = MaxRadius * size;
            if (Diagnostic)
                Diag("sphere", $"intended sphere level={f.Level:F2} size={size:F2} radius={radius:F3} alpha={alpha:F2} " +
                    $"centre={f.Centre + f.Forward * radius} cameraDist={(f.Centre - ui.CameraTransform).Length():F1} cosViewAxis={Vector3D.Dot(f.Forward, camForward):F2}");
            DrawDisc(ui, f.Centre + f.Forward * radius, camForward, radius, alpha, doubleSided: true);
            if (ReferenceDisc)
            {
                var side = Vector3D.Normalize(Vector3D.Cross(camForward, Math.Abs(camForward.Z) > 0.95 ? new Vector3D(1, 0, 0) : new Vector3D(0, 0, 1)));
                DrawDisc(ui, f.Centre + f.Forward * 0.15 + side * 0.35, camForward, 0.12, 1f, doubleSided: true);
            }

            // Converging streaks on the lens face (radius 0.46 -> 0.06), brighter while charging.
            for (int i = 0; i < 12; i++)
            {
                double phase = i / 12.0 + time * (0.5 + 0.6 * level);
                double p = phase - Math.Floor(phase);
                double angle = i * Math.PI / 6 + p * 0.7;
                double r1 = 0.46 - 0.40 * p, r0 = r1 + 0.07;
                float a = level * (float)Math.Sin(p * Math.PI) * 0.7f;
                if (a < 0.02f) continue;
                var radial = f.Right * Math.Cos(angle) + f.Up * Math.Sin(angle);
                var origin = f.Centre + f.Forward * 0.035;
                ui.DrawLine(origin + radial * r0, new ColorSRGB(0.3f, 0.88f, 1f, a * 0.4f),
                    origin + radial * r1, new ColorSRGB(0.8f, 0.98f, 1f, a), 1.4f);
            }
        }
    }

    // Three independent primitives at the beam origin: white DrawLine cross (the beam's primitive), a cyan depth-tested
    // disc, and an orange disc drawn both in front of and behind opaque geometry. Discs are double-sided.
    private static void DrawDiagnostic(UI3DSessionComponent ui, Vector3D centre, Vector3D camForward, Vector3D lensForward)
    {
        // Round 2: all four discs were visible but vanished and returned with viewing angle. A camera-facing disc centred
        // on the lens plane is cut by the lens surface when seen obliquely. Test: top row stays on the lens plane (as
        // before); bottom row sits 0.15 m out along the lens axis, clear of the surface but inside the barrel lip (~0.16 m).
        // Left = gradient single winding (intended), right = gradient double-sided. Same 0.12 m radius.
        var right = Vector3D.Normalize(Vector3D.Cross(camForward, Math.Abs(camForward.Z) > 0.95 ? new Vector3D(1, 0, 0) : new Vector3D(0, 0, 1)));
        var up = Vector3D.Cross(right, camForward);
        var onPlane = centre - camForward * 0.05;
        var clear = centre + lensForward * 0.15;
        DrawDisc(ui, onPlane - right * 0.3 + up * 0.3, camForward, 0.12, 1f, doubleSided: false, flat: false);
        DrawDisc(ui, onPlane + right * 0.3 + up * 0.3, camForward, 0.12, 1f, doubleSided: true, flat: false);
        DrawDisc(ui, clear - right * 0.3 - up * 0.3, camForward, 0.12, 1f, doubleSided: false, flat: false);
        DrawDisc(ui, clear + right * 0.3 - up * 0.3, camForward, 0.12, 1f, doubleSided: true, flat: false);
    }

    private static ColorSRGB Gradient(double f, float alpha)
    {
        float t = (float)Math.Clamp(f / 0.4, 0, 1);
        float u = (float)Math.Clamp((f - 0.4) / 0.6, 0, 1);
        float r = f < 0.4 ? 1f - 0.55f * t : 0.45f - 0.35f * u;
        float g = f < 0.4 ? 1f - 0.08f * t : 0.92f - 0.22f * u;
        return new ColorSRGB(r, g, 1f, alpha * (float)Math.Pow(1 - f, 2.0));
    }

    private static void DrawDisc(UI3DSessionComponent ui, Vector3D centre, Vector3D camForward, double radius, float alpha,
        bool doubleSided = false, bool flat = false)
    {
        var right = Vector3D.Normalize(Vector3D.Cross(camForward,
            Math.Abs(camForward.Z) > 0.95 ? new Vector3D(1, 0, 0) : new Vector3D(0, 0, 1)));
        var up = Vector3D.Cross(right, camForward);
        Vector3 Point(double angle, double r) => (Vector3)(centre + (right * Math.Cos(angle) + up * Math.Sin(angle)) * r - ui.CameraTransform);
        for (int i = 0; i < Segments; i++)
        {
            double a0 = i * 2 * Math.PI / Segments, a1 = (i + 1) * 2 * Math.PI / Segments;
            for (int j = 0; j < Rings.Length - 1; j++)
            {
                var inner = flat ? new ColorSRGB(1f, 1f, 1f, alpha) : Gradient(Rings[j], alpha);
                var outer = flat ? inner : Gradient(Rings[j + 1], alpha);
                ui.DrawQuad(Point(a0, radius * Rings[j]), inner, Point(a1, radius * Rings[j]), inner,
                    Point(a1, radius * Rings[j + 1]), outer, Point(a0, radius * Rings[j + 1]), outer);
                if (doubleSided)
                    ui.DrawQuad(Point(a1, radius * Rings[j]), inner, Point(a0, radius * Rings[j]), inner,
                        Point(a0, radius * Rings[j + 1]), outer, Point(a1, radius * Rings[j + 1]), outer);
            }
        }
    }
}
#endif
