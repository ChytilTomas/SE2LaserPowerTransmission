using System.Collections.Concurrent;
using System.Collections.Immutable;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Render;
using Keen.VRage.Core.Model;
using Keen.VRage.Core.Render.Materials;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Materials;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal enum LightState { Off, Red, Amber, Green, Cyan, RedBlink }

/// <summary>
/// TX/RX status light. The model's light part uses the native EmissiveOff material (no glow); this swaps it for the
/// native EmissiveRed/EmissiveGreen, the mod's amber emissive or the TX cyan lens material through the block renderer,
/// like the stock indicator components do, and on the plugin-rendered optics and yoke models.
/// </summary>
internal static class StatusIndicators
{
    private static readonly StringId Part = StringId.Get("EmissiveOff");
    // The lamps of the base in the intact, fractured and damaged model; a name a model lacks has no effect.
    private static readonly StringId[] BaseParts =
    [
        Part, .. from piece in OpticalTracking.BasePieces from section in new[] { "", "_Pod", "_Cover" } select StringId.Get($"{piece}{section}-EmissiveOff"),
    ];
    private static readonly Dictionary<LightState, Guid> Materials = new()
    {
        [LightState.Red] = new("a68b9acc-bcaa-4023-9a26-10df67be55ca"),
        [LightState.Green] = new("78f2cbaa-112e-4068-99e7-c146d4da58f2"),
        [LightState.Amber] = new("b7a2c9d4-5e11-4f0a-9c3e-0a1f6d2e8b71"),
        [LightState.Cyan] = new("417793f6-0053-418a-a615-374fc2b698af"),   // LaserPowerCyanLens
    };
    // Keyed by the server block's id; the client scene's block object has another id, so lookups use the world position.
    private static readonly ConcurrentDictionary<Guid, (Vector3D Position, LightState State)> States = new();
    private static readonly Dictionary<(LightState, Guid), DictionaryReader<ResourceHandle<ModelAsset>, ImmutableArray<MeshPartMaterialPair>>?> Cache = new();
    private static bool _logged;

    internal static void Set(Guid endpoint, Vector3D position, LightState state, string why = "")
    {
        var old = States.TryGetValue(endpoint, out var previous) ? previous.State : LightState.Off;
        States[endpoint] = (position, state);
        if (old != state) Log.Write($"Status light {endpoint:N}: {old} -> {state} ({why}).");
    }

    /// <summary>Drop lights of endpoints that no longer exist (a stale entry could match a new block at the same position).</summary>
    internal static void Retain(IReadOnlyCollection<Guid> live)
    {
        if (States.Count == live.Count) return;
        var set = live as ICollection<Guid> ?? live.ToHashSet();
        foreach (var key in States.Keys)
            if (!set.Contains(key)) States.TryRemove(key, out _);
    }

    internal static LightState Get(Vector3D position)
    {
        foreach (var entry in States.Values)
            if ((entry.Position - position).LengthSquared() < 1)
                // Unpowered blinks red like the stock landing gear: 0.5 s on, 0.5 s off, in step for every block.
                return entry.State == LightState.RedBlink
                    ? Environment.TickCount64 / 500 % 2 == 0 ? LightState.Red : LightState.Off
                    : entry.State;
        return LightState.Off;
    }

    internal static void Apply(BlockRenderComponent render, Guid[] models, LightState state)
    {
        try
        {
            var map = Replacements(state, models);
            render.SetMaterialReplacements(typeof(StatusIndicators), map);
            Log.Write($"Status light applied: {state}, replacement {(map is null ? "none" : "set")}.");
        }
        catch (Exception e)
        {
            if (_logged) return;
            _logged = true;
            Log.Write($"Status light update failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Same swap on a plugin-rendered subpart model (optics, yoke).</summary>
    internal static void Apply(ModelEntity model, LightState state)
    {
        try
        {
            if (Material(state) is { } material) model.SetMaterial(Part, material);
            else model.ResetMaterial(Part);
        }
        catch (Exception e)
        {
            if (_logged) return;
            _logged = true;
            Log.Write($"Status light update failed: {e.GetType().Name}: {e.Message}");
        }
    }

    private static MaterialDefinition? Material(LightState state)
    {
        if (!Materials.TryGetValue(state, out var id)) return null;
        if (Singleton<DefinitionManager>.Instance.TryGetDefinition<MaterialDefinition>(id, out var material)) return material;
        Log.Write($"Status light material {id} is not loaded.");
        return null;
    }

    private static DictionaryReader<ResourceHandle<ModelAsset>, ImmutableArray<MeshPartMaterialPair>>? Replacements(LightState state, Guid[] models)
    {
        if (!Materials.ContainsKey(state)) return null;
        if (Cache.TryGetValue((state, models[0]), out var cached)) return cached;
        DictionaryReader<ResourceHandle<ModelAsset>, ImmutableArray<MeshPartMaterialPair>>? result = null;
        if (Material(state) is { } material)
        {
            ImmutableArray<MeshPartMaterialPair> lamps = [.. BaseParts.Select(part => new MeshPartMaterialPair(part, material))];
            result = models.ToDictionary(model => new ResourceHandle<ModelAsset>(model), _ => lamps);
        }
        // Only cache a resolved material so a late definition load still works.
        if (result is not null) Cache[(state, models[0])] = result;
        return result;
    }
}
