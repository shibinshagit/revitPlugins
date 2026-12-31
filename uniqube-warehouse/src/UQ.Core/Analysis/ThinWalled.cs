using UQ.Core.Geometry;

namespace UQ.Core.Analysis;

/// <summary>Gross properties of an open thin-walled section given as a wall centreline polyline (mm).
/// Coordinates: x along the flanges (from the back of the web), y along the web.</summary>
public sealed record ThinWalledProps(double A, double Xc, double Yc, double Ix, double Iy, double J, double Cw, double Xo, double Ymax)
{
    /// <summary>Shear centre x relative to the centroid (negative: on the web side, away from the flanges).</summary>
    public double X0 => Xo - Xc;
    public double Rx => Math.Sqrt(Ix / A);
    public double Ry => Math.Sqrt(Iy / A);
    public double Ro => Math.Sqrt(Rx * Rx + Ry * Ry + X0 * X0);
    public double Sx => Ix / Ymax;

    public static ThinWalledProps Of(IReadOnlyList<Vec2> pts, double t, double ymax)
    {
        int n = pts.Count;
        double A = 0, Sx = 0, Sy = 0;
        for (int i = 0; i + 1 < n; i++)
        {
            double L = (pts[i + 1] - pts[i]).Length;
            A += L * t;
            Sx += L * t * (pts[i].X + pts[i + 1].X) / 2;
            Sy += L * t * (pts[i].Y + pts[i + 1].Y) / 2;
        }
        double xc = Sx / A, yc = Sy / A;
        double Ix = 0, Iy = 0, Ixy = 0, J = 0;
        var w = new double[n];
        for (int i = 0; i + 1 < n; i++)
        {
            double L = (pts[i + 1] - pts[i]).Length;
            double x1 = pts[i].X - xc, x2 = pts[i + 1].X - xc, y1 = pts[i].Y - yc, y2 = pts[i + 1].Y - yc;
            Ix += Int(y1, y2, y1, y2, L, t);
            Iy += Int(x1, x2, x1, x2, L, t);
            Ixy += Int(x1, x2, y1, y2, L, t);
            J += L * t * t * t / 3;
            w[i + 1] = w[i] + (x1 * y2 - x2 * y1);
        }
        // sectorial coordinate about the centroid; the shear centre minimises the warping constant
        double Iwx = 0, Iwy = 0;
        for (int i = 0; i + 1 < n; i++)
        {
            double L = (pts[i + 1] - pts[i]).Length;
            Iwx += Int(w[i], w[i + 1], pts[i].Y - yc, pts[i + 1].Y - yc, L, t);
            Iwy += Int(w[i], w[i + 1], pts[i].X - xc, pts[i + 1].X - xc, L, t);
        }
        double det = Ix * Iy - Ixy * Ixy;
        double dx = (Iy * Iwx - Ixy * Iwy) / det, dy = -(Ix * Iwy - Ixy * Iwx) / det;
        var ws = new double[n];
        double mean = 0;
        for (int i = 0; i < n; i++) ws[i] = w[i] - dx * (pts[i].Y - yc) + dy * (pts[i].X - xc);
        for (int i = 0; i + 1 < n; i++) mean += (pts[i + 1] - pts[i]).Length * t * (ws[i] + ws[i + 1]) / 2;
        mean /= A;
        double Cw = 0;
        for (int i = 0; i + 1 < n; i++)
        {
            double L = (pts[i + 1] - pts[i]).Length;
            Cw += Int(ws[i] - mean, ws[i + 1] - mean, ws[i] - mean, ws[i + 1] - mean, L, t);
        }
        return new ThinWalledProps(A, xc, yc, Ix, Iy, J, Cw, xc + dx, ymax);
    }

    /// <summary>∫ f g dA over a straight wall segment with f and g linear along it.</summary>
    static double Int(double f1, double f2, double g1, double g2, double L, double t) =>
        L * t * ((f1 * g1 + f2 * g2) / 3 + (f1 * g2 + f2 * g1) / 6);

    /// <summary>The polyline with every corner replaced by a centreline arc of radius rc (90° corners) or rcSmall (other bends).</summary>
    public static List<Vec2> Fillet(IReadOnlyList<Vec2> p, double rc, double rcSmall, int seg = 8)
    {
        var o = new List<Vec2> { p[0] };
        for (int i = 1; i + 1 < p.Count; i++)
        {
            var u = (p[i - 1] - p[i]).Unit;
            var v = (p[i + 1] - p[i]).Unit;
            double lu = (p[i - 1] - p[i]).Length, lv = (p[i + 1] - p[i]).Length;
            double ang = Math.Acos(Math.Clamp(u.Dot(v), -1, 1));
            double r = Math.Abs(Math.PI - ang - Math.PI / 2) < 0.1 ? rc : rcSmall;
            if (r <= 0 || ang > Math.PI - 1e-6) { o.Add(p[i]); continue; }
            double cu = i == 1 ? 0.999 : 0.5, cv = i + 2 == p.Count ? 0.999 : 0.5;
            double d = Math.Min(r / Math.Tan(ang / 2), Math.Min(lu * cu, lv * cv));
            r = d * Math.Tan(ang / 2);
            var s = p[i] + u * d;
            var e = p[i] + v * d;
            var bis = (u + v).Unit;
            var c = p[i] + bis * (r / Math.Sin(ang / 2));
            double a0 = Math.Atan2(s.Y - c.Y, s.X - c.X), a1 = Math.Atan2(e.Y - c.Y, e.X - c.X);
            double da = a1 - a0;
            while (da > Math.PI) da -= 2 * Math.PI;
            while (da < -Math.PI) da += 2 * Math.PI;
            for (int k = 0; k <= seg; k++)
            {
                double th = a0 + da * k / seg;
                o.Add(new Vec2(c.X + r * Math.Cos(th), c.Y + r * Math.Sin(th)));
            }
        }
        o.Add(p[^1]);
        return o;
    }

    public static List<Vec2> Subdivide(IReadOnlyList<Vec2> p, double maxLen)
    {
        var o = new List<Vec2> { p[0] };
        for (int i = 0; i + 1 < p.Count; i++)
        {
            double L = (p[i + 1] - p[i]).Length;
            int k = Math.Max(1, (int)Math.Ceiling(L / maxLen - 1e-9));
            for (int j = 1; j <= k; j++) o.Add(p[i] + (p[i + 1] - p[i]) * ((double)j / k));
        }
        return o;
    }
}
