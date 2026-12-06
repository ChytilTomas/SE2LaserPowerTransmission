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

    // Eight filaments per lens spiral inward on the lens face; length, brightness and speed follow the charge level.
    internal static void Draw(UI3DSessionComponent ui)
    {
        double time = Environment.TickCount64 / 1000.0;
        foreach (var f in Frames)
        {
            if (f.Level < 0.05f || (f.Centre - ui.CameraTransform).LengthSquared() > 90 * 90)
                continue;
            for (int i = 0; i < 8; i++)
            {
                double phase = i / 8.0 + time * (0.35 + 0.5 * f.Level);
                double p = phase - Math.Floor(phase);                 // 0 = outer rim, 1 = at the lens
                double twist = i * Math.PI / 4 + time * 0.8 + p * 0.9;
                double r1 = 0.27 - 0.22 * p, r0 = r1 + 0.05 + 0.03 * f.Level;
                float a = Math.Clamp(f.Level, 0f, 1f) * (float)Math.Sin(p * Math.PI) * 0.4f;
                if (a < 0.01f) continue;
                var radial = f.Right * Math.Cos(twist) + f.Up * Math.Sin(twist);
                var colour = new ColorSRGB(0.25f, 0.85f, 1f, a);
                var tip = new ColorSRGB(0.6f, 0.95f, 1f, a);
                ui.DrawLine(f.Centre + radial * r0, colour, f.Centre + radial * r1, tip, 1.1f);
            }
        }
    }
}
#endif
