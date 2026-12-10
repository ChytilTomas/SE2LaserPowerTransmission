#if WIRELESS_LINK
using System.Diagnostics;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

// Endpoint glow: one native point light with the mod's lens flare (TX: LaserPowerBeamFlare, RX: LaserPowerRxFlare, both
// Veronica-made copies of vanilla SmallFlareDefinitionBlue) on the beam axis just in front of the optical anchor the
// beam core starts and ends at (TX lens centre, RX collector optic centre). The TX light charges with the power-up audio, flashes on ignition and settles;
// the RX light only shines while the beam lands. Both fade briefly after the beam is cut.
internal static partial class LaserBeam
{
    private sealed class Glow
    {
        internal RootEntity TxRoot, RxRoot;
        internal PointLightEntity TxLight, RxLight;
        internal Vector3D TxPos, RxPos;
        internal float Tx, Rx, TxSent = -1, RxSent = -1, FadeTx, FadeRx, Boost = 1;
        internal FlareDefinition? TxFlareSent, RxFlareSent;
        internal long Frame, Ignited, FadeStart;
        internal bool Active;
    }

    private static readonly Dictionary<Guid, Glow> Glows = new();
    private static readonly List<Guid> Expired = new();
    private static readonly Guid TxFlareId = new("333d5bda-9b29-4f3a-91c4-c36127754d95");
    private static readonly Guid RxFlareId = new("2f304707-d858-4d35-a163-87657e5caab3");
    private static FlareDefinition? _txFlareBase, _rxFlareBase, _txFlare, _rxFlare;
    private static int _flareVersion = -1;
    private static bool _flareMissingLogged, _flareScaleFailed;
    // Flare size and intensity have private setters: beam.json multipliers go on a clone (same Guid, so the renderer's
    // flare entry is replaced), built only when the settings change.
    private static readonly PropertyInfo? FlareSize = typeof(FlareDefinition).GetProperty(nameof(FlareDefinition.Size));
    private static readonly PropertyInfo? FlareIntensity = typeof(FlareDefinition).GetProperty(nameof(FlareDefinition.Intensity));
    private static long _frame;

    // beam.json txLight/rxLight: native ion thruster light 6-60, welder 40, interior light 60.
    private const float ChargeLevel = 0.9f, SteadyLevel = 0.55f, FlashSeconds = 0.35f, ResidualSeconds = 0.35f;
    private static readonly ColorLinear TxColor = new(0.55f, 0.9f, 1f);
    private static readonly ColorLinear RxColor = new(0.12f, 0.65f, 1f);

    private static void RenderGlows(Scene clientScene, RenderContracts render)
    {
        long now = Stopwatch.GetTimestamp();
        CleanBeamSettings.Reload();
        var style = CleanBeamSettings.Style;
        lock (Glows)
        {
            long frame = ++_frame;
            RefreshFlares(style);
            foreach (var (id, link) in Links)
            {
                if (link.IsObstruction || !IsVisible(id) || !Hooks.IsBeamClient(clientScene, link.ServerScene))
                    continue;
                var g = Touch(id, frame, link.Start, link.End);
                if (!g.Active)
                {
                    g.Active = true;
                    // Fresh activation flashes; a link that was loaded or resumed comes back at its steady glow.
                    g.Ignited = ActiveAge(id) < StartupSeconds + 0.5 ? now : 0;
                }
                float t = g.Ignited == 0 ? float.MaxValue : (float)Stopwatch.GetElapsedTime(g.Ignited, now).TotalSeconds;
                float flash = t < FlashSeconds ? Square(1 - t / FlashSeconds) : 0;
                g.Tx = SteadyLevel + (1 - SteadyLevel) * flash;
                g.Rx = t < 0.12f ? t / 0.12f : 1;
                g.Boost = 1 + 0.4f * flash;
            }
            foreach (var (id, pending) in Pending)
            {
                if (!Hooks.IsBeamClient(clientScene, pending.ServerScene) || IsVisible(id))
                    continue;
                var g = Touch(id, frame, pending.Start, pending.End);
                g.Active = false;
                float x = Math.Clamp((float)(PendingAge(pending) / StartupSeconds), 0, 1);
                g.Tx = ChargeLevel * x * x * (3 - 2 * x);
                g.Rx = 0;
                g.Boost = 1;
            }
            foreach (var (id, g) in Glows)
            {
                if (g.Frame != frame)
                {
                    if (g.FadeStart == 0)
                        (g.FadeStart, g.FadeTx, g.FadeRx, g.Active) = (now, g.Tx, g.Rx, false);
                    float f = (float)Stopwatch.GetElapsedTime(g.FadeStart, now).TotalSeconds / ResidualSeconds;
                    if (f >= 1)
                    {
                        Dispose(g);
                        Expired.Add(id);
                        continue;
                    }
                    g.Tx = g.FadeTx * Square(1 - f);
                    g.Rx = g.FadeRx * Square(1 - f);
                }
                Apply(render, ref g.TxRoot, ref g.TxLight, ref g.TxSent, ref g.TxFlareSent, g.TxPos, g.Tx, TxColor * style.TxLight, _txFlare);
                Apply(render, ref g.RxRoot, ref g.RxLight, ref g.RxSent, ref g.RxFlareSent, g.RxPos, g.Rx, RxColor * style.RxLight, _rxFlare);
            }
            foreach (var id in Expired)
                Glows.Remove(id);
            Expired.Clear();
        }
    }

    private static float Square(float x) => x * x;

    private static Glow Touch(Guid id, long frame, Vector3D start, Vector3D end)
    {
        if (!Glows.TryGetValue(id, out var g))
            Glows[id] = g = new Glow();
        // Same axis as the beam core; offsets move light and flare just off the optic so its surface does not occlude them.
        var style = CleanBeamSettings.Style;
        var axis = end - start;
        double length = axis.Length();
        var direction = length > 1e-6 ? axis / length : Vector3D.Zero;
        double tx = Math.Min(style.TxOffset, length * 0.25), rx = Math.Min(style.RxOffset, length * 0.25);
        g.TxPos = start + direction * tx;
        g.RxPos = end - direction * rx;
        g.Frame = frame;
        g.FadeStart = 0;
        return g;
    }

    private static float IgnitionBoost(Guid id)
    {
        lock (Glows)
            return Glows.TryGetValue(id, out var g) ? g.Boost : 1;
    }

    private static void Apply(RenderContracts render, ref RootEntity root, ref PointLightEntity light, ref float sent,
        ref FlareDefinition? flareSent, Vector3D position, float level, ColorLinear peak, FlareDefinition? flare)
    {
        if (level < 0.004f)
        {
            if (light.IsValid && sent != 0)
            {
                light.SetParameters(peak * 0f);
                sent = 0;
            }
            return;
        }
        if (!root.IsValid)
        {
            root = render.CreateRootEntity("Laser beam glow", new WorldTransform(position, Quaternion.Identity));
            light = render.CreatePointLightEntity("Laser beam glow", peak * level, RelativeTransform.Identity, root,
                flareDefinition: flare, castShadows: false);
            (sent, flareSent) = (level, flare);
            return;
        }
        root.UpdateTransform(new WorldTransform(position, Quaternion.Identity));
        if (MathF.Abs(level - sent) > 0.004f || !ReferenceEquals(flare, flareSent))
        {
            light.SetParameters(peak * level, flare);
            (sent, flareSent) = (level, flare);
        }
    }

    private static void RefreshFlares(CleanBeamSettings.Settings style)
    {
        if (_flareVersion == CleanBeamSettings.Version)
            return;
        _flareVersion = CleanBeamSettings.Version;
        _txFlareBase ??= Find(TxFlareId);
        _rxFlareBase ??= Find(RxFlareId);
        _txFlare = Scaled(_txFlareBase, style.TxFlareSize, style.TxFlareBrightness);
        _rxFlare = Scaled(_rxFlareBase, style.RxFlareSize, style.RxFlareBrightness);
        foreach (var g in Glows.Values)   // light intensities may have changed: resend
            g.TxSent = g.RxSent = -1;
    }

    private static FlareDefinition? Find(Guid id)
    {
        if (Singleton<DefinitionManager>.Instance.TryGetDefinition<FlareDefinition>(id, out var flare))
            return flare;
        if (!_flareMissingLogged)
            Log.Write($"Beam glow flare {id} is not loaded; endpoint lights run without it.");
        _flareMissingLogged = true;
        return null;
    }

    private static FlareDefinition? Scaled(FlareDefinition? flare, float size, float brightness)
    {
        if (flare is null || (size == 1 && brightness == 1) || _flareScaleFailed)
            return flare;
        try
        {
            var clone = flare.DeepClone();
            FlareSize!.SetValue(clone, flare.Size * size);
            FlareIntensity!.SetValue(clone, flare.Intensity * brightness);
            return clone;
        }
        catch (Exception e)
        {
            _flareScaleFailed = true;
            Log.Write($"Beam flare scaling unavailable ({e.GetType().Name}); using the content flare size.");
            return flare;
        }
    }

    private static void Dispose(Glow g)
    {
        if (g.TxLight.IsValid) g.TxLight.Dispose();
        if (g.RxLight.IsValid) g.RxLight.Dispose();
        if (g.TxRoot.IsValid) g.TxRoot.Dispose();
        if (g.RxRoot.IsValid) g.RxRoot.Dispose();
    }

    private static void ResetGlows()
    {
        lock (Glows)
        {
            foreach (var g in Glows.Values)
                Dispose(g);
            Glows.Clear();
            _flareMissingLogged = false;
            _txFlareBase = _rxFlareBase = _txFlare = _rxFlare = null;
            _flareVersion = -1;
        }
    }
}
#endif
