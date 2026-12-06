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

internal static class LaserBeam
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
    internal const float OperatingGlow = 0.6f;
    private const double FlashSeconds = 0.25, DecaySeconds = 0.4;
    private sealed record Fade(long At, float From);
    private static readonly ConcurrentDictionary<Guid, long> Activated = new();
    private static readonly ConcurrentDictionary<Guid, Fade> Fades = new();
    private const double LoadGraceSeconds = 10;
    private static readonly ConcurrentDictionary<Guid, long> Started = new();
    private static readonly ConcurrentDictionary<Guid, byte> Suspended = new();
    private static readonly ConcurrentQueue<Stop> Stops = new();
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
        Fades.TryRemove(id, out _);
        Pending.AddOrUpdate(id, _ => new PendingStart(Stopwatch.GetTimestamp(), scene, start, end),
            (_, old) => old with { ServerScene = scene, Start = start, End = end });
    }

    internal static void CancelStartup(Guid id)
    {
        if (Pending.TryRemove(id, out var pending))
            Enqueue(new Stop(id, pending.ServerScene, pending.Start, false, Stopwatch.GetTimestamp(), Cancel: true));
        Fades.TryRemove(id, out _);
    }

    // TX lens glow level 0..1: charging ramp while pending, ignition flash then steady glow once active,
    // a 0.4 s decay after a stop. A cancelled startup has no decay.
    internal static float GlowLevel(Guid id)
    {
        if (Pending.TryGetValue(id, out var pending))
        {
            double t = Math.Clamp(PendingAge(pending) / StartupSeconds, 0, 1);
            return (float)(t * t * (3 - 2 * t)) * 0.85f;
        }
        if (Started.ContainsKey(id))
        {
            if (Activated.TryGetValue(id, out long at) && Stopwatch.GetElapsedTime(at).TotalSeconds is var s && s < FlashSeconds)
                return (float)(1 + (OperatingGlow - 1) * (s / FlashSeconds));
            return OperatingGlow;
        }
        if (Fades.TryGetValue(id, out var fade))
        {
            double s = Stopwatch.GetElapsedTime(fade.At).TotalSeconds;
            if (s < DecaySeconds)
                return fade.From * (float)(1 - s / DecaySeconds);
            Fades.TryRemove(id, out _);
        }
        return 0;
    }

    private static void StartFade(Guid id)
    {
        Fades[id] = new Fade(Stopwatch.GetTimestamp(), GlowLevel(id));
        Activated.TryRemove(id, out _);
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
            if (Started.ContainsKey(id))
                StartFade(id);
            if (Started.TryRemove(id, out _))
                Enqueue(new Stop(id, scene, start, true, Stopwatch.GetTimestamp()));
        }
        else if (Pending.TryRemove(id, out var pending))
        {
            Started[id] = pending.At;
            Activated[id] = Stopwatch.GetTimestamp();
        }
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
        if (Started.ContainsKey(id))
            StartFade(id);
        if (Started.TryRemove(id, out _) && previous is { IsObstruction: false })
            Enqueue(new Stop(id, previous.ServerScene, previous.Start, false, Stopwatch.GetTimestamp()));
    }

    public static void Hide()
    {
        Links.Clear();
        Started.Clear();
        Suspended.Clear();
        Pending.Clear();
        Activated.Clear();
        Fades.Clear();
        Stops.Clear();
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
        LensGlow.Draw(__instance, ____renderContracts);
        foreach (var (id, link) in Links)
        {
            if (Hooks.IsBeamClient(__instance.Entity.Scene, link.ServerScene) && (link.IsObstruction || IsVisible(id)))
                DrawLink(__instance, ____renderContracts, ____players, link);
        }
    }

    private static void DrawLink(UI3DSessionComponent __instance, RenderContracts ____renderContracts,
        ClientPlayersSessionComponent ____players, Link link)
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
        double startDepth = Vector3D.Dot(start, forward);
        double endDepth = Vector3D.Dot(end, forward);
        double near = camera.NearPlane;
        if (startDepth < near && endDepth < near)
            return;
        if (startDepth < near)
        {
            start += (end - start) * ((near - startDepth) / (endDepth - startDepth));
            startDepth = near;
        }
        else if (endDepth < near)
        {
            end += (start - end) * ((near - endDepth) / (startDepth - endDepth));
            endDepth = near;
        }

        // The projected axis determines a screen-plane normal even when the beam crosses the near plane.
        var projected = end / endDepth - start / startDepth;
        var normal = Vector3D.Cross(forward, projected);
        if (normal.LengthSquared() <= 1e-24)
            return;
        var perpendicular = (Vector3)Vector3D.Normalize(normal);
        float metresPerPixel = 2f * MathF.Tan(camera.FieldOfView * 0.5f) / camera.Resolution.Y;
        var ribbon = new Ribbon((Vector3)start, (Vector3)end, perpendicular,
            (float)startDepth * metresPerPixel, (float)endDepth * metresPerPixel);

        CleanBeamSettings.Reload();
        var style = CleanBeamSettings.Style;
        var tint = CleanBeamSettings.Tint;
        var outerTint = new ColorSRGB((byte)64, (byte)217, (byte)255);
        float glow = style.CoreBrightness;
        ribbon.Draw(__instance, new ColorSRGB(outerTint, 0.025f * glow), style.GlowWidth);
        ribbon.Draw(__instance, new ColorSRGB(outerTint, 0.045f * glow), 0.84f * style.GlowWidth);
        ribbon.Draw(__instance, new ColorSRGB(outerTint, 0.075f * glow), 0.70f * style.GlowWidth);
        ribbon.Draw(__instance, new ColorSRGB(tint, 0.105f * glow), 0.56f * style.GlowWidth);
        ribbon.Draw(__instance, new ColorSRGB(tint, 0.14f * glow), 0.43f * style.GlowWidth);
        ribbon.Draw(__instance, new ColorSRGB(tint, 0.19f * glow), Math.Max(style.CoreWidth, 0.31f * style.GlowWidth));
        ribbon.Draw(__instance, CleanBeamSettings.CoreColor, style.CoreWidth);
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
    private readonly record struct Ribbon(Vector3 Start, Vector3 End, Vector3 Perpendicular,
        float StartScale, float EndScale)
    {
        internal void Draw(UI3DSessionComponent renderer, ColorSRGB color, float width)
        {
            var startOffset = Perpendicular * (width * StartScale);
            var endOffset = Perpendicular * (width * EndScale);
            var material = new Vector2(1f, width);
            renderer.DrawQuad(
                Start - startOffset, color, new Vector2(0f, -StartScale), material,
                End - endOffset, color, new Vector2(1f, -EndScale), material,
                End + endOffset, color, new Vector2(1f, EndScale), material,
                Start + startOffset, color, new Vector2(0f, StartScale), material,
                1f, shadeType: UI3DSessionComponent.ShadeType.SolidConstantWidth);
        }
    }
#endif
}
