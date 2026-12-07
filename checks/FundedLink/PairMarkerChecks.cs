using SE2LaserPowerTransmission.Electrical;

// Persistence marker codec: world save/reload and grid-split clones keep identity; clipboard/blueprint names carry no marker.
internal static class PairMarkerChecks
{
    public static void Run()
    {
        var tx = Guid.NewGuid(); var rx = Guid.NewGuid();
        const string tail = ":1.5:-0.25:o12500:b1:m40:e987654";
        string saved = PairMarker.Append("Laser TX 1", tx, rx, true, tail);
        Check.True(PairMarker.TryParse(saved, out var name, out var id, out var peer, out var role, out var t) &&
            name == "Laser TX 1" && id == tx && peer == rx && role && t == tail[1..], "marker round trip keeps id, peer, role, aim, limits, protection, energy");

        saved = PairMarker.Append("RX", rx, Guid.Empty, false, "");
        Check.True(PairMarker.TryParse(saved, out name, out id, out peer, out role, out t) &&
            id == rx && peer == Guid.Empty && !role && t == "", "unpaired RX without tail");

        Check.True(!PairMarker.TryParse("Laser TX 1", out _, out _, out _, out _, out _), "clipboard/blueprint name: no marker, new identity");
        Check.True(!PairMarker.TryParse(null, out _, out _, out _, out _, out _), "null name");

        string ok = PairMarker.Append("x", tx, rx, true, "");
        Check.True(!PairMarker.TryParse(ok[..^1], out _, out _, out _, out _, out _), "missing closing bracket rejected");
        Check.True(!PairMarker.TryParse(PairMarker.Append("x", tx, tx, true, ""), out _, out _, out _, out _, out _), "self pairing rejected");
        Check.True(!PairMarker.TryParse(PairMarker.Append("x", Guid.Empty, rx, true, ""), out _, out _, out _, out _, out _), "empty identity rejected");
        Check.True(!PairMarker.TryParse(ok.Replace(":T]", ":X]"), out _, out _, out _, out _, out _), "bad role rejected");
        Check.True(!PairMarker.TryParse(ok.Replace(tx.ToString("N"), "zz" + tx.ToString("N")[2..]), out _, out _, out _, out _, out _), "bad guid rejected");
        Check.True(!PairMarker.TryParse(ok.Replace(":T]", ":Tx]"), out _, out _, out _, out _, out _), "garbage after role rejected");

        // A copy made from a saved name must not be able to reuse identity: the clipboard serializer never writes the marker,
        // and a player-typed name never parses unless it ends with a full marker.
        Check.True(!PairMarker.TryParse("[LaserPowerPair: typed by player]", out _, out _, out _, out _, out _), "typed text is not a marker");

        // Re-saving a loaded block does not stack markers: the parsed name is the clean one.
        PairMarker.TryParse(PairMarker.Append("A", tx, rx, true, ""), out name, out _, out _, out _, out _);
        Check.True(PairMarker.Append(name, tx, rx, true, "").Split("[LaserPowerPair:").Length == 2 && name == "A", "no marker stacking across saves");
        Console.WriteLine($"PASS | pair marker persistence | {Check.Count} assertions");
    }
}
