using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;

namespace SE2LaserPowerTransmission.Game;

internal static class LaserBeam
{
    internal sealed record Link(Scene ServerScene, Vector3D Start, Vector3D End, float DeliveredMW, float InputMW);
    private static Link? _active;
    internal static Link? Current => Volatile.Read(ref _active);

    public static void Publish(Scene serverScene, Vector3D start, Vector3D end, decimal deliveredMW, decimal inputMW)
    {
        Volatile.Write(ref _active, new Link(serverScene, start, end, (float)deliveredMW, (float)inputMW));
    }

    public static void Hide()
    {
        if (Volatile.Read(ref _active) is not null)
            Volatile.Write(ref _active, null);
    }

    public static void AfterUpdateTransform(UI3DSessionComponent __instance)
    {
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
    }
}
