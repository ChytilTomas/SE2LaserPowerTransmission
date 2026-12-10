#if WIRELESS_LINK
using System.Collections.Concurrent;
using System.Diagnostics;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.VRage.DCS.Components;
using Keen.VRage.Render.Contracts;
#endif
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;

namespace SE2LaserPowerTransmission.Game;

internal static partial class LaserBeam
{
    internal sealed record Link(Scene ServerScene, Vector3D Start, Vector3D End, float DeliveredMW, float InputMW, bool IsObstruction);
#if WIRELESS_LINK
    private static readonly ConcurrentDictionary<Guid, Link> Links = new();
    internal static IReadOnlyCollection<KeyValuePair<Guid, Link>> CurrentLinks => Links.ToArray();

    // Transmission state, independent of any listener: when each link's current transmission began,
    // links suspended by a pause (silent), and stop events (obstruction, disable, unpair) for audio to consume.
    internal sealed record Stop(Guid Id, Scene ServerScene, Vector3D Start, bool Obstruction, long At, bool Cancel = false);
    internal sealed record PendingStart(long At, Scene ServerScene, Vector3D Start, Vector3D End);
    private static readonly ConcurrentDictionary<Guid, PendingStart> Pending = new();
    internal static IReadOnlyCollection<KeyValuePair<Guid, PendingStart>> CurrentPending => Pending.ToArray();
    internal const double StartupSeconds = 2.4;   // power-up peak; WirelessLink activates then
    private const double LoadGraceSeconds = 10;
    private static readonly ConcurrentDictionary<Guid, long> Started = new();
    private static readonly ConcurrentDictionary<Guid, byte> Suspended = new();
    private static readonly ConcurrentQueue<Stop> Stops = new();
    private static readonly ConcurrentDictionary<Guid, long> Restored = new();
    private const double RestoredQuietSeconds = 6;
    private static long _runStart;

    // First unpaused tick after a world attaches; links already transmitting then are "loaded", not "started".
    internal static void NoteRunning(Guid id)
    {
        Suspended.TryRemove(id, out _);
        if (Volatile.Read(ref _runStart) == 0)
            Volatile.Write(ref _runStart, Stopwatch.GetTimestamp());
    }

    internal static bool InLoadGrace
    {
        get
        {
            long run = Volatile.Read(ref _runStart);
            return run != 0 && Stopwatch.GetElapsedTime(run).TotalSeconds < LoadGraceSeconds;
        }
    }

    // Startup (power-up audio running, beam and transfer not yet active). Keeps its first timestamp.
    internal static void BeginStartup(Guid id, Scene scene, Vector3D start, Vector3D end)
    {
        Pending.AddOrUpdate(id, _ => new PendingStart(Stopwatch.GetTimestamp(), scene, start, end),
            (_, old) => old with { ServerScene = scene, Start = start, End = end });
    }

    internal static void CancelStartup(Guid id)
    {
        if (Pending.TryRemove(id, out var pending))
            Enqueue(new Stop(id, pending.ServerScene, pending.Start, false, Stopwatch.GetTimestamp(), Cancel: true));
    }

    internal static double PendingAge(PendingStart pending) => Stopwatch.GetElapsedTime(pending.At).TotalSeconds;

    internal static double ActiveAge(Guid id) =>
        Started.TryGetValue(id, out long at) ? Stopwatch.GetElapsedTime(at).TotalSeconds : 0;

    internal static bool TryDequeueStop(out Stop stop) => Stops.TryDequeue(out stop!);

    private static void Enqueue(Stop stop)
    {
        Stops.Enqueue(stop);
        while (Stops.Count > 32)
            Stops.TryDequeue(out _);
    }

    public static void Publish(Scene scene, Vector3D start, Vector3D end, decimal deliveredMW, decimal inputMW) =>
        Publish(Guid.Empty, scene, start, end, deliveredMW, inputMW);

    internal static void Publish(Guid id, Scene scene, Vector3D start, Vector3D end, decimal deliveredMW,
        decimal inputMW, bool isObstruction = false)
    {
        Suspended.TryRemove(id, out _);
        if (isObstruction)
        {
            if (Started.TryRemove(id, out _))
                Enqueue(new Stop(id, scene, start, true, Stopwatch.GetTimestamp()));
        }
        else if (Pending.TryRemove(id, out var pending))
            Started[id] = pending.At;
        else if (!Started.ContainsKey(id))
        {
            long now = Stopwatch.GetTimestamp();
            long run = Volatile.Read(ref _runStart);
            bool loaded = run != 0 && Stopwatch.GetElapsedTime(run, now).TotalSeconds < LoadGraceSeconds;
            Started[id] = loaded ? now - 3600 * Stopwatch.Frequency : now;
        }
        var link = new Link(scene, start, end, (float)deliveredMW, (float)inputMW, isObstruction);
        if (!Links.TryGetValue(id, out var current) || current != link)
            Links[id] = link;
    }

    internal static void ClearObstruction(Guid id)
    {
        if (Links.TryGetValue(id, out var link) && link.IsObstruction)
            Links.TryRemove(id, out _);
    }

    // A link resumed from a save that cannot be powered straight away shuts down silently: no power-down sound on load.
    internal static void MarkRestored(Guid id) => Restored[id] = Stopwatch.GetTimestamp();

    internal static bool IsVisible(Guid id) => Started.ContainsKey(id);

    // A pause removes the beam silently; the transmission resumes without a new start or stop.
    internal static void Suspend(Guid id)
    {
        if (Started.ContainsKey(id))
            Suspended[id] = 0;
        Links.TryRemove(id, out _);
    }

    internal static void Hide(Guid id)
    {
        Links.TryRemove(id, out var previous);
        if (Suspended.ContainsKey(id))
            return;
        bool quiet = Restored.TryGetValue(id, out long at) && Stopwatch.GetElapsedTime(at).TotalSeconds < RestoredQuietSeconds;
        if (Started.TryRemove(id, out _) && previous is { IsObstruction: false } && !quiet)
            Enqueue(new Stop(id, previous.ServerScene, previous.Start, false, Stopwatch.GetTimestamp()));
    }

    public static void Hide()
    {
        ResetGlows();
        Links.Clear();
        Started.Clear();
        Suspended.Clear();
        Pending.Clear();
        Stops.Clear();
        Restored.Clear();
        Volatile.Write(ref _runStart, 0);
    }

#else
    private static Link? _active;
    internal static Link? Current => Volatile.Read(ref _active) is { IsObstruction: false } link ? link : null;

    public static void Publish(Scene serverScene, Vector3D start, Vector3D end, decimal deliveredMW, decimal inputMW,
        bool isObstruction = false)
    {
        var current = Volatile.Read(ref _active);
        if (current is not null && ReferenceEquals(current.ServerScene, serverScene) &&
            current.Start == start && current.End == end &&
            current.DeliveredMW == (float)deliveredMW && current.InputMW == (float)inputMW &&
            current.IsObstruction == isObstruction)
            return;
        Volatile.Write(ref _active, new Link(serverScene, start, end, (float)deliveredMW, (float)inputMW, isObstruction));
    }

    public static void Hide()
    {
        if (Volatile.Read(ref _active) is not null)
            Volatile.Write(ref _active, null);
    }

#endif

    public static void AfterUpdateTransform(UI3DSessionComponent __instance
#if WIRELESS_LINK
        , RenderContracts ____renderContracts, ClientPlayersSessionComponent ____players
#endif
    )
    {
#if WIRELESS_LINK
        OpticalTracking.Render(__instance.Entity.Scene, ____renderContracts);
        RenderGlows(__instance.Entity.Scene, ____renderContracts);
        foreach (var (id, link) in Links)
        {
            if (Hooks.IsBeamClient(__instance.Entity.Scene, link.ServerScene) && (link.IsObstruction || IsVisible(id)))
                DrawLink(__instance, ____renderContracts, ____players, id, link);
        }
    }

    private static void DrawLink(UI3DSessionComponent __instance, RenderContracts ____renderContracts,
        ClientPlayersSessionComponent ____players, Guid id, Link link)
    {
        var delta = link.End - link.Start;
        if (link.IsObstruction)
        {
            if (Vector3D.Cross(delta, (link.Start + link.End) * 0.5 - __instance.CameraTransform).LengthSquared() >= 1e-10)
            {
                var red = new ColorSRGB((byte)255, (byte)0, (byte)0);
                __instance.DrawLine(link.Start, red, link.End, red, 1.25f);
            }
            return;
        }

        var camera = ____players.LocalPlayerController.CameraSystem.RenderCameraEntity.TryGet<CameraComponent>();
        if (camera is null || camera.Resolution.Y <= 0)
            return;

        var forward = (Vector3D)____renderContracts.GetSettings().CameraTransform.Orientation.GetForward();
        var start = link.Start - __instance.CameraTransform;
        var end = link.End - __instance.CameraTransform;
        double length = delta.Length();
        double startDepth = Vector3D.Dot(start, forward);
        double endDepth = Vector3D.Dot(end, forward);
        double near = camera.NearPlane;
        if (length < 1e-3 || (startDepth < near && endDepth < near))
            return;
        // Distances along the whole TX->RX axis of the drawn (near-clipped) part; the flow phase and texture fade use them.
        double u0 = 0, u1 = length;
        if (startDepth < near)
        {
            double t = (near - startDepth) / (endDepth - startDepth);
            start += (end - start) * t;
            startDepth = near;
            u0 = t * length;
        }
        else if (endDepth < near)
        {
            double t = (near - endDepth) / (startDepth - endDepth);
            end += (start - end) * t;
            endDepth = near;
            u1 = (1 - t) * length;
        }

        // The projected axis determines a screen-plane normal even when the beam crosses the near plane.
        var projected = end / endDepth - start / startDepth;
        var normal = Vector3D.Cross(forward, projected);
        if (normal.LengthSquared() <= 1e-24)
            return;

        CleanBeamSettings.Reload();
        var style = CleanBeamSettings.Style;
        float metresPerPixel = 2f * MathF.Tan(camera.FieldOfView * 0.5f) / camera.Resolution.Y;
        var beam = new Beam(start, end, startDepth, endDepth, (Vector3)Vector3D.Normalize(normal), metresPerPixel,
            u0 / length, u1 / length);
        float boost = IgnitionBoost(id);
        // Static layers, back to front: blue envelope, cyan blend, saturated cyan halo, white-cyan core. Each keeps its
        // pixel half-width far away and its physical radius up close, so the beam reads the same at 2 m and 50 km.
        var envelope = CleanBeamSettings.Envelope;
        var halo = CleanBeamSettings.Tint;
        Layer(__instance, beam, style.GlowWidth, style.EnvelopeRadius, new ColorSRGB(envelope, style.EnvelopeOpacity * boost), 0);
        Layer(__instance, beam, MathF.Sqrt(style.GlowWidth * style.HaloWidth), MathF.Sqrt(style.EnvelopeRadius * style.HaloRadius),
            new ColorSRGB(Mix(envelope, halo), 0.6f * style.EnvelopeOpacity * boost), 0);
        Layer(__instance, beam, style.HaloWidth, style.HaloRadius, new ColorSRGB(halo, style.HaloOpacity * boost), 0.3f);
        Layer(__instance, beam, style.CoreWidth, style.CoreRadius,
            new ColorSRGB(CleanBeamSettings.CoreColor, Math.Min(1f, style.CoreBrightness * boost)), 0.5f);
        DrawPlasma(__instance, beam, link.Start - __instance.CameraTransform, delta / length, length, style, boost);
#else
        var link = Volatile.Read(ref _active);
        if (link is null || !Hooks.IsBeamClient(__instance.Entity.Scene, link.ServerScene))
            return;
        var delta = link.End - link.Start;
        // The game builds a camera-facing ribbon. Looking exactly along it has no usable normal.
        if (Vector3D.Cross(delta, (link.Start + link.End) * 0.5 - __instance.CameraTransform).LengthSquared() < 1e-10)
            return;

        float intensity = Math.Clamp(link.DeliveredMW / (float)BatteryTransfer.FixtureInputMW, 0f, 1f);
        // The native UI3D material provides emissivity. Layer wider, dimmer
        // ribbons underneath the steady core to approximate a soft halo.
        var outer = new ColorSRGB(0.02f, 0.62f, 1f, 0.04f * intensity);
        var middle = new ColorSRGB(0.03f, 0.71f, 1f, 0.09f * intensity);
        var inner = new ColorSRGB(0.07f, 0.83f, 1f, 0.19f * intensity);
        var core = new ColorSRGB(0.35f, 0.97f, 1f, intensity);
        __instance.DrawLine(link.Start, outer, link.End, outer, 6.0f);
        __instance.DrawLine(link.Start, middle, link.End, middle, 4.0f);
        __instance.DrawLine(link.Start, inner, link.End, inner, 2.5f);
        __instance.DrawLine(link.Start, core, link.End, core, 1.1f);
#endif
    }
#if WIRELESS_LINK
    // Plasma bands: lateral centre and half-width (fractions of PlasmaWidth), scroll wavelength (m, x PlasmaScale),
    // speed factor (x PlasmaSpeed), duty of the native soft-dash wave (>1: gentle swell, <1: separate wisps), alpha.
    // Two broad slow bodies plus six thin wisps with unrelated wavelengths and speeds, so they drift through each other.
    private static readonly (float Centre, float Width, float Wavelength, float Speed, float Duty, float Alpha)[] PlasmaBands =
    [
        (0f, 1.00f, 17f, 0.55f, 1.8f, 0.40f), (0f, 0.55f, 9.5f, 0.85f, 1.4f, 0.50f),
        (-0.52f, 0.30f, 7.3f, 1.00f, 0.85f, 0.55f), (0.47f, 0.28f, 11.1f, 1.15f, 0.80f, 0.55f),
        (-0.21f, 0.22f, 5.7f, 1.35f, 0.75f, 0.65f), (0.24f, 0.24f, 13.3f, 0.90f, 0.85f, 0.60f),
        (-0.74f, 0.24f, 8.6f, 0.70f, 0.80f, 0.40f), (0.71f, 0.22f, 6.4f, 1.25f, 0.80f, 0.40f),
    ];
    // Piece boundaries (m along the axis from the point nearest the camera): short pieces near the camera keep the
    // pixel/physical width blend accurate, long ones far away; the last ends at the plasma range.
    private static readonly double[] PlasmaSteps = [3, 9, 25, 60, 140, 300, 650, 1400, 3000];

    // Camera-relative, near-clipped beam. U0/U1: drawn part as fractions of the whole TX->RX length.
    private readonly record struct Beam(Vector3D Start, Vector3D End, double StartDepth, double EndDepth,
        Vector3 Perpendicular, float MetresPerPixel, double U0, double U1)
    {
        // Offset in width units: pixels far away, minScale metres per unit close up.
        internal Vector3 At(float t, float offset, float minScale, out float u, out float scale)
        {
            double depth = StartDepth + (EndDepth - StartDepth) * t;
            scale = Math.Max((float)depth * MetresPerPixel, minScale);
            u = (float)(U0 + (U1 - U0) * t);
            return (Vector3)(Start + (End - Start) * t) + Perpendicular * (offset * scale);
        }
    }

    private static ColorSRGB Mix(ColorSRGB a, ColorSRGB b) =>
        new((a.R + b.R) / 510f, (a.G + b.G) / 510f, (a.B + b.B) / 510f, 1f);

    // Soft band: per-vertex alpha falls from the centre (flat for `shoulder` of the width) to transparent edges; the
    // native UI3D material squares alpha, so the falloff is smooth. Split where pixel width meets the physical radius.
    private static void Layer(UI3DSessionComponent renderer, in Beam beam, float width, float radius, ColorSRGB color,
        float shoulder)
    {
        if (color.A == 0) return;
        float minScale = radius / width;
        double split = (minScale / beam.MetresPerPixel - beam.StartDepth) / (beam.EndDepth - beam.StartDepth);
        if (split is > 0 and < 1)
        {
            Band(renderer, beam, 0, (float)split, width, minScale, color, shoulder);
            Band(renderer, beam, (float)split, 1, width, minScale, color, shoulder);
        }
        else
            Band(renderer, beam, 0, 1, width, minScale, color, shoulder);
    }

    private static void Band(UI3DSessionComponent renderer, in Beam beam, float ta, float tb, float width, float minScale,
        ColorSRGB color, float shoulder)
    {
        var clear = new ColorSRGB(color, 0f);
        float inner = width * shoulder;
        Quad(renderer, beam, ta, tb, -width, -inner, minScale, clear, color);
        if (shoulder > 0)
            Quad(renderer, beam, ta, tb, -inner, inner, minScale, color, color);
        Quad(renderer, beam, ta, tb, inner, width, minScale, color, clear);
    }

    private static void Quad(UI3DSessionComponent renderer, in Beam beam, float ta, float tb, float low, float high,
        float minScale, ColorSRGB lowColor, ColorSRGB highColor)
    {
        // Solid shading fades where a texture coordinate nears 0 or 1: v stays 0.5 (vertex alpha softens the edges),
        // u runs 0..1 over the whole TX->RX beam, so only the true beam ends are antialiased.
        var material = new Vector2(1f, 1f);
        var p0 = beam.At(ta, low, minScale, out float u0, out _);
        var p1 = beam.At(tb, low, minScale, out float u1, out _);
        var p2 = beam.At(tb, high, minScale, out _, out _);
        var p3 = beam.At(ta, high, minScale, out _, out _);
        renderer.DrawQuad(
            p0, lowColor, new Vector2(u0, 0.5f), material,
            p1, lowColor, new Vector2(u1, 0.5f), material,
            p2, highColor, new Vector2(u1, 0.5f), material,
            p3, highColor, new Vector2(u0, 0.5f), material,
            1f, shadeType: UI3DSessionComponent.ShadeType.Solid);
    }

    // Plasma: soft bands inside the halo whose brightness is the native UI3D soft-dash wave (Dashed shading) on a u
    // coordinate scrolled TX->RX every frame, i.e. animated UV flow without textures. Each band has a transverse alpha
    // gradient and spans whole beam pieces (no per-wisp geometry). Only within PlasmaRange of the camera, fading out
    // toward it; beyond, the static layers carry the beam. Cost is bounded (<= 2 x PlasmaSteps pieces x 8 bands x 2).
    private static void DrawPlasma(UI3DSessionComponent renderer, in Beam beam, Vector3D tx, Vector3D axis, double length,
        CleanBeamSettings.Settings style, float boost)
    {
        if (style.PlasmaOpacity <= 0)
            return;
        double range = style.PlasmaRange;
        double uc = Math.Clamp(-Vector3D.Dot(tx, axis), 0, length);
        double h = (tx + axis * uc).Length();
        if (h >= range)
            return;
        double reach = Math.Sqrt(range * range - h * h);
        double lo = beam.U0 * length, hi = beam.U1 * length;
        Span<double> cuts = stackalloc double[2 * PlasmaSteps.Length + 3];
        int count = 0;
        for (int i = PlasmaSteps.Length; i >= -1; i--)   // from uc - reach up to uc
            Cut(cuts, ref count, uc - (i == PlasmaSteps.Length ? reach : i < 0 ? 0 : Math.Min(PlasmaSteps[i], reach)), lo, hi);
        for (int i = 0; i <= PlasmaSteps.Length; i++)
            Cut(cuts, ref count, uc + (i == PlasmaSteps.Length ? reach : Math.Min(PlasmaSteps[i], reach)), lo, hi);
        if (count < 2)
            return;
        double time = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        double reference = Math.Floor(cuts[0]);
        float minScale = style.PlasmaRadius / style.PlasmaWidth;
        var color = CleanBeamSettings.Plasma;
        foreach (var band in PlasmaBands)
        {
            double wavelength = band.Wavelength * style.PlasmaScale;
            // Pattern value at u is wave((u - speed * time) / wavelength): it travels toward RX. Kept small for float.
            double phase = (reference - style.PlasmaSpeed * band.Speed * time) / wavelength;
            phase -= Math.Floor(phase);
            float alpha = style.PlasmaOpacity * band.Alpha * boost;
            float centre = band.Centre * style.PlasmaWidth, half = band.Width * style.PlasmaWidth;
            for (int i = 1; i < count; i++)
            {
                double ua = cuts[i - 1], ub = cuts[i];
                var a = new ColorSRGB(color, alpha * PlasmaFade(ua, uc, h, range));
                var b = new ColorSRGB(color, alpha * PlasmaFade(ub, uc, h, range));
                float ta = (float)((ua / length - beam.U0) / (beam.U1 - beam.U0));
                float tb = (float)((ub / length - beam.U0) / (beam.U1 - beam.U0));
                float xa = (float)((ua - reference) / wavelength + phase), xb = (float)((ub - reference) / wavelength + phase);
                PlasmaQuad(renderer, beam, ta, tb, xa, xb, centre - half, centre, minScale, false, a, b, band.Duty, half);
                PlasmaQuad(renderer, beam, ta, tb, xa, xb, centre, centre + half, minScale, true, a, b, band.Duty, half);
            }
        }
    }

    private static void Cut(Span<double> cuts, ref int count, double u, double lo, double hi)
    {
        u = Math.Clamp(u, lo, hi);
        if (count == 0 || u > cuts[count - 1] + 1e-3)
            cuts[count++] = u;
    }

    // 1 near the camera, 0 at PlasmaRange (smooth over the outer 35 %).
    internal static float PlasmaFade(double u, double uc, double h, double range)
    {
        double x = Math.Clamp((range - Math.Sqrt(h * h + (u - uc) * (u - uc))) / (0.35 * range), 0, 1);
        return (float)(x * x * (3 - 2 * x));
    }

    // Half of a plasma band, from `low` to `high` (width units); the centre line is at `high` (outerHigh false) or at
    // `low` (outerHigh true). Colour fades to clear at the outer edge; v = distance from the centre line in metres per
    // pixel, which the native constant-width falloff turns into pixels (thickness = the widest half-width in pixels).
    private static void PlasmaQuad(UI3DSessionComponent renderer, in Beam beam, float ta, float tb, float xa, float xb,
        float low, float high, float minScale, bool outerHigh, ColorSRGB a, ColorSRGB b, float duty, float half)
    {
        var p0 = beam.At(ta, low, minScale, out _, out float sa);
        var p1 = beam.At(tb, low, minScale, out _, out float sb);
        var p2 = beam.At(tb, high, minScale, out _, out _);
        var p3 = beam.At(ta, high, minScale, out _, out _);
        float pixelsA = sa / Math.Max(1e-6f, (float)(beam.StartDepth + (beam.EndDepth - beam.StartDepth) * ta) * beam.MetresPerPixel);
        float pixelsB = sb / Math.Max(1e-6f, (float)(beam.StartDepth + (beam.EndDepth - beam.StartDepth) * tb) * beam.MetresPerPixel);
        var material = new Vector2(1f, half * Math.Max(pixelsA, pixelsB));
        var clearA = new ColorSRGB(a, 0f);
        var clearB = new ColorSRGB(b, 0f);
        // Edge vertices: v = +-scale (the outer edge); centre vertices: v = 0.
        float vLowA = outerHigh ? 0 : -sa, vLowB = outerHigh ? 0 : -sb, vHighA = outerHigh ? sa : 0, vHighB = outerHigh ? sb : 0;
        renderer.DrawQuad(
            p0, outerHigh ? a : clearA, new Vector2(xa, vLowA), material,
            p1, outerHigh ? b : clearB, new Vector2(xb, vLowB), material,
            p2, outerHigh ? clearB : b, new Vector2(xb, vHighB), material,
            p3, outerHigh ? clearA : a, new Vector2(xa, vHighA), material,
            duty, shadeType: UI3DSessionComponent.ShadeType.Dashed);
    }
#endif
}
