#if WIRELESS_LINK
using Keen.Game2.Client.GameSystems.UI3D;
using Keen.VRage.Library.Mathematics;

namespace SE2LaserPowerTransmission.Game;

// The approved beam "A Precision Photonic": a hair-thin white core in a cyan rim, the figure of a perfect lens at both optics,
// three rings that close on the lens while it charges, one clean ring when it fires and a closing iris at the end.
// A one to one port of `precision` in concepts/laser-vfx/beams.js; checks/LaserBeam compares both vertex by vertex.
internal static partial class LaserBeam
{
    internal enum BeamMode { None, Charge, On, Stop }

    /// <summary>X: charge 0..1; Age: s since ignition; Cut: s since the beam was switched off; Tx: light level of the lens.</summary>
    internal readonly record struct Phase(BeamMode Mode, float X = 1, float Age = -1, float Cut = -1, float Flash = 0, float Tx = 0);

    internal readonly record struct View(Vector3D Forward, Vector3D Right, Vector3D Up, double Near, double MetresPerPixel);

    // Radius (m) up close, half-width in pixels far away, sRGB colour and brightness, from the middle outwards.
    private readonly record struct Row(double Radius, double Pixels, Vector3 Color, double Light);

    private static readonly Vector3 Ice = new(230 / 255f, 250 / 255f, 1f), Deep = new(28 / 255f, 123 / 255f, 1f);
    private static readonly double[] CutDistances = [0, .4, 1, 2.2, 4.5, 9, 18, 36, 60, 90, 125, 160, 320, 900, 3000, 12000];

    /// <summary>The beam relative to the camera, clipped at the near plane. Distances s run from TX (0) to RX (Length), in metres.</summary>
    private readonly record struct Axis(View View, Vector3D Tx, Vector3D Direction, double Length, double From, double To,
        double Nearest, double Distance, Vector3D Normal, double TxDepth, double Slope)
    {
        internal static bool TryCreate(in View view, Vector3D tx, Vector3D rx, out Axis axis)
        {
            axis = default;
            var delta = rx - tx;
            double length = delta.Length();
            if (length < 1e-3) return false;
            var direction = delta / length;
            double depth = Vector3D.Dot(tx, view.Forward), slope = Vector3D.Dot(direction, view.Forward), from = 0, to = length;
            if (depth < view.Near && depth + slope * length < view.Near) return false;
            if (depth < view.Near) from = (view.Near - depth) / slope;
            else if (depth + slope * length < view.Near) to = (view.Near - depth) / slope;
            // The projected axis gives a screen-plane normal even when the beam crosses the near plane.
            var normal = Vector3D.Cross(view.Forward, (tx + direction * to) / (depth + slope * to) - (tx + direction * from) / (depth + slope * from));
            if (normal.LengthSquared() <= 1e-24) return false;
            double nearest = Math.Clamp(-Vector3D.Dot(tx, direction), 0, length);
            axis = new Axis(view, tx, direction, length, from, to, nearest, (tx + direction * nearest).Length(), Vector3D.Normalize(normal), depth, slope);
            return true;
        }

        internal Vector3D At(double s) => Tx + Direction * s;
        internal double Depth(double s) => TxDepth + Slope * s;

        // Looking along the beam from inside it: the part right in front of the eye fades out instead of filling the screen.
        internal double Inside(double s)
        {
            double d = Math.Sqrt(Distance * Distance + (s - Nearest) * (s - Nearest));
            return 1 - (1 - Smooth(Distance, .05, .62)) * Smooth(.1 / Math.Max(d, 1e-3), .004, .04);
        }

        // Where a row changes from its radius to its pixel width.
        internal double Crossover(in Row row) =>
            Math.Abs(Slope) < 1e-6 ? -1 : (row.Radius / (row.Pixels * View.MetresPerPixel) - TxDepth) / Slope;
    }

    internal static void DrawPrecision(UI3DSessionComponent ui, in View view, Vector3D tx, Vector3D rx, in Phase phase)
    {
        if (phase.Mode == BeamMode.None || !Axis.TryCreate(view, tx, rx, out var axis)) return;
        var style = CleanBeamSettings.Style;
        Vector3 white = CleanBeamSettings.Core, cyan = CleanBeamSettings.Beam, sea = CleanBeamSettings.Halo, rim = sea * .25f;
        // The figures stand just off the optics, where the endpoint lights are.
        var txAt = tx + axis.Direction * Math.Min(style.TxOffset, axis.Length * .25);
        var rxAt = rx - axis.Direction * Math.Min(style.RxOffset, axis.Length * .25);
        double txDepth = Vector3D.Dot(tx, view.Forward), rxDepth = Vector3D.Dot(rx, view.Forward);
        double txFacing = Smooth(-Vector3D.Dot(axis.Direction, Vector3D.Normalize(tx)), .05, .45);
        double rxFacing = Smooth(Vector3D.Dot(axis.Direction, Vector3D.Normalize(rx)), .05, .45);
        var u = Vector3D.Normalize(Vector3D.Cross(axis.Direction, Math.Abs(axis.Direction.Z) > .9 ? Vector3D.UnitX : Vector3D.UnitZ));
        var v = Vector3D.Cross(u, axis.Direction);

        double cut = phase.Cut, decay = 1 - Math.Clamp(cut / .12, 0, 1), flash = phase.Flash;
        double on = phase.Mode switch { BeamMode.On => Math.Min(1, phase.Age / .05), BeamMode.Stop => decay * decay, _ => 0 };
        if (on > 0)
            Sheet(ui, axis, [new(0, 0, white, 1), new(.0075, .72, white, 1), new(.0125, 1.3, cyan, .50), new(.027, 2.0, cyan, .17),
                    new(.052, 3.0, sea, .06), new(.105, 4.8, rim, 0)],
                on * (1 + .5 * flash) * style.Brightness, ((phase.Mode == BeamMode.Stop ? .35 + .65 * decay : 1) + .7 * flash) * style.Width);

        if (phase.Mode == BeamMode.Charge)
        {
            for (int i = 0; i < 3; i++)
            {
                double q = Math.Clamp((phase.X - .08 - .24 * i) / .44, 0, 1);
                if (q > 0 && q < 1)
                    Ring(ui, txAt, u, v, Mix(.385, .035, q * q * (3 - 2 * q)), .011 + .004 * (1 - q), cyan,
                        .75 * Math.Sin(Math.PI * Math.Pow(q, .8)), txDepth, 36);
            }
            Glint(ui, view, txAt, [new(0, 0, white, 1), new(.018, .8, white, 1), new(.045, 1.6, cyan, .45), new(.13, 3, rim, 0)],
                phase.Tx * 1.1 * txFacing);
        }

        double k = on + (phase.Mode == BeamMode.Stop ? .6 * Sq(Math.Clamp(1 - cut / .4, 0, 1)) * (1 - on) : 0);
        if (k > 0)
        {
            Ring(ui, txAt, u, v, .115, .014, cyan, .5 * k, txDepth, 36);
            Ring(ui, txAt, u, v, .195, .012, sea, .2 * k, txDepth, 36);
            Glint(ui, view, txAt, [new(0, 0, white, 1), new(.030, 2.2, white, 1), new(.055, 4, cyan, .4), new(.17, 11, rim, 0)],
                k * txFacing * (1 + .5 * flash));
            Streak(ui, view, txAt, view.Right, view.Up, .52 + .3 * flash, .008, .8 * k * txFacing);
            Streak(ui, view, txAt, view.Up, view.Right, .24 + .15 * flash, .007, .6 * k * txFacing);
            Glint(ui, view, rxAt, [new(0, 0, white, 1), new(.022, 1.8, white, 1), new(.045, 3.4, cyan, .4), new(.15, 9, rim, 0)], k * rxFacing);
            Ring(ui, rxAt, u, v, .10, .012, cyan, .5 * k, rxDepth, 36);
            Ring(ui, rxAt, u, v, .17, .011, sea, .2 * k, rxDepth, 36);
        }

        if (phase.Age is >= 0 and < .32f)   // ignition: one clean ring at each optic
        {
            double q = phase.Age / .32, r = Mix(.06, .40, 1 - Sq(1 - q));
            Ring(ui, txAt, u, v, r, .008, cyan, .75 * Sq(1 - q), txDepth, 40);
            Ring(ui, rxAt, u, v, r, .008, cyan, .75 * Sq(1 - q), rxDepth, 40);
        }
        if (phase.Mode == BeamMode.Stop && cut < .3)   // the iris closes
            Ring(ui, txAt, u, v, Mix(.195, .02, Smooth(cut / .3, 0, 1)), .012, cyan, .6 * (1 - cut / .3), txDepth, 36);
    }

    // The cross-section in one sheet: the colours never overlap, so the white core stays white. The beam leaves the lens at 60 % of
    // its width and is full after 1.2 m. The number of pieces does not depend on the length of the link.
    private static void Sheet(UI3DSessionComponent ui, in Axis axis, ReadOnlySpan<Row> rows, double light, double width, bool taper = true)
    {
        Span<double> all = stackalloc double[2 * CutDistances.Length + 8], cuts = stackalloc double[all.Length];
        int n = 0;
        foreach (double distance in CutDistances)
            (all[n++], all[n++]) = (axis.Nearest - distance, axis.Nearest + distance);
        (all[n++], all[n++]) = (axis.From, axis.To);
        if (taper) (all[n++], all[n++]) = (.6, 1.2);
        foreach (var row in rows[1..Math.Min(5, rows.Length)])
            all[n++] = axis.Crossover(row);
        all = all[..n];
        all.Sort();
        n = 0;
        foreach (double s in all)
            if (s >= axis.From && s <= axis.To && (n == 0 || s > cuts[n - 1] + 1e-3)) cuts[n++] = s;

        Span<double> x0 = stackalloc double[rows.Length], x1 = stackalloc double[rows.Length];
        Span<float> a0 = stackalloc float[rows.Length], a1 = stackalloc float[rows.Length];
        Section(axis, rows, cuts[0], light, width, taper, x0, a0);
        for (int i = 1; i < n; i++)
        {
            Section(axis, rows, cuts[i], light, width, taper, x1, a1);
            Vector3D p = axis.At(cuts[i - 1]), q = axis.At(cuts[i]);
            for (int j = 1; j < rows.Length; j++)
                for (int side = 1; side >= -1; side -= 2)
                    Quad(ui, p + axis.Normal * (side * x0[j - 1]), q + axis.Normal * (side * x1[j - 1]),
                        q + axis.Normal * (side * x1[j]), p + axis.Normal * (side * x0[j]),
                        rows[j - 1].Color, rows[j].Color, a0[j - 1], a1[j - 1], a1[j], a0[j]);
            x1.CopyTo(x0);
            a1.CopyTo(a0);
        }
    }

    private static void Section(in Axis axis, ReadOnlySpan<Row> rows, double s, double light, double width, bool taper,
        Span<double> x, Span<float> alpha)
    {
        double depth = axis.Depth(s), inside = axis.Inside(s);
        if (taper) width *= Math.Min(1, .6 + .4 * s / 1.2);
        for (int j = 0; j < rows.Length; j++)
        {
            x[j] = Math.Max(rows[j].Radius, rows[j].Pixels * axis.View.MetresPerPixel * depth) * width;
            alpha[j] = Wanted(rows[j].Light * light * inside, depth);
        }
    }

    // A soft ring in the plane of the optic.
    private static void Ring(UI3DSessionComponent ui, Vector3D centre, Vector3D u, Vector3D v, double radius, double width, Vector3 color,
        double light, double depth, int segments) =>
        Disc(ui, centre, u, v, [new(Math.Max(0, radius - width), 0, color, 0), new(radius, 0, color, light), new(radius + width, 0, color, 0)],
            depth, segments);

    // A camera-facing point of light, a size in metres near and in pixels far away: an end-on beam at any range (native flares end at 100 m).
    private static void Glint(UI3DSessionComponent ui, in View view, Vector3D at, ReadOnlySpan<Row> rows, double level)
    {
        double depth = Vector3D.Dot(at, view.Forward);
        if (depth < view.Near || level <= 0) return;
        Span<Row> sized = stackalloc Row[rows.Length];
        for (int i = 0; i < rows.Length; i++)
            sized[i] = new(Math.Max(rows[i].Radius, rows[i].Pixels * view.MetresPerPixel * depth), 0,
                Vector3.Lerp(Deep * .8f, rows[i].Color, (float)Math.Min(1, .25 + level)), rows[i].Light * level);
        Disc(ui, at, view.Right, view.Up, sized, depth, 16);
    }

    private static void Disc(UI3DSessionComponent ui, Vector3D centre, Vector3D u, Vector3D v, ReadOnlySpan<Row> rows, double depth, int segments)
    {
        Span<Vector3D> spokes = stackalloc Vector3D[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            var (sin, cos) = Math.SinCos(Math.Tau * i / segments);
            spokes[i] = u * cos + v * sin;
        }
        for (int j = 1; j < rows.Length; j++)
        {
            var (inner, outer) = (rows[j - 1], rows[j]);
            float a0 = Wanted(inner.Light, depth), a1 = Wanted(outer.Light, depth);
            for (int i = 0; i < segments; i++)
                Quad(ui, centre + spokes[i] * inner.Radius, centre + spokes[i + 1] * inner.Radius, centre + spokes[i + 1] * outer.Radius,
                    centre + spokes[i] * outer.Radius, inner.Color, outer.Color, a0, a0, a1, a1);
        }
    }

    private static void Streak(UI3DSessionComponent ui, in View view, Vector3D at, Vector3D along, Vector3D across, double half, double width, double light)
    {
        double depth = Vector3D.Dot(at, view.Forward);
        if (depth < view.Near || light <= 0) return;
        width = Math.Max(width, 1.1 * view.MetresPerPixel * depth);
        float a = Wanted(light, depth), b = a * .45f;
        for (int s = 1; s >= -1; s -= 2)
            for (int t = 1; t >= -1; t -= 2)
            {
                Vector3D middle = at + along * (s * half * .3), end = at + along * (s * half), side = across * (t * width);
                Quad(ui, at, middle, middle + side * .7, at + side, Ice, Ice, a, b, 0, 0);
                Quad(ui, middle, end, end, middle + side * .7, Ice, Ice, b, 0, 0, 0);
            }
    }

    private static void Quad(UI3DSessionComponent ui, Vector3D p0, Vector3D p1, Vector3D p2, Vector3D p3, Vector3 low, Vector3 high,
        float a0, float a1, float a2, float a3)
    {
        if (!(a0 > .001f || a1 > .001f || a2 > .001f || a3 > .001f)) return;
        var middle = new Vector2(.5f, .5f);   // solid shading softens only where a coordinate nears 0 or 1: the vertex alpha does that here
        ui.DrawQuad((Vector3)p0, Color(low, a0), middle, Vector2.One, (Vector3)p1, Color(low, a1), middle, Vector2.One,
            (Vector3)p2, Color(high, a2), middle, Vector2.One, (Vector3)p3, Color(high, a3), middle, Vector2.One,
            1f, shadeType: UI3DSessionComponent.ShadeType.Solid);
    }

    private static ColorSRGB Color(Vector3 rgb, float alpha) => new(rgb.X, rgb.Y, rgb.Z, alpha);

    // Beyond about 60 m the transparency pass cannot store low weights exactly: a lone soft layer comes out as colour x alpha squared.
    // Asking for more alpha there keeps the look constant.
    private static float Wanted(double light, double depth)
    {
        if (light <= 0) return 0;
        double weight = Math.Clamp(Math.Pow(1 / (1 + depth / 200), 8), .01, 1);
        return (float)Math.Min(1, Math.Max(light, Math.Sqrt(.01 * light / weight)));
    }

    private static double Sq(double x) => x * x;
    private static double Mix(double a, double b, double t) => a + (b - a) * t;

    private static double Smooth(double x, double from, double to)
    {
        x = Math.Clamp((x - from) / (to - from), 0, 1);
        return x * x * (3 - 2 * x);
    }
}
#endif
