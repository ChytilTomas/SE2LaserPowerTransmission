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

    internal sealed record Settings(string CoreRgb = "#F0FAFF", string BeamRgb = "#40BFFF",
        float CoreWidth = 2.5f, float CoreBrightness = 0.88f, float GlowWidth = 23f);

    internal static Settings Style { get; private set; } = new();
    internal static ColorSRGB CoreColor { get; private set; } = Rgb("#F0FAFF", 0.88f);
    internal static ColorSRGB Tint { get; private set; } = Rgb("#40BFFF", 1f);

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
            if (!(settings.CoreWidth is >= 0.5f and <= 8f) ||
                !(settings.CoreBrightness is >= 0.02f and <= 1f) ||
                !(settings.GlowWidth >= settings.CoreWidth && settings.GlowWidth <= 30f))
                throw new FormatException("Invalid beam width or brightness.");
            var core = Rgb(settings.CoreRgb, settings.CoreBrightness);
            var tint = Rgb(settings.BeamRgb, 1f);
            Style = settings;
            CoreColor = core;
            Tint = tint;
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
