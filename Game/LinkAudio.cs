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
    private sealed record Endpoint(string Event, float RangeMetres, float Volume, float LowPitch, float HighPitch,
        string? Loop = null, string? PowerUp = null, string? PowerDown = null);
    private sealed record Settings(Endpoint Transmitter, Endpoint Receiver, float SmoothingSeconds, float FadeOutSeconds,
        string? Collision = null, float CollisionVolume = 0.5f, float CrossfadeSeconds = 1.2f);
    private const double PowerUpWindowSeconds = 0.3;
    private const float StopFadeSeconds = 0.25f;
    private static readonly object Gate = new();
#if WIRELESS_LINK
    private static readonly Dictionary<Guid, (Voice Transmitter, Voice Receiver)> Voices = new();
#else
    private static readonly Voice Transmitter = new();
    private static readonly Voice Receiver = new();
#endif
    private static Settings? _settings;
    private static FieldInfo? _nativeInstance;
    private static FieldInfo? _coreField;
    private static object? _audioManager;
    private static readonly Dictionary<string, Sound> Sounds = new();
    private static readonly HashSet<string> Failed = new();
    private static Scene? _scene;
    private static long _lastTick;

    public static void Declare(Feature feature)
    {
        _nativeInstance = feature.NeedField(typeof(AudioEventInstance), "_fmodInstance");
        _coreField = feature.NeedField("Keen.VRage.Audio.AudioManager", "_coreSystem");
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
        endpoint.RangeMetres is > 0f and <= 100f && endpoint.Volume is >= 0f and <= 2f &&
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
                // Transmission state (LaserBeam) is separate from playback state (voices): stops are events.
                while (LaserBeam.TryDequeueStop(out var stop))
                {
                    if (Stopwatch.GetElapsedTime(stop.At).TotalSeconds > 2 || !Hooks.IsBeamClient(__instance, stop.ServerScene))
                        continue;
                    if (Voices.TryGetValue(stop.Id, out var stopped))
                    {
                        stopped.Transmitter.Stopped(manager, settings.Transmitter, stop.Cancel);
                        stopped.Receiver.Stopped(manager, settings.Receiver, stop.Cancel);
                    }
                    if (stop.Obstruction)
                        PlayOneShot(manager, settings.Collision, settings.CollisionVolume, settings.Transmitter.RangeMetres, stop.Start);
                }
                var pending = LaserBeam.CurrentPending;
                foreach (var (id, start) in pending)
                {
                    // Startup: both endpoints play the power-up together; nobody joins a startup already in progress.
                    if (!Hooks.IsBeamClient(__instance, start.ServerScene))
                        continue;
                    double age = LaserBeam.PendingAge(start);
                    if (!Voices.TryGetValue(id, out var voices))
                    {
                        if (age >= PowerUpWindowSeconds)
                            continue;
                        Voices.Add(id, voices = (new Voice(), new Voice()));
                    }
                    voices.Transmitter.Update(manager, settings.Transmitter, start.Start, 1f, elapsed, settings, age);
                    voices.Receiver.Update(manager, settings.Receiver, start.End, 1f, elapsed, settings, age);
                }
                var links = LaserBeam.CurrentLinks;
                foreach (var (id, link) in links)
                {
                    if (link.IsObstruction || !Hooks.IsBeamClient(__instance, link.ServerScene))
                        continue;
                    double age = LaserBeam.ActiveAge(id);
                    if (!Voices.TryGetValue(id, out var voices))
                        Voices.Add(id, voices = (new Voice(), new Voice()));
                    voices.Transmitter.Update(manager, settings.Transmitter, link.Start, link.InputMW, elapsed, settings, age);
                    voices.Receiver.Update(manager, settings.Receiver, link.End, link.DeliveredMW, elapsed, settings, age);
                }
                foreach (var (id, voices) in Voices)
                {
                    if (links.Any(item => item.Key == id && !item.Value.IsObstruction &&
                        Hooks.IsBeamClient(__instance, item.Value.ServerScene)) ||
                        pending.Any(item => item.Key == id && Hooks.IsBeamClient(__instance, item.Value.ServerScene)))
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

    private static bool TryCore(IAudioManager manager, out FMOD.System core)
    {
        core = default;
        if (_coreField?.DeclaringType is not { } type)
            return false;
        _audioManager ??= type.GetProperty("Instance",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy)?.GetValue(null);
        return _audioManager is not null && _coreField.GetValue(_audioManager) is FMOD.System c && c.hasHandle() && (core = c).hasHandle();
    }

    private static bool TryLoad(FMOD.System core, string? file, bool loop, out Sound sound)
    {
        sound = default;
        if (string.IsNullOrEmpty(file) || Failed.Contains(file))
            return false;
        if (Sounds.TryGetValue(file, out sound) && sound.hasHandle())
            return true;
        string? directory = Path.GetDirectoryName(typeof(LinkAudio).Assembly.Location);
        string path = Path.Combine(directory ?? "", file);
        if (!File.Exists(path))
        {
            Log.Write($"Laser audio file missing: {path}");
            Failed.Add(file);
            return false;
        }
        var mode = MODE._2D | MODE.CREATESAMPLE | (loop ? MODE.LOOP_NORMAL : MODE.LOOP_OFF);
        var result = core.createSound(path, mode, out sound);
        if (result != RESULT.OK)
        {
            Log.Write($"Laser audio could not load {file}: {result}.");
            Failed.Add(file);
            return false;
        }
        Sounds[file] = sound;
        return true;
    }

    // Plays a sample once at distance-attenuated volume (2D; no panning).
    private static void PlayOneShot(IAudioManager manager, string? file, float volume, float range, Vector3D position)
    {
        if (!TryCore(manager, out var core) || !TryLoad(core, file, false, out var sound))
            return;
        double distance = manager.GetDistanceToListener(new WorldTransform(position));
        float proximity = Math.Clamp(1f - (float)(distance / range), 0f, 1f);
        float gain = volume * proximity * proximity;
        if (gain <= 0.001f)
            return;
        if (core.playSound(sound, default, true, out var channel) != RESULT.OK)
            return;
        channel.setVolume(gain);
        channel.setPaused(false);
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
        Sounds.Clear();
        _audioManager = null;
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
        private Channel _channel;
        private bool _custom;
        private float _age;
        private float _lastGain;
        private bool _stopping;
        private Channel _upChannel;
        private float _upLength;
        private bool _crossfade;
        private Channel _down;
        private float _stopAge;
        private float _loopMix = 1f, _upMix;

        public bool IsQuiet => _voice is null && !_custom;

        public void Update(IAudioManager manager, Endpoint config, Vector3D position,
            float powerMW, float elapsed, Settings settings, double age = double.PositiveInfinity)
        {
            if (_voice?.IsInvalid == true)
                Release();
            if (_custom && !_channel.hasHandle())
                Release();

            float power = Math.Clamp(powerMW / (float)BatteryTransfer.FixtureInputMW, 0f, 1f);
            float gain = 0f;
            if (power > 0f && config.Volume > 0f)
            {
                double distance = manager.GetDistanceToListener(new WorldTransform(position));
                float proximity = Math.Clamp(1f - (float)(distance / config.RangeMetres), 0f, 1f);
                gain = config.Volume * power * proximity * proximity;
            }

            if (_voice is null && !_custom && gain > 0.0001f)
                TryStartCustom(manager, config, age, gain);
            if (_custom)
            {
                UpdateCustom(config, position, power, gain, elapsed, settings);
                return;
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

        // Power-up only for a fresh transmission start; entering range or loading an active link starts the loop directly.
        private bool TryStartCustom(IAudioManager manager, Endpoint config, double age, float gain)
        {
            if (!TryCore(manager, out var core) || !TryLoad(core, config.Loop, true, out var loop))
                return false;
            if (core.playSound(loop, default, true, out _channel) != RESULT.OK)
                return false;
            _custom = true;
            _stopping = false;
            _crossfade = false;
            _age = 0f;
            _lastGain = gain;
            _volume = 0f;
            _channel.setVolume(0f);
            if (age < PowerUpWindowSeconds && TryLoad(core, config.PowerUp, false, out var up) &&
                core.playSound(up, default, true, out _upChannel) == RESULT.OK)
            {
                up.getLength(out uint ms, TIMEUNIT.MS);
                _upLength = ms / 1000f;
                _crossfade = true;
                _volume = gain;
                _upChannel.setVolume(gain);
                _upChannel.setPaused(false);
            }
            _channel.setPaused(false);
            return true;
        }

            private void UpdateCustom(Endpoint config, Vector3D position, float power, float gain, float elapsed, Settings settings)
        {
            _age += elapsed;
            if (_stopping)
            {
                // Hum transitions into the power-down: equal-power fade out of loop/power-up, in of the down sample.
                _stopAge += elapsed;
                float y = Math.Clamp(_stopAge / StopFadeSeconds, 0f, 1f);
                float fadeOut = MathF.Cos(y * MathF.PI * 0.5f);
                _channel.setVolume(_volume * _loopMix * fadeOut);
                if (_upMix > 0f)
                    _upChannel.setVolume(_volume * _upMix * fadeOut);
                if (_down.hasHandle())
                    _down.setVolume(_lastGain * MathF.Sin(y * MathF.PI * 0.5f));
                if (y >= 1f)
                    Release();
                return;
            }
            if (gain > 0f)
                _lastGain = gain;
            float seconds = gain > 0f ? settings.SmoothingSeconds : settings.FadeOutSeconds;
            _volume += (gain - _volume) * (1f - MathF.Exp(-elapsed / seconds));
            if (gain == 0f && _volume <= 0.001f)
            {
                Release();
                return;
            }
            // Equal-power crossfade across the tail of the power-up sample into the loop.
            _loopMix = 1f;
            _upMix = 0f;
            if (_crossfade)
            {
                float length = Math.Max(0.2f, settings.CrossfadeSeconds);
                float x = Math.Clamp((_age - (_upLength - length)) / length, 0f, 1f);
                _loopMix = MathF.Sin(x * MathF.PI * 0.5f);
                _upMix = MathF.Cos(x * MathF.PI * 0.5f);
                if (x >= 1f)
                    _crossfade = false;
            }
            _channel.setVolume(_volume * _loopMix);
            if (_upMix > 0f || _crossfade)
                _upChannel.setVolume(_volume * _upMix);
        }

        // Transmission stopped: obstruction/disable/unpair plays one power-down; a cancelled startup just fades out.
        public void Stopped(IAudioManager manager, Endpoint config, bool cancelled)
        {
            if (!_custom || _stopping)
                return;
            _stopping = true;
            _stopAge = 0f;
            if (!cancelled && _lastGain > 0.001f && TryCore(manager, out var core) &&
                TryLoad(core, config.PowerDown, false, out var sound) &&
                core.playSound(sound, default, true, out _down) == RESULT.OK)
            {
                _down.setVolume(0f);
                _down.setPaused(false);
            }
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
            if (_custom)
            {
                _custom = false;
                _channel.stop();
                _upChannel.stop();
                _channel = default;
                _upChannel = default;
                _down = default;   // the power-down one-shot is left to finish
                _volume = 0f;
                return;
            }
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
