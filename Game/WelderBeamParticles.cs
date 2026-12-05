using System.Globalization;
#if WIRELESS_LINK
using System.Reflection;
using System.Text.Json;
using Keen.VRage.Core;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

// Draw-hook state only. The server publishes the same immutable link used by the audio.
internal static class WelderBeamParticles
{
    private static readonly Guid StockWeld = new("7997df9a-2471-4b62-9e24-03a279eba075");
    private static readonly Guid MiddleRay = new("437e066b-7635-423f-9f7d-e86154cda175");
    private static readonly Guid WirelessRay = new("c99bd6d6-f919-4d51-97c9-52d78215b987");
    private static MethodInfo? _finishDefinition;
    private static ParticleEffectDefinition? _definition;
    private static (RootEntity Root, ParticleEffectEntity Effect) _forward;
    private static (RootEntity Root, ParticleEffectEntity Effect) _backward;
    private static LaserBeam.Link? _shown;
    private static bool _failed;

    private static string? _settingsPath;
    private static long _nextPoll;
    private static DateTime _lastWrite;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    internal sealed record Settings(string CoreRgb = "#F0FAFF", string ParticlePreset = "electric blue",
        string? ParticleRgb = null, float CoreWidth = 1.65f, float CoreBrightness = 0.46f,
        float ParticleWidth = 1.45f, float ParticleBrightness = 1f, bool EndpointGlow = true);

    internal static Settings Style { get; private set; } = new();
    internal static ColorSRGB CoreColor { get; private set; } = Rgb("#F0FAFF", 0.46f);
    internal static ColorSRGB ParticleColor { get; private set; } = Rgb("#2979FF", 1f);

    internal static void Declare(Feature feature)
    {
        _finishDefinition = feature.NeedMethod(typeof(ParticleEffectDefinition), "PostInit", args: []) as MethodInfo;
        _settingsPath = Path.Combine(Path.GetDirectoryName(typeof(WelderBeamParticles).Assembly.Location)!, "beam.json");
    }

    private static bool Reload()
    {
        if (_settingsPath is null || Environment.TickCount64 < _nextPoll)
            return false;
        _nextPoll = Environment.TickCount64 + 750;
        try
        {
            var write = File.GetLastWriteTimeUtc(_settingsPath);
            if (write == _lastWrite || !File.Exists(_settingsPath))
                return false;
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath), JsonOptions)
                ?? throw new JsonException("Beam settings are empty.");
            _lastWrite = write;
            if (!Valid(settings.CoreWidth, 0.5f, 8f) || !Valid(settings.ParticleWidth, 0.25f, 4f) ||
                !Valid(settings.CoreBrightness, 0.02f, 1f) || !Valid(settings.ParticleBrightness, 0.02f, 1f))
                throw new FormatException("Invalid width or brightness.");
            var core = Rgb(settings.CoreRgb, settings.CoreBrightness);
            var particle = Rgb(settings.ParticleRgb ?? Preset(settings.ParticlePreset), settings.ParticleBrightness);
            bool particlesChanged = ParticleColor != particle || Style.ParticleWidth != settings.ParticleWidth;
            Style = settings;
            CoreColor = core;
            ParticleColor = particle;
            Log.Write("Wireless beam settings loaded.");
            return particlesChanged;
        }
        catch (IOException) { return false; }
        catch (Exception ex) when (ex is JsonException or FormatException or UnauthorizedAccessException)
        {
            _lastWrite = File.GetLastWriteTimeUtc(_settingsPath);
            Log.Write($"Wireless beam kept previous settings: {ex.Message}");
            return false;
        }
    }

    private static string Preset(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "electric cyan" => "#00D9FF",
        "electric blue" => "#2979FF",
        "violet" => "#9D48FF",
        "emerald green" => "#00E898",
        "amber" => "#FFAC32",
        "crimson" => "#FF304F",
        _ => throw new FormatException($"Unknown particle preset '{name}'."),
    };

    private static ColorSRGB Rgb(string? hex, float opacity)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            throw new FormatException("Beam RGB values must use #RRGGBB.");
        return new ColorSRGB((value >> 16) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f, opacity);
    }

    private static bool Valid(float value, float min, float max) => float.IsFinite(value) && value >= min && value <= max;

    internal static void Draw(LaserBeam.Link? link)
    {
        bool particlesChanged = Reload();
        if (_failed || (!particlesChanged && _shown is { } current && link is not null &&
            ReferenceEquals(link.ServerScene, current.ServerScene) && link.Start == current.Start && link.End == current.End))
            return;

        try
        {
            Clear();
            if (link is null || _finishDefinition is null)
                return;
            _definition ??= CreateDefinition();
            var delta = link.End - link.Start;
            float length = (float)delta.Length();
            if (!float.IsFinite(length) || length <= 0f)
                return;
            var direction = (Vector3)(delta / length);
            _forward = Spawn(link.Start, direction, length, _definition);
            _backward = Spawn(link.End, -direction, length, _definition);
            _shown = link;
            Log.Write("Wireless beam started native welder middle-ray particles.");
        }
        catch (Exception ex)
        {
            _failed = true;
            Clear();
            Log.Write($"Wireless welder particles unavailable; continuous core retained: {ex.GetBaseException().Message}");
        }
    }

    private static ParticleEffectDefinition CreateDefinition()
    {
        if (!Singleton<DefinitionManager>.Instance.TryGetDefinition<ParticleEffectDefinition>(StockWeld, out var stock))
            throw new InvalidOperationException("Stock welder visual definition is unavailable.");
        var ray = stock.ParticleEmitters.Single(emitter => emitter.Definition.Guid == MiddleRay);
        ray.Parameters.GlobalScaleFactor = 1f;
        var builder = new ParticleEffectDefinitionObjectBuilder
        {
            Guid = WirelessRay,
            EffectDuration = stock.EffectDuration,
            IsLooping = true,
            EffectMaxDistance = 250f,
            ParticleEmitters = new() { ray },
            ParticleLight = new(),
        };
        var definition = new ParticleEffectDefinition();
        definition.Init(builder);
        _finishDefinition!.Invoke(definition, null);
        return definition;
    }

    private static (RootEntity, ParticleEffectEntity) Spawn(Vector3D start, Vector3 direction, float length,
        ParticleEffectDefinition definition)
    {
        // Stock ray runs along local +X, starts at -10 and uses a 10–20 radius over its lifetime.
        // The shader extrudes by twice that radius along +X. Scale width and length independently.
        float scale = 0.035f * Style.ParticleWidth;
        var transform = new WorldTransform(start + (Vector3D)direction * (10f * scale),
            Quaternion.CreateFromTwoVectors(Vector3.Right, direction));
        var renderer = RenderEngineComponent.Instance.RenderContracts;
        var root = renderer.CreateRootEntity("Wireless welder ray", transform);
        try
        {
            var effect = renderer.CreateParticleEffectEntity("Wireless welder ray", WorldTransform.Identity, definition,
                new ParticleEffectUserParameters
                {
                    EmitterScaleMultiplier = scale,
                    ParticleAspectRatio = Math.Min(60_000f, length / (40f * scale)),
                    ColorMultiplier = ParticleColor,
                }, root);
            return (root, effect);
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    private static void Clear()
    {
        _shown = null;
        Dispose(ref _forward);
        Dispose(ref _backward);
    }

    private static void Dispose(ref (RootEntity Root, ParticleEffectEntity Effect) visual)
    {
        if (!visual.Effect.IsValid)
            return;
        var previous = visual;
        visual = default;
        previous.Effect.StopEmitting(killParticles: true);
        previous.Effect.Dispose();
        previous.Root.Dispose();
    }
}
#endif
