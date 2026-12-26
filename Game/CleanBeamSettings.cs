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

    // The shape of the beam is fixed in LaserBeam.Precision.cs; Width and Brightness scale it. CoreRgb is the thread in the middle,
    // BeamRgb its rim and the rings, HaloRgb the faint outer glow. Tx/Rx: endpoint light intensity, flare size and brightness
    // multipliers, and the offset of light, flare and rings from the optical anchor toward the other end (m).
    internal sealed record Settings(string CoreRgb = "#FFFFFF", string BeamRgb = "#5FE0FF", string HaloRgb = "#1FB4FF",
        float Width = 1f, float Brightness = 1f,
        float TxLight = 28f, float RxLight = 30f, float TxFlareSize = 1f, float RxFlareSize = 1f,
        float TxFlareBrightness = 1f, float RxFlareBrightness = 1f, float TxOffset = 0.06f, float RxOffset = 0.06f);

    internal static Settings Style { get; private set; } = new();
    internal static Vector3 Core { get; private set; } = Rgb("#FFFFFF");
    internal static Vector3 Beam { get; private set; } = Rgb("#5FE0FF");
    internal static Vector3 Halo { get; private set; } = Rgb("#1FB4FF");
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
            if (!(s.Width is >= 0.25f and <= 4f) || !(s.Brightness is >= 0.05f and <= 2f))
                throw new FormatException("Invalid beam width or brightness.");
            if (!(s.TxLight is >= 0f and <= 500f) || !(s.RxLight is >= 0f and <= 500f) ||
                !(s.TxFlareSize is >= 0.1f and <= 10f) || !(s.RxFlareSize is >= 0.1f and <= 10f) ||
                !(s.TxFlareBrightness is >= 0f and <= 10f) || !(s.RxFlareBrightness is >= 0f and <= 10f) ||
                !(s.TxOffset is >= -0.5f and <= 1f) || !(s.RxOffset is >= -0.5f and <= 1f))
                throw new FormatException("Invalid endpoint light or flare setting.");
            Vector3 core = Rgb(s.CoreRgb), beam = Rgb(s.BeamRgb), halo = Rgb(s.HaloRgb);
            (Style, Core, Beam, Halo) = (s, core, beam, halo);
            Version++;
            Log.Write("Clean wireless beam settings loaded.");
        }
        catch (IOException) { }
        catch (Exception ex) when (ex is JsonException or FormatException or UnauthorizedAccessException)
        {
            Log.Write($"Wireless beam kept previous settings: {ex.Message}");
        }
    }

    private static Vector3 Rgb(string? hex)
    {
        if (hex is null || hex.Length != 7 || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            throw new FormatException("Beam RGB values must use #RRGGBB.");
        return new Vector3((value >> 16) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f);
    }

}
#endif
