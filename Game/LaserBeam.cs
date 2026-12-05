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
        var current = Volatile.Read(ref _active);
        if (current is not null && ReferenceEquals(current.ServerScene, serverScene) &&
            current.Start == start && current.End == end &&
            current.DeliveredMW == (float)deliveredMW && current.InputMW == (float)inputMW)
            return;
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
        if (!visible || link is null)
            return;

        var delta = link.End - link.Start;
#if WIRELESS_LINK
        CleanBeamSettings.Reload();
        var style = CleanBeamSettings.Style;
        var core = CleanBeamSettings.CoreColor;
        var tint = CleanBeamSettings.Tint;
        var outerTint = new ColorSRGB((byte)64, (byte)217, (byte)255);
        var start = link.Start;
        var end = link.End;
        if (Vector3D.Cross(delta, (start + end) * 0.5 - __instance.CameraTransform).LengthSquared() < 1e-10)
        {
            var axis = Math.Abs(delta.X) < 0.9 * delta.Length() ? Vector3D.Right : Vector3D.Up;
            var cross = Vector3D.Normalize(Vector3D.Cross(delta, axis)) * 0.07;
            var position = (start - __instance.CameraTransform).LengthSquared() <
                (end - __instance.CameraTransform).LengthSquared() ? start : end;
            start = position - cross;
            end = position + cross;
        }

        // Layer soft, antialiased native ribbons into a steady bloom profile.
        // Every layer follows the same endpoints as the unchanged core.
        DrawHaloLayer(__instance, start, end, outerTint, style.GlowWidth, 0.025f * style.CoreBrightness);
        DrawHaloLayer(__instance, start, end, outerTint, 0.84f * style.GlowWidth, 0.045f * style.CoreBrightness);
        DrawHaloLayer(__instance, start, end, outerTint, 0.70f * style.GlowWidth, 0.075f * style.CoreBrightness);
        DrawHaloLayer(__instance, start, end, tint, 0.56f * style.GlowWidth, 0.105f * style.CoreBrightness);
        DrawHaloLayer(__instance, start, end, tint, 0.43f * style.GlowWidth, 0.14f * style.CoreBrightness);
        DrawHaloLayer(__instance, start, end, tint, Math.Max(style.CoreWidth, 0.31f * style.GlowWidth),
            0.19f * style.CoreBrightness);
        __instance.DrawLine(start, core, end, core, style.CoreWidth);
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
#if WIRELESS_LINK
    private static void DrawHaloLayer(UI3DSessionComponent renderer, Vector3D start, Vector3D end,
        ColorSRGB tint, float width, float opacity)
    {
        var color = new ColorSRGB(tint, opacity);
        renderer.DrawLine(start, color, end, color, width);
    }
#endif
}
