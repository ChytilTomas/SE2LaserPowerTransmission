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

    internal sealed record Settings(float WidthScale = 1f, float Brightness = 1f,
        float Red = 0.16f, float Green = 0.88f, float Blue = 1f);

    internal static Settings Style { get; private set; } = new();

    internal static void Declare(Feature feature)
    {
        _finishDefinition = feature.NeedMethod(typeof(ParticleEffectDefinition), "PostInit", args: []) as MethodInfo;
        var path = Path.Combine(Path.GetDirectoryName(typeof(WelderBeamParticles).Assembly.Location)!, "beam.json");
        if (File.Exists(path))
            Style = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? throw new InvalidOperationException("beam.json is empty.");
        if (!Valid(Style.WidthScale, 0.25f, 4f) || !Valid(Style.Brightness, 0.1f, 2f) ||
            !Valid(Style.Red, 0f, 1f) || !Valid(Style.Green, 0f, 1f) || !Valid(Style.Blue, 0f, 1f))
            throw new InvalidOperationException("beam.json contains an invalid width, brightness or RGB value.");
    }

    private static bool Valid(float value, float min, float max) => float.IsFinite(value) && value >= min && value <= max;

    internal static void Draw(LaserBeam.Link? link)
    {
        if (_failed || (_shown is { } current && link is not null &&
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
        float scale = 0.035f * Style.WidthScale;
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
                    ParticleAspectRatio = length / (40f * scale),
                    ColorMultiplier = new ColorSRGB(Style.Red, Style.Green, Style.Blue, Math.Min(1f, Style.Brightness)),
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
