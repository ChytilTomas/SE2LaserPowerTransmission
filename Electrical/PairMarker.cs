using System.Globalization;

namespace SE2LaserPowerTransmission.Electrical;

/// <summary>Pairing metadata appended to a block display name in world snapshots (pure text codec, no game types).</summary>
internal static class PairMarker
{
    internal const string Prefix = "\n[LaserPowerPair:";

    internal static string Append(string name, Guid id, Guid peer, bool transmitter, string tail) =>
        $"{name}{Prefix}{id:N}:{peer:N}:{(transmitter ? "T" : "R")}{tail}]";

    /// <summary>Append takes the tail with its leading colon; TryParse returns it without.</summary>
    internal static bool TryParse(string? text, out string name, out Guid id, out Guid peer, out bool transmitter, out string tail)
    {
        name = ""; id = peer = Guid.Empty; transmitter = false; tail = "";
        int marker = text?.LastIndexOf(Prefix, StringComparison.Ordinal) ?? -1;
        if (marker < 0 || text![^1] != ']')
            return false;
        var ids = text.AsSpan(marker + Prefix.Length, text.Length - marker - Prefix.Length - 1);
        if (ids.Length < 67 || ids.Length > 67 && ids[67] != ':')
            return false;
        if (!Guid.TryParseExact(ids[..32], "N", out id) || ids[32] != ':' ||
            !Guid.TryParseExact(ids.Slice(33, 32), "N", out peer) || id == Guid.Empty || peer == id ||
            ids[65] != ':' || ids[66] is not ('T' or 'R'))
            return false;
        name = text[..marker];
        transmitter = ids[66] == 'T';
        tail = ids.Length > 67 ? ids[68..].ToString() : "";
        return true;
    }
}
