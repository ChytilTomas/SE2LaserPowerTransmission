using System.Reflection;
using System.Text.Json;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.RuntimeSystems.CoreScenes;
using Keen.VRage.Core;
using Keen.VRage.Library.Utils;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Scenes;
using SE2Core;
using SE2LaserPowerTransmission.Electrical;

namespace SE2LaserPowerTransmission.Game;

[FeatureDeclarations]
internal static class Hooks
{
    private static PauseManager? _serverPause;
    private static Session? _clientSession;
#if !NATIVE_CONSUMER_TRACE && !WIRELESS_LINK
    private static FieldInfo? _itemsConfiguration;
    private static BatteryTransfer? _transfer;
#endif

    public static void Declare()
    {
#if NATIVE_CONSUMER_TRACE
        Feature.Define("Native transmitter trace (ledger disabled)", NativeConsumerTrace.Declare);
#else
#if WIRELESS_LINK
        var electrical = Feature.Define("Wireless native link", feature =>
        {
            WirelessLink.Declare(feature);
            OpticalTracking.Declare(feature);
            feature.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(AfterSceneTick), args: [typeof(bool)]);
        });
        // A feature of its own: a fault in it must not switch off the link.
        Feature.Define("Damage and marks on moving parts", OpticalTracking.DeclareHits, electrical);
#if DIRECTIONAL_POWER
        // The fail-closed watchdog is not a feature: FundedLink.InstallSafety patches it directly after install.
        FundedLink.LinkFeature = electrical;
#endif
#else
        var electrical = Feature.Define("Battery-to-battery transfer", feature =>
        {
            _itemsConfiguration = feature.NeedField(typeof(ResourceContainerInventoryComponent), "_items");
            using var config = typeof(Hooks).Assembly.GetManifestResourceStream("LaserPowerTransmission.balance.json")
                ?? throw new InvalidOperationException("Embedded balance.json is missing.");
            var limits = JsonSerializer.Deserialize<Limits>(config, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            }) ?? throw new InvalidOperationException("Embedded balance.json is invalid.");
            _transfer = new BatteryTransfer(limits, _itemsConfiguration);
            feature.Postfix(typeof(Scene), "Tick", typeof(Hooks), nameof(AfterSceneTick), args: [typeof(bool)]);
        });
#endif
        Feature.Define("Laser beam", feature =>
        {
#if WIRELESS_LINK
            feature.NeedField(typeof(UI3DSessionComponent), "_renderContracts");
            feature.NeedField(typeof(UI3DSessionComponent), "_players");
#endif
            feature.Postfix(typeof(UI3DSessionComponent), "UpdateTransform", typeof(LaserBeam),
                nameof(LaserBeam.AfterUpdateTransform), args: []);
        }, electrical);
        Feature.Define("Laser positional audio", LinkAudio.Declare, electrical);
#endif
    }

    // Publish the exact server scene's pause manager from the engine thread.
    public static void PublishWorld()
    {
        var client = Sessions.Client;
        var server = client is null ? null : Sessions.Server;
        if (server is not null && ReferenceEquals(Volatile.Read(ref _serverPause)?.Scene, server.Scene) &&
            ReferenceEquals(Volatile.Read(ref _clientSession), client))
            return;

        Detach();
        if (server is null || Singleton<VRageCore>.Instance.Engine?.Scene?.UserObject is not GameCoreScene coreScene)
            return;

        foreach (var entity in coreScene.Entities)
        {
            var world = entity.TryGet<WorldSessionComponent>();
            if (world is not null && ReferenceEquals(world.OwnedSession, server))
            {
                Volatile.Write(ref _clientSession, client);
                Volatile.Write(ref _serverPause, world.Pause);
                return;
            }
        }
    }

    public static void Detach()
    {
        Volatile.Write(ref _clientSession, null);
#if NATIVE_CONSUMER_TRACE
        var previous = Interlocked.Exchange(ref _serverPause, null);
        if (previous is not null)
            NativeConsumerTrace.OnWorldDetached(previous.Scene);
#else
        Volatile.Write(ref _serverPause, null);
#endif
#if WIRELESS_LINK
        OpticalTracking.Reset();
#endif
        LaserBeam.Hide();
        LinkAudio.Stop();
    }

    public static bool IsAudioClient(Scene scene) => ReferenceEquals(Volatile.Read(ref _clientSession)?.Scene, scene);

    public static bool IsOpticsClient(Scene clientScene, Scene serverScene) =>
        ReferenceEquals(Volatile.Read(ref _clientSession)?.Scene, clientScene) &&
        ReferenceEquals(Volatile.Read(ref _serverPause)?.Scene, serverScene);

    public static bool IsBeamClient(Scene clientScene, Scene serverScene) =>
        ReferenceEquals(Volatile.Read(ref _clientSession)?.Scene, clientScene) &&
        Volatile.Read(ref _serverPause) is { IsPaused: false } pause &&
        ReferenceEquals(pause.Scene, serverScene);

#if NATIVE_CONSUMER_TRACE
    public static bool IsTraceServer(Scene scene, out bool paused)
    {
        var pause = Volatile.Read(ref _serverPause);
        paused = pause?.IsPaused ?? true;
        return pause is not null && ReferenceEquals(pause.Scene, scene) &&
            scene.UserObject is Session server && !server.IsUnloading;
    }
#endif

#if DIRECTIONAL_POWER
    /// <summary>The published server scene on its DCS thread (same checks as the settlement postfix).</summary>
    internal static bool TryServer(Scene scene, out Session server, out bool paused)
    {
        var pause = Volatile.Read(ref _serverPause);
        paused = pause?.IsPaused ?? true;
        if (pause is not null && ReferenceEquals(scene, pause.Scene) && scene.UserObject is Session session &&
            !session.IsUnloading && scene.IsCurrentThreadDCS())
        {
            server = session;
            return true;
        }
        server = null!;
        return false;
    }
#endif

#if !NATIVE_CONSUMER_TRACE
    private static void AfterSceneTick(Scene __instance)
    {
#if WIRELESS_LINK
        if (IsAudioClient(__instance) && __instance.IsCurrentThreadDCS())
            OpticalTracking.UpdateClientColliders(__instance);
#endif
        var pause = Volatile.Read(ref _serverPause);
        if (pause is not null && ReferenceEquals(__instance, pause.Scene) &&
            __instance.UserObject is Session server && !server.IsUnloading && __instance.IsCurrentThreadDCS())
        {
#if WIRELESS_LINK
            WirelessLink.Tick(server, pause.IsPaused);
#else
            _transfer?.Tick(server, pause.IsPaused);
#endif
        }
    }
#endif
}
