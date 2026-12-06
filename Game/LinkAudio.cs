using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using FMOD;
using FMOD.Studio;
using Keen.VRage.Audio;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.GameSystems.Audio;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal static class LinkAudio
{
    private sealed record Endpoint(string Event, float RangeMetres, float Volume, float LowPitch, float HighPitch);
    private sealed record Settings(Endpoint Transmitter, Endpoint Receiver, float SmoothingSeconds, float FadeOutSeconds);
    private static readonly object Gate = new();
#if WIRELESS_LINK
    private static readonly Dictionary<Guid, (Voice Transmitter, Voice Receiver)> Voices = new();
#else
    private static readonly Voice Transmitter = new();
    private static readonly Voice Receiver = new();
#endif
    private static Settings? _settings;
    private static FieldInfo? _nativeInstance;
    private static Scene? _scene;
    private static long _lastTick;

    public static void Declare(Feature feature)
    {
        _nativeInstance = feature.NeedField(typeof(AudioEventInstance), "_fmodInstance");
        var assembly = typeof(LinkAudio).Assembly;
        string? directory = Path.GetDirectoryName(assembly.Location);
        string? path = directory is null ? null : Path.Combine(directory, "audio.json");
        using var config = File.Exists(path) ? File.OpenRead(path!)
            : assembly.GetManifestResourceStream("LaserPowerTransmission.audio.json")
                ?? throw new InvalidOperationException("Missing audio settings.");
        _settings = JsonSerializer.Deserialize<Settings>(config,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Invalid audio.json settings.");
        if (_settings is not null &&
            (!Valid(_settings.Transmitter) || !Valid(_settings.Receiver) ||
            _settings.SmoothingSeconds is < 0.02f or > 5f || _settings.FadeOutSeconds is < 0.02f or > 5f))
            throw new InvalidOperationException("Invalid audio.json settings.");
        feature.Postfix(typeof(Scene), "Tick", typeof(LinkAudio), nameof(AfterClientTick), args: [typeof(bool)]);
    }

    private static bool Valid(Endpoint endpoint) =>
        endpoint is not null && !string.IsNullOrWhiteSpace(endpoint.Event) &&
        endpoint.RangeMetres is > 0f and <= 100f && endpoint.Volume is >= 0f and <= 1f &&
        endpoint.LowPitch is >= 0.5f and <= 2f && endpoint.HighPitch is >= 0.5f and <= 2f;

    private static void AfterClientTick(Scene __instance)
    {
        if (_settings is not { } settings || !Hooks.IsAudioClient(__instance))
            return;

        lock (Gate)
        {
            if (!Hooks.IsAudioClient(__instance) || __instance.UserObject is not Session session)
                return;
            if (session.IsUnloading)
            {
                Clear();
                return;
            }
            if (!ReferenceEquals(_scene, __instance))
            {
                Clear();
                _scene = __instance;
            }
            if (session.ExternalServices.TryGet<IAudioManager>() is not { IsLoaded: true } manager)
            {
                Clear();
                return;
            }

            long now = Stopwatch.GetTimestamp();
            float elapsed = _lastTick == 0 ? 1f / 60f : Math.Min(0.1f, (float)Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds);
            _lastTick = now;
            try
            {
#if WIRELESS_LINK
                var links = LaserBeam.CurrentLinks;
                foreach (var (id, link) in links)
                {
                    if (link.IsObstruction || !Hooks.IsBeamClient(__instance, link.ServerScene))
                        continue;
                    if (!Voices.TryGetValue(id, out var voices))
                        Voices.Add(id, voices = (new Voice(), new Voice()));
                    voices.Transmitter.Update(manager, settings.Transmitter, link.Start, link.InputMW, elapsed, settings);
                    voices.Receiver.Update(manager, settings.Receiver, link.End, link.DeliveredMW, elapsed, settings);
                }
                foreach (var (id, voices) in Voices)
                {
                    if (links.Any(item => item.Key == id && !item.Value.IsObstruction &&
                        Hooks.IsBeamClient(__instance, item.Value.ServerScene)))
                        continue;
                    voices.Transmitter.Update(manager, settings.Transmitter, default, 0f, elapsed, settings);
                    voices.Receiver.Update(manager, settings.Receiver, default, 0f, elapsed, settings);
                    if (voices.Transmitter.IsQuiet && voices.Receiver.IsQuiet)
                    {
                        voices.Transmitter.Reset();
                        voices.Receiver.Reset();
                        Voices.Remove(id);
                    }
                }
#else
                var link = LaserBeam.Current;
                if (link is null || !Hooks.IsBeamClient(__instance, link.ServerScene))
                {
                    Transmitter.Update(manager, settings.Transmitter, default, 0f, elapsed, settings);
                    Receiver.Update(manager, settings.Receiver, default, 0f, elapsed, settings);
                    return;
                }

                Transmitter.Update(manager, settings.Transmitter, link.Start, link.InputMW, elapsed, settings);
                Receiver.Update(manager, settings.Receiver, link.End, link.DeliveredMW, elapsed, settings);
#endif
            }
            catch
            {
                Clear();
                throw;
            }
        }
    }

    public static void Stop()
    {
        lock (Gate)
            Clear();
    }

    private static void Clear()
    {
#if WIRELESS_LINK
        foreach (var voices in Voices.Values)
        {
            voices.Transmitter.Reset();
            voices.Receiver.Reset();
        }
        Voices.Clear();
#else
        Transmitter.Reset();
        Receiver.Reset();
#endif
        _scene = null;
        _lastTick = 0;
    }

    private sealed class Voice
    {
        private IAudioEventInstance3D? _voice;
        private EventInstance _native;
        private AudioEvent _event;
        private bool _resolved;
        private bool _usable;
        private float _volume;
        private float _pitch;

        public bool IsQuiet => _voice is null;

        public void Update(IAudioManager manager, Endpoint config, Vector3D position,
            float powerMW, float elapsed, Settings settings)
        {
            if (_voice?.IsInvalid == true)
                Release();

            float power = Math.Clamp(powerMW / (float)BatteryTransfer.FixtureInputMW, 0f, 1f);
            float gain = 0f;
            if (power > 0f && config.Volume > 0f)
            {
                double distance = manager.GetDistanceToListener(new WorldTransform(position));
                float proximity = Math.Clamp(1f - (float)(distance / config.RangeMetres), 0f, 1f);
                gain = config.Volume * power * proximity * proximity;
            }

            if (_voice is null)
            {
                if (gain <= 0.0001f || !Resolve(manager, config))
                    return;
                _voice = manager.CreateAudioEventInstance3D(_event);
                if (_voice.IsInvalid)
                {
                    Release();
                    _usable = false;
                    Log.Write($"Laser audio could not create {config.Event}.");
                    return;
                }
                if (_nativeInstance?.GetValue(_voice) is not EventInstance native || !native.isValid())
                {
                    Release();
                    _usable = false;
                    Log.Write($"Laser audio native pitch handle unavailable for {config.Event}.");
                    return;
                }
                _native = native;
                _voice.UpdatePosition(position);
                _voice.SetVolume(0f);
                _pitch = config.LowPitch;
                _native.setPitch(_pitch);
                _voice.Play();
            }

            if (power > 0f)
                _voice.UpdatePosition(position);
            float seconds = gain > 0f ? settings.SmoothingSeconds : settings.FadeOutSeconds;
            float blend = 1f - MathF.Exp(-elapsed / seconds);
            _volume += (gain - _volume) * blend;
            float targetPitch = config.LowPitch + (config.HighPitch - config.LowPitch) * power;
            _pitch += (targetPitch - _pitch) * blend;
            if (gain == 0f && _volume <= 0.001f)
            {
                Release();
                return;
            }
            _voice.SetVolume(_volume);
            _native.setPitch(_pitch);
        }

        private bool Resolve(IAudioManager manager, Endpoint config)
        {
            if (_resolved)
                return _usable;
            _resolved = true;
            foreach (var candidate in manager.AudioEvents)
            {
                if (candidate.Path != config.Event)
                    continue;
                if (manager.GetEventDescription(candidate) is { } description &&
                    description.isOneshot(out bool oneShot) == RESULT.OK && !oneShot &&
                    description.is3D(out bool spatial) == RESULT.OK && spatial)
                {
                    _event = candidate;
                    _usable = true;
                    Log.Write($"Laser audio verified native 3D loop {config.Event}.");
                }
                break;
            }
            if (!_usable)
                Log.Write($"Laser audio requires a loaded native 3D loop: {config.Event}.");
            return _usable;
        }

        public void Reset()
        {
            Release();
            _resolved = false;
            _usable = false;
        }

        private void Release()
        {
            var voice = _voice;
            _voice = null;
            _native = default;
            _volume = 0f;
            if (voice is null)
                return;
            try { voice.Stop(fadeOut: false); }
            finally { voice.Dispose(); }
        }
    }
}
