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
    private static readonly Guid StockFilament = new("6f260ee3-efed-4a10-bed8-1651d4f75eaf");
    private static readonly Guid WirelessFilament = new("fb1093b6-dab6-46ce-9723-0cc6c6d15b24");
    private const float TargetSegmentMetres = 7f;
    private const int MaximumSegments = 12;
    private static MethodInfo? _finishDefinition;
    private static ParticleEffectDefinition? _definition;
    private static ParticleEffectDefinition? _filament;
    private static Quaternion _filamentLocalRotation;
    private static readonly List<(RootEntity Root, ParticleEffectEntity Effect)> Visuals = new(MaximumSegments * 3);
    private static LaserBeam.Link? _shown;
    private static bool _failed;

    private static string? _settingsPath;
    private static long _nextPoll;
    private static DateTime _lastWrite;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    internal sealed record Settings(string CoreRgb = "#F0FAFF", string ParticlePreset = "electric blue",
        string? ParticleRgb = null, float CoreWidth = 2.5f, float CoreBrightness = 0.88f,
        float ParticleWidth = 1.45f, float ParticleBrightness = 1f, float ParticleAnimationSpeed = 1f);

    internal static Settings Style { get; private set; } = new();
    internal static ColorSRGB CoreColor { get; private set; } = Rgb("#F0FAFF", 0.88f);
    internal static ColorSRGB ParticleColor { get; private set; } = Rgb("#40BFFF", 1f);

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
                !Valid(settings.CoreBrightness, 0.02f, 1f) || !Valid(settings.ParticleBrightness, 0.02f, 1f) || !Valid(settings.ParticleAnimationSpeed, 0.25f, 4f))
                throw new FormatException("Invalid width, brightness or animation speed.");
            var core = Rgb(settings.CoreRgb, settings.CoreBrightness);
            var particle = Rgb(settings.ParticleRgb ?? Preset(settings.ParticlePreset), settings.ParticleBrightness);
            bool particlesChanged = ParticleColor != particle || Style.ParticleWidth != settings.ParticleWidth ||
                Style.ParticleAnimationSpeed != settings.ParticleAnimationSpeed;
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
        "electric blue" => "#40BFFF",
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
            _definition ??= CreateDefinition(MiddleRay, WirelessRay);
            _filament ??= CreateDefinition(StockFilament, WirelessFilament);
            var delta = link.End - link.Start;
            double length = delta.Length();
            if (!double.IsFinite(length) || length <= 0)
                return;
            var axis = delta / length;
            var direction = Vector3.Normalize((Vector3)axis);
            var forward = BeamFrame(direction);
            var backward = BeamFrame(-direction);
            // Undo the built-in local quad rotation. All filaments share the same world frame.
            var filament = forward * Quaternion.Conjugate(_filamentLocalRotation);
            int count = Math.Clamp((int)Math.Ceiling(length / TargetSegmentMetres), 1, MaximumSegments);
            double inset = Math.Min(0.06, length * 0.01);
            double step = (length - 2 * inset) / count;
            for (int i = 0; i < count; i++)
            {
                double start = inset + i * step;
                double end = inset + (i + 1) * step;
                // The two native rays overlap within each section. Sections meet at
                // one boundary so adjacent sections never double the glow there.
                SpawnRay(link.Start + axis * start, forward, (float)step, _definition);
                SpawnRay(link.Start + axis * end, backward, (float)step, _definition);
                SpawnFilament(link.Start + axis * ((start + end) * 0.5), filament, (float)step, _filament);
            }
            _shown = link;
            Log.Write($"Wireless beam started {count} aligned welder sections ({Visuals.Count} emitters).");
        }
        catch (Exception ex)
        {
            _failed = true;
            Clear();
            Log.Write($"Wireless welder particles unavailable; continuous core retained: {ex.GetBaseException().Message}");
        }
    }

    private static ParticleEffectDefinition CreateDefinition(Guid stockEmitter, Guid instanceId)
    {
        if (!Singleton<DefinitionManager>.Instance.TryGetDefinition<ParticleEffectDefinition>(StockWeld, out var stock))
            throw new InvalidOperationException("Stock welder visual definition is unavailable.");
        var ray = stock.ParticleEmitters.Single(emitter => emitter.Definition.Guid == stockEmitter);
        if (stockEmitter == StockFilament)
        {
            // Match the native shader's row-vector Rx * Rz * Ry order.
            var angle = ray.Definition.EmissionParameters.RotationAngle * (MathF.PI / 180f);
            _filamentLocalRotation = Quaternion.CreateFromAxisAngle(Vector3.Up, angle.Y) *
                Quaternion.CreateFromAxisAngle(Vector3.Backward, angle.Z) *
                Quaternion.CreateFromAxisAngle(Vector3.Right, angle.X);
        }
        ray.Parameters.GlobalScaleFactor = 1f;
        var builder = new ParticleEffectDefinitionObjectBuilder
        {
            Guid = instanceId,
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

    private static Quaternion BeamFrame(Vector3 axis)
    {
        var reference = MathF.Abs(Vector3.Dot(axis, Vector3.Up)) < 0.95f ? Vector3.Up : Vector3.Backward;
        var forward = Vector3.Normalize(Vector3.Cross(reference, axis));
        var up = Vector3.Cross(axis, forward);
        return Quaternion.CreateFromOrthonormalBasis(forward, up, axis);
    }

    private static void SpawnRay(Vector3D start, Quaternion orientation, float length, ParticleEffectDefinition definition)
    {
        // The middle ray starts at local -10 X and extrudes up to 40 units along +X.
        // Match GPU half precision before undoing the origin offset.
        float scale = (float)(Half)(0.035f * Style.ParticleWidth);
        float aspect = FloorHalf(Math.Min(60_000f, length / (40f * scale)));
        var offset = orientation * new Vector3(-10f * scale, 0f, 0f);
        Spawn(new WorldTransform(start - (Vector3D)offset, orientation), definition, scale, aspect, 1f);
    }

    private static void SpawnFilament(Vector3D midpoint, Quaternion orientation, float length,
        ParticleEffectDefinition definition)
    {
        // After cancelling its tilt the stock quad's long axis is local X.
        // Keep its full 20-unit length strictly inside its section.
        float scale = FloorHalf(length * 0.98f / 20f);
        var offset = orientation * (new Vector3(8f, 2f, -1.5f) * scale);
        var transform = new WorldTransform(midpoint - (Vector3D)offset, orientation);
        Spawn(transform, definition, scale, (0.14f * Style.ParticleWidth) / scale, Style.ParticleAnimationSpeed);
    }

    private static float FloorHalf(float value)
    {
        var packed = (Half)value;
        return (float)packed <= value ? (float)packed
            : (float)BitConverter.UInt16BitsToHalf((ushort)(BitConverter.HalfToUInt16Bits(packed) - 1));
    }

    private static void Spawn(WorldTransform transform, ParticleEffectDefinition definition,
        float scale, float aspect, float animationSpeed)
    {
        var renderer = RenderEngineComponent.Instance.RenderContracts;
        var root = renderer.CreateRootEntity("Wireless welder ray", transform);
        try
        {
            var effect = renderer.CreateParticleEffectEntity("Wireless welder ray", WorldTransform.Identity, definition,
                new ParticleEffectUserParameters
                {
                    EmitterScaleMultiplier = scale,
                    ParticleAspectRatio = aspect,
                    ColorMultiplier = ParticleColor,
                    SpreadsheetAnimationSpeedMultiplier = animationSpeed,
                }, root);
            Visuals.Add((root, effect));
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
        while (Visuals.Count > 0)
        {
            var (root, effect) = Visuals[^1];
            Visuals.RemoveAt(Visuals.Count - 1);
            if (effect.IsValid)
            {
                effect.StopEmitting(killParticles: true);
                effect.Dispose();
            }
            root.Dispose();
        }
    }
}
#endif
