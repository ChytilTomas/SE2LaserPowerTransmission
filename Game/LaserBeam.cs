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
        bool visible = link is not null && Hooks.IsBeamClient(__instance.Entity.Scene, link.ServerScene);
#if WIRELESS_LINK
        WelderBeamParticles.Draw(visible ? link : null);
#endif
        if (!visible || link is null)
            return;

        var delta = link.End - link.Start;
#if WIRELESS_LINK
        var style = WelderBeamParticles.Style;
        var core = WelderBeamParticles.CoreColor;
        var halo = new ColorSRGB(core.R, core.G, core.B, 0.14f * style.CoreBrightness);
        if (Vector3D.Cross(delta, (link.Start + link.End) * 0.5 - __instance.CameraTransform).LengthSquared() < 1e-10)
        {
            // End-on, draw a short cross section so the core remains visible.
            var axis = Math.Abs(delta.X) < 0.9 * delta.Length() ? Vector3D.Right : Vector3D.Up;
            var cross = Vector3D.Normalize(Vector3D.Cross(delta, axis)) * (0.025 * style.CoreWidth);
            var position = (link.Start - __instance.CameraTransform).LengthSquared() <
                (link.End - __instance.CameraTransform).LengthSquared() ? link.Start : link.End;
            __instance.DrawLine(position - cross, halo, position + cross, halo, 3f * style.CoreWidth);
            __instance.DrawLine(position - cross, core, position + cross, core, style.CoreWidth);
            return;
        }

        __instance.DrawLine(link.Start, halo, link.End, halo, 2.3f * style.CoreWidth);
        __instance.DrawLine(link.Start, core, link.End, core, style.CoreWidth);
        if (style.EndpointGlow)
        {
            var fade = new ColorSRGB(core.R, core.G, core.B, 0f);
            var glow = new ColorSRGB(core.R, core.G, core.B, 0.24f * style.CoreBrightness);
            var inset = delta / delta.Length() * 0.28;
            __instance.DrawLine(link.Start, glow, link.Start + inset, fade, 6f * style.CoreWidth);
            __instance.DrawLine(link.End - inset, fade, link.End, glow, 6f * style.CoreWidth);
        }
#else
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
