// The beam of the plugin, working and blocked, against the approved concepts, vertex by vertex. In checks/LaserBeam:
//   node reference.mjs reference.json ; dotnet run -p:Game2Dir=<Game2> -- reference.json
using System.Text.Json;
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Library.Mathematics;
using SE2LaserPowerTransmission.Game;

var ui = new UI3DSessionComponent();
int cases = 0, vertices = 0, bad = 0, peak = 0;
foreach (var c in JsonDocument.Parse(File.ReadAllText(args[0])).RootElement.EnumerateArray())
{
    double[] N(string key) => c.GetProperty(key).EnumerateArray().Select(x => x.GetDouble()).ToArray();
    double[] v = N("view"), a = N("tx"), b = N("rx"), q = N("q");
    bool blocked = c.TryGetProperty("guide", out var age);
    ui.Clear();
    var view = new LaserBeam.View(new(v[0], v[1], v[2]), new(v[3], v[4], v[5]), new(v[6], v[7], v[8]), v[9], v[10]);
    Vector3D tx = new(a[0], a[1], a[2]), end = new(b[0], b[1], b[2]);
    if (blocked)
        LaserBeam.DrawGuide(ui, view, tx, end, cases % 2 == 0 ? default : Vector3D.Normalize(tx - end), age.GetDouble());   // a wall square to the beam, as in the concept
    else
    {
        double[] p = N("phase");
        LaserBeam.DrawPrecision(ui, view, tx, end, new((LaserBeam.BeamMode)(int)p[0], (float)p[1], (float)p[2], (float)p[3], (float)p[4], (float)p[5]));
    }
    double worst = 0, colour = 0, dash = 0;
    double[] uv = blocked ? N("uv") : [];
    for (int i = 0; i < Math.Min(ui.Sent.Count, uv.Length / 5); i++)
    {
        var (x, y, mx, my, size) = ui.Dash[i];
        dash = Math.Max(dash, new[] { x - uv[i * 5], y - uv[i * 5 + 1], mx - uv[i * 5 + 2], (my - uv[i * 5 + 3]) / 60000, size - uv[i * 5 + 4] }.Max(Math.Abs));
    }
    for (int i = 0; i < Math.Min(ui.Sent.Count, q.Length / 7); i++)
    {
        var (at, rgba) = ui.Sent[i];
        var want = new Vector3D(q[i * 7], q[i * 7 + 1], q[i * 7 + 2]);
        worst = Math.Max(worst, ((Vector3D)at - want).Length() / Math.Max(1, want.Length() * .001));   // metres, per km beyond 1 km
        colour = Math.Max(colour, new[] { rgba.R - q[i * 7 + 3], rgba.G - q[i * 7 + 4], rgba.B - q[i * 7 + 5], rgba.A - q[i * 7 + 6] }.Max(Math.Abs));
    }
    bool ok = ui.Sent.Count * 7 == q.Length && worst < 5e-4 && colour <= 1 && dash < .005;
    if (!ok) { bad++; Console.WriteLine($"FAIL {c.GetProperty("name")}: {ui.Sent.Count} of {q.Length / 7} vertices, {worst:g3} m, colour {colour}, dash {dash:g3}"); }
    cases++; vertices += ui.Sent.Count; peak = Math.Max(peak, ui.Sent.Count / 4);
}
// The working beam is gone once it is blocked (default phase).
ui.Clear();
var side = new LaserBeam.View(new(0, 1, 0), new(1, 0, 0), new(0, 0, 1), .05, .001);
LaserBeam.DrawPrecision(ui, side, new(-5, 9, 0), new(50, 9, 0), default);
if (ui.Sent.Count != 0) { bad++; Console.WriteLine("FAIL a blocked beam is still drawn"); }
// On a slanted surface the sight mark lies flat on it, 3 cm in front, whichever way the normal points.
foreach (int sign in new[] { 1, -1 })
{
    ui.Clear();
    Vector3D n = Vector3D.Normalize(new Vector3D(-1, -.8, .4)), hit = new(5, 9, 0);
    LaserBeam.DrawGuide(ui, side, new(-5, 9, 0), hit, n * sign, 1);
    int flat = ui.Sent.Count(x => Math.Abs(Vector3D.Dot((Vector3D)x.At - hit, n) - .03) < 1e-4);
    if (flat < 2 * 2 * 40 * 4 + 16) { bad++; Console.WriteLine($"FAIL the sight mark does not lie on the surface ({flat} vertices)"); }
}
Console.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} beam A and Amber Guide: {cases} moments, {vertices} vertices equal to the concepts, at most {peak} quads");
return bad;

// Stand-ins for the game types the drawing code touches.
namespace Keen.Game2.Client.GameSystems.UI3D
{
    public class UI3DSessionComponent
    {
        public enum ShadeType { Solid, Dashed }
        public readonly List<(Vector3 At, ColorSRGB Color)> Sent = [];
        public readonly List<(double X, double Y, double Mx, double My, double Size)> Dash = [];
        public void Clear() { Sent.Clear(); Dash.Clear(); }
        public void DrawQuad(Vector3 p0, ColorSRGB c0, Vector2 t0, Vector2 m0, Vector3 p1, ColorSRGB c1, Vector2 t1, Vector2 m1,
            Vector3 p2, ColorSRGB c2, Vector2 t2, Vector2 m2, Vector3 p3, ColorSRGB c3, Vector2 t3, Vector2 m3, float size, ShadeType shadeType)
        {
            Sent.AddRange([(p0, c0), (p1, c1), (p2, c2), (p3, c3)]);
            int mark = shadeType == ShadeType.Dashed ? -1 : 1;   // how the game stores a dashed quad
            foreach (var (t, m) in new[] { (t0, m0), (t1, m1), (t2, m2), (t3, m3) }) Dash.Add((t.X, t.Y, mark * m.X, m.Y, size));
        }
    }
}

namespace SE2LaserPowerTransmission.Game
{
    internal static class CleanBeamSettings
    {
        internal sealed record Settings(float Width = 1, float Brightness = 1, float TxOffset = .06f, float RxOffset = .06f);
        internal static readonly Settings Style = new();
        internal static readonly Vector3 Core = new(1), Beam = new(0x5F / 255f, 0xE0 / 255f, 1), Halo = new(0x1F / 255f, 0xB4 / 255f, 1);
    }
}
