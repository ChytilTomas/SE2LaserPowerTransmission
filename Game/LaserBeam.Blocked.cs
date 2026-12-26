#if WIRELESS_LINK
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Library.Mathematics;

namespace SE2LaserPowerTransmission.Game;

// The approved look of a blocked link, "Amber Guide": amber dashes walk from the transmitter to the obstacle and end in a sight mark on it.
// A one to one port of `guide` in concepts/laser-blocked/blocked.js; checks/LaserBeam compares both vertex by vertex.
internal static partial class LaserBeam
{
    private static readonly Vector3 Amber = new(1, 176 / 255f, 46 / 255f), AmberHot = new(1, 226 / 255f, 160 / 255f);

    // Length of a dash with its gap and walking speed (m, m/s). A longer one takes over where the shorter one gets too fine to see.
    private static readonly (double Wave, double Speed)[] Walk = [(1.5, 2.4), (9, 12), (60, 70), (400, 420), (2600, 2400)];

    /// <param name="hit">Where the beam meets the obstacle, relative to the camera like <paramref name="tx"/>.</param>
    /// <param name="normal">Surface normal there; the mark lies flat on the surface. Zero: facing back along the beam.</param>
    /// <param name="age">Seconds since the link was blocked.</param>
    internal static void DrawGuide(UI3DSessionComponent ui, in View view, Vector3D tx, Vector3D hit, Vector3D normal, double age)
    {
        if (!Axis.TryCreate(view, tx, hit, out var axis)) return;
        double fade = Smooth(age, 0, .18);
        Sheet(ui, axis, [new(0, 0, Amber, .10), new(.009, .7, Amber, .08), new(.040, 2.4, Amber * .25f, 0)], fade, 1, taper: false);
        for (int i = 0; i < Walk.Length; i++)
            Dashes(ui, axis, i, age, 1.6 * fade);

        double facing = Vector3D.Dot(normal, axis.Direction), size = normal.Length();
        var into = Math.Abs(facing) > 1e-3 * size && size > .5 ? normal * (Math.Sign(facing) / size) : axis.Direction;
        var u = Vector3D.Normalize(Vector3D.Cross(into, Math.Abs(into.Z) > .9 ? Vector3D.UnitX : Vector3D.UnitZ));
        var v = Vector3D.Cross(u, into);
        var at = hit - into * .03;
        double depth = Vector3D.Dot(at, view.Forward), breath = .5 + .5 * Math.Sin(Math.Tau * age / 1.6);
        if (depth >= view.Near)
        {
            SightRing(ui, view, at, u, v, .42 + .05 * breath, .018, 15 + 2 * breath, Amber, fade, depth);
            SightRing(ui, view, at, u, v, .13, .014, 5, AmberHot, .9 * fade, depth);
            Pointers(ui, view, at, u, v, fade, depth);
        }
        Glint(ui, view, at, [new(0, 0, AmberHot, 1), new(.02, 1.6, Amber, .8), new(.12, 6, Amber * .25f, 0)], fade);
        Glint(ui, view, tx + axis.Direction * Math.Min(CleanBeamSettings.Style.TxOffset, axis.Length * .25),
            [new(0, 0, Amber, .6), new(.03, 2, Amber, .35), new(.10, 5, Amber * .25f, 0)], fade);
    }

    // Radius in metres near and in pixels far away, so that the mark can be found at any range.
    private static void SightRing(UI3DSessionComponent ui, in View view, Vector3D at, Vector3D u, Vector3D v, double radius, double width,
        double pixels, Vector3 color, double light, double depth)
    {
        if (light <= 0) return;
        double pixel = view.MetresPerPixel * depth;
        Ring(ui, at, u, v, radius * Math.Max(1, pixels * pixel / radius), Math.Max(width, 1.1 * pixel), color, light, depth, 40);
    }

    // Four short bars around the ring that point at the hit.
    private static void Pointers(UI3DSessionComponent ui, in View view, Vector3D at, Vector3D u, Vector3D v, double light, double depth)
    {
        double pixel = view.MetresPerPixel * depth, scale = Math.Max(1, 24 * pixel / .66), half = Math.Max(.018 * scale, pixel);
        float alpha = Wanted(light, depth);
        for (int i = 0; i < 4; i++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * i / 4);
            Vector3D along = u * cos + v * sin, side = (v * cos - u * sin) * half, inner = at + along * (.32 * scale), outer = at + along * (.66 * scale);
            Quad(ui, inner - side, outer - side, outer + side, inner + side, AmberHot, AmberHot, alpha, alpha, alpha, alpha);
        }
    }

    // One size of dashes: the native soft dash on a moving coordinate. It fades where a dash gets shorter than about 14 to 46 pixels, seen
    // under whatever angle, so nothing shimmers far away, and shows only where the next shorter size has faded.
    private static void Dashes(UI3DSessionComponent ui, in Axis axis, int size, double time, double light)
    {
        var (wave, speed) = Walk[size];
        double wide = Math.Max(axis.Distance, .3), metresPerPixel = axis.View.MetresPerPixel;
        double reach = Math.Sqrt(Math.Max(0, wave * wide / (14 * metresPerPixel) - Sq(axis.Distance)));
        double low = Math.Max(axis.From, axis.Nearest - reach), high = Math.Min(axis.To, axis.Nearest + reach);
        if (!(reach > .5) || high - low < .1) return;

        Span<double> all = stackalloc double[2 * CutDistances.Length + 2];
        int n = 0;
        foreach (double distance in CutDistances)
            (all[n++], all[n++]) = (axis.Nearest - distance, axis.Nearest + distance);
        (all[n++], all[n++]) = (low, high);
        all.Sort();
        double from = double.NaN;
        foreach (double to in all)
        {
            if (to < low || to > high || to <= from + 1e-3) continue;
            if (!double.IsNaN(from))
            {
                int pieces = (int)Math.Ceiling((to - from) / (3 * wave));   // at most 3 waves each: half floats stay exact to 1/500 wave
                for (int i = 0; i < pieces; i++)
                    DashPiece(ui, axis, size, time, light, from + (to - from) * i / pieces, from + (to - from) * (i + 1) / pieces);
            }
            from = to;
        }
    }

    private static void DashPiece(UI3DSessionComponent ui, in Axis axis, int size, double time, double light, double a, double b)
    {
        var (wave, speed) = Walk[size];
        double depthA = axis.Depth(a), depthB = axis.Depth(b), first = Math.Floor((a - speed * time) / wave) - 1;
        float lightA = Wanted(light * DashLevel(axis, size, a), depthA), lightB = Wanted(light * DashLevel(axis, size, b), depthB);
        float waveA = (float)((a - speed * time) / wave - first), waveB = (float)((b - speed * time) / wave - first);
        double edgeA = Math.Max(.024, 2.3 * axis.View.MetresPerPixel * depthA), edgeB = Math.Max(.024, 2.3 * axis.View.MetresPerPixel * depthB);
        Vector3D p = axis.At(a), q = axis.At(b);
        var material = new Vector2(1, 60000);   // so wide that only the dash shapes the brightness, not the distance from the axis
        ReadOnlySpan<(double Across, float Light, Vector3 Color)> rows = [(0, 1, Amber), (.5, .42f, Amber), (1, 0, Amber * .25f)];
        for (int side = 1; side >= -1; side -= 2)
            for (int j = 1; j < rows.Length; j++)
            {
                var (inner, outer) = (rows[j - 1], rows[j]);
                if (!(lightA * inner.Light > .001f || lightB * inner.Light > .001f)) continue;
                Vector3D At(Vector3D on, Vector3D normal, double edge, double across) => on + normal * (side * edge * across);
                ui.DrawQuad(
                    (Vector3)At(p, axis.Normal, edgeA, inner.Across), Color(inner.Color, lightA * inner.Light), new Vector2(waveA, .1f), material,
                    (Vector3)At(q, axis.Normal, edgeB, inner.Across), Color(inner.Color, lightB * inner.Light), new Vector2(waveB, .1f), material,
                    (Vector3)At(q, axis.Normal, edgeB, outer.Across), Color(outer.Color, lightB * outer.Light), new Vector2(waveB, .9f), material,
                    (Vector3)At(p, axis.Normal, edgeA, outer.Across), Color(outer.Color, lightA * outer.Light), new Vector2(waveA, .9f), material,
                    .5f, shadeType: UI3DSessionComponent.ShadeType.Dashed);
            }
    }

    private static double DashLevel(in Axis axis, int size, double s) =>
        DashVisible(axis, Walk[size].Wave, s) * (size == 0 ? 1 : 1 - DashVisible(axis, Walk[size - 1].Wave, s)) * Sq(axis.Inside(s));

    private static double DashVisible(in Axis axis, double wave, double s) =>
        Smooth(wave * Math.Max(axis.Distance, .3) / ((Sq(axis.Distance) + Sq(s - axis.Nearest)) * axis.View.MetresPerPixel), 14, 46);
}
#endif
