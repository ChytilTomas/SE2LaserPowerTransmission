#if WIRELESS_LINK
using System.Globalization;
using System.Text.Json;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2LaserPowerTransmission.Game;

internal static class CleanBeamSettings
{
    private static string? _settingsPath;
    private static long _nextPoll;
    private static DateTime _lastWrite;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    // Widths are half-widths in screen pixels far away; Radius values are the physical half-widths (m) they never
    // shrink below up close. BeamRgb is the inner halo, GlowWidth the envelope. CoreBrightness and HaloOpacity are the
    // core and halo intensities. Plasma: soft wisps scrolling TX->RX inside the halo. Tx/Rx: endpoint light intensity,
    // flare size and brightness multipliers, and the light/flare offset from the optical anchor toward the other end (m).
    internal sealed record Settings(string CoreRgb = "#F4FCFF", string BeamRgb = "#14D8FF",
        float CoreWidth = 2.2f, float CoreBrightness = 1f, float GlowWidth = 30f,
        float CoreRadius = 0.04f, float HaloWidth = 7f, float HaloRadius = 0.18f, float HaloOpacity = 0.6f,
        string EnvelopeRgb = "#1E6BFF", float EnvelopeRadius = 0.85f, float EnvelopeOpacity = 0.22f,
        string PlasmaRgb = "#7FE6FF", float PlasmaWidth = 9f, float PlasmaRadius = 0.22f, float PlasmaOpacity = 0.5f,
        float PlasmaIntensity = 1f, float PlasmaSpeed = 14f, float PlasmaScale = 1f, float PlasmaRange = 400f,
        float TxLight = 36f, float RxLight = 30f, float TxFlareSize = 1f, float RxFlareSize = 1f,
        float TxFlareBrightness = 1f, float RxFlareBrightness = 1f, float TxOffset = 0.06f, float RxOffset = 0.06f);

    internal static Settings Style { get; private set; } = new();
    internal static ColorSRGB CoreColor { get; private set; } = Rgb("#F4FCFF", 1f);
    internal static ColorSRGB Tint { get; private set; } = Rgb("#14D8FF", 1f);
    internal static ColorSRGB Envelope { get; private set; } = Rgb("#1E6BFF", 1f);
    internal static ColorSRGB Plasma { get; private set; } = Rgb("#7FE6FF", 1f);
    internal static int Version { get; private set; }

    internal static void Reload()
    {
        if (Environment.TickCount64 < _nextPoll)
            return;
        _nextPoll = Environment.TickCount64 + 750;
        _settingsPath ??= Path.Combine(Path.GetDirectoryName(typeof(CleanBeamSettings).Assembly.Location)!, "beam.json");
        try
        {
            var write = File.GetLastWriteTimeUtc(_settingsPath);
            if (write == _lastWrite || !File.Exists(_settingsPath))
                return;
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(_settingsPath), JsonOptions)
                ?? throw new JsonException("Beam settings are empty.");
            _lastWrite = write;
            var s = settings;
            if (!(s.CoreWidth is >= 0.5f and <= 8f) || !(s.CoreBrightness is >= 0.02f and <= 1f) ||
                !(s.HaloWidth >= s.CoreWidth && s.GlowWidth >= s.HaloWidth && s.GlowWidth <= 60f) ||
                !(s.CoreRadius is >= 0.005f and <= 0.5f) || !(s.HaloRadius >= s.CoreRadius && s.HaloRadius <= 2f) ||
                !(s.EnvelopeRadius >= s.HaloRadius && s.EnvelopeRadius <= 5f) ||
                !(s.HaloOpacity is >= 0f and <= 1f) || !(s.EnvelopeOpacity is >= 0f and <= 1f))
                throw new FormatException("Invalid beam width, radius, brightness or opacity.");
            if (!(s.PlasmaWidth >= s.CoreWidth && s.PlasmaWidth <= s.GlowWidth) ||
                !(s.PlasmaRadius >= s.CoreRadius && s.PlasmaRadius <= s.EnvelopeRadius) ||
                !(s.PlasmaOpacity is >= 0f and <= 1f) || !(s.PlasmaIntensity is >= 0f and <= 2f) ||
                !(s.PlasmaSpeed is >= 0f and <= 200f) || !(s.PlasmaScale is >= 0.2f and <= 10f) ||
                !(s.PlasmaRange is >= 20f and <= 5000f))
                throw new FormatException("Invalid plasma setting.");
            if (!(s.TxLight is >= 0f and <= 500f) || !(s.RxLight is >= 0f and <= 500f) ||
                !(s.TxFlareSize is >= 0.1f and <= 10f) || !(s.RxFlareSize is >= 0.1f and <= 10f) ||
                !(s.TxFlareBrightness is >= 0f and <= 10f) || !(s.RxFlareBrightness is >= 0f and <= 10f) ||
                !(s.TxOffset is >= -0.5f and <= 1f) || !(s.RxOffset is >= -0.5f and <= 1f))
                throw new FormatException("Invalid endpoint light or flare setting.");
            var core = Rgb(s.CoreRgb, s.CoreBrightness);
            var tint = Rgb(s.BeamRgb, 1f);
            var envelope = Rgb(s.EnvelopeRgb, 1f);
            // Intensity above 1 mixes the plasma colour toward white (UI3D colours cannot exceed 1).
            var plasma = Rgb(s.PlasmaRgb, 1f);
            float hot = Math.Clamp(s.PlasmaIntensity - 1f, 0f, 1f), dim = Math.Min(1f, s.PlasmaIntensity);
            plasma = new ColorSRGB((plasma.R / 255f * dim) * (1 - hot) + hot, (plasma.G / 255f * dim) * (1 - hot) + hot,
                (plasma.B / 255f * dim) * (1 - hot) + hot, 1f);
            Style = settings;
            CoreColor = core;
            Tint = tint;
            Envelope = envelope;
            Plasma = plasma;
            Version++;
            Log.Write("Clean wireless beam settings loaded.");
        }
        catch (IOException) { }
        catch (Exception ex) when (ex is JsonException or FormatException or UnauthorizedAccessException)
        {
            Log.Write($"Wireless beam kept previous settings: {ex.Message}");
        }
    }

    private static ColorSRGB Rgb(string? hex, float opacity)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            throw new FormatException("Beam RGB values must use #RRGGBB.");
        return new ColorSRGB((value >> 16) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f, opacity);
    }

}
#endif
