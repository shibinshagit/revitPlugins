using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Frames;

/// <summary>E12, K4, C4, ST and GF hole patterns (spec section 4, toolkit uq_frame.py).</summary>
public static class BoltGroups
{
    static readonly double[] E12X = [35.0, 100.0, 165.0];
    static readonly (string g, double y)[] E12Y = [("G2-", -123.0), ("G1-", -75.0), ("G1+", 75.0), ("G2+", 123.0)];
    static readonly (string g, double y)[] G1 = [("G1-", -75.0), ("G1+", 75.0)];

    /// <summary>12 holes at a member end: x0 = end position, sgn +1 at the leading end, -1 at the trailing end.</summary>
    public static IEnumerable<Hole> E12(double x0, int sgn, string source = "E12")
    {
        foreach (var dx in E12X)
            foreach (var (g, y) in E12Y)
                yield return new Hole(x0 + sgn * dx, Faces.Web, y, "R18", g, source);
    }

    public static IEnumerable<Hole> K4(double x0, int sgn, string source = "K4")
    {
        foreach (var dx in new[] { 35.0, 100.0 })
            foreach (var (g, y) in G1)
                yield return new Hole(x0 + sgn * dx, Faces.Web, y, "R18", g, source);
    }

    public static IEnumerable<Hole> C4(double xc, string source = "C4")
    {
        foreach (var dx in new[] { -32.5, 32.5 })
            foreach (var (g, y) in G1)
                yield return new Hole(xc + dx, Faces.Web, y, "R18", g, source);
    }

    /// <summary>ST pairs on G1 at most 600 apart between the existing web hole clusters.</summary>
    public static List<Hole> Stitches(IEnumerable<Hole> holes)
    {
        var xs = holes.Where(h => h.Face == Faces.Web).Select(h => Py.Round(h.X, 1)).Distinct().OrderBy(x => x).ToList();
        var o = new List<Hole>();
        for (int k = 0; k + 1 < xs.Count; k++)
        {
            double a = xs[k], b = xs[k + 1], gap = b - a;
            if (gap <= SigmaRules.StitchMax) continue;
            int n = (int)Math.Ceiling(gap / SigmaRules.StitchMax) - 1;
            for (int i = 1; i <= n; i++)
            {
                double x = Py.Round(a + gap * i / (n + 1), 1);
                o.Add(new Hole(x, Faces.Web, -75.0, "R18", "G1-", "ST"));
                o.Add(new Hole(x, Faces.Web, 75.0, "R18", "G1+", "ST"));
            }
        }
        return o;
    }

    public static Hole Flange(double x, string face, string source = "GF") =>
        new(Py.Round(x, 1), face, SigmaRules.GF, "S18X30", "GF", source);

    /// <summary>Move a nominal flange-hole position along the member, towards its middle, until it is 50 mm
    /// from every G2 web hole (R19). Throws when no clear position exists.</summary>
    public static double ClearX(double x, IEnumerable<Hole> holes, double length, string what)
    {
        var g2 = holes.Where(h => h.Face == Faces.Web && h.Gauge.StartsWith("G2")).Select(h => h.X).OrderBy(v => v).ToList();
        x = Math.Min(Math.Max(x, 35.0), length - 35.0);
        for (int it = 0; it < 10; it++)
        {
            var near = g2.Where(gx => Math.Abs(gx - x) < SigmaRules.FlangeG2Clear - 1e-6).ToList();
            if (near.Count == 0) break;
            x = x < length / 2 ? near.Max() + SigmaRules.FlangeG2Clear : near.Min() - SigmaRules.FlangeG2Clear;
        }
        x = Py.Round(x, 1);
        if (!(35.0 <= x && x <= length - 35.0)) throw new InvalidOperationException($"{what}: no clear position on a {Py.Fmt(length, 1)} mm member");
        return x;
    }
}
