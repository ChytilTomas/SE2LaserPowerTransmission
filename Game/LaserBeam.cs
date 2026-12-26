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
    internal sealed record Link(Scene ServerScene, Vector3D Start, Vector3D End, float DeliveredMW, float InputMW, bool IsObstruction,
        Vector3 Normal = default, long BlockedAt = 0);   // the last two: obstructions only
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
    private const int LoadGraceTicks = 600;   // 10 s of play; real time also runs while the game stands still after loading
    private static readonly ConcurrentDictionary<Guid, long> Started = new();
    private static readonly ConcurrentDictionary<Guid, byte> Suspended = new();
    private static readonly ConcurrentQueue<Stop> Stops = new();
    private static readonly ConcurrentDictionary<Guid, long> Restored = new();
    private const double RestoredQuietSeconds = 6;
    private static int _runTicks;

    internal static void NoteRunning(Guid id) => Suspended.TryRemove(id, out _);

    // Once per unpaused server tick after a world attaches; links that connect in the first ones are "loaded", not "started".
    internal static void NoteTick() => Interlocked.Increment(ref _runTicks);

    internal static bool InLoadGrace
    {
        get
        {
            int ticks = Volatile.Read(ref _runTicks);
            return ticks is > 0 and < LoadGraceTicks;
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
        decimal inputMW, bool isObstruction = false, Vector3 normal = default)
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
            Started[id] = InLoadGrace ? now - 3600 * Stopwatch.Frequency : now;
        }
        Links.TryGetValue(id, out var current);
        var link = new Link(scene, start, end, (float)deliveredMW, (float)inputMW, isObstruction, normal,
            !isObstruction ? 0 : current is { IsObstruction: true } ? current.BlockedAt : Stopwatch.GetTimestamp());
        if (current != link)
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
        Volatile.Write(ref _runTicks, 0);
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
        var camera = ____players.LocalPlayerController.CameraSystem.RenderCameraEntity.TryGet<CameraComponent>();
        if (camera is null || camera.Resolution.Y <= 0)
            return;
        var orientation = ____renderContracts.GetSettings().CameraTransform.Orientation;
        var view = new View(orientation.GetForward(), orientation.GetRight(), orientation.GetUp(), camera.NearPlane,
            2 * Math.Tan(camera.FieldOfView * 0.5) / camera.Resolution.Y);
        foreach (var link in Links.Values)
            if (link.IsObstruction && Hooks.IsBeamClient(__instance.Entity.Scene, link.ServerScene))
                DrawGuide(__instance, view, link.Start - __instance.CameraTransform, link.End - __instance.CameraTransform, link.Normal,
                    Stopwatch.GetElapsedTime(link.BlockedAt).TotalSeconds);
        lock (Glows)
            foreach (var g in Glows.Values)
                if (g.Scene is { } scene && Hooks.IsBeamClient(__instance.Entity.Scene, scene))
                    DrawPrecision(__instance, view, g.Start - __instance.CameraTransform, g.End - __instance.CameraTransform, g.Phase);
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
}
