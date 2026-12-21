namespace UQ.Core.Geometry;

public readonly record struct Vec2(double X, double Y)
{
    public static Vec2 operator +(Vec2 a, Vec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Vec2 operator -(Vec2 a, Vec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static Vec2 operator *(Vec2 a, double k) => new(a.X * k, a.Y * k);
    public static Vec2 operator *(double k, Vec2 a) => new(a.X * k, a.Y * k);
    public double Dot(Vec2 b) => X * b.X + Y * b.Y;
    public double Cross(Vec2 b) => X * b.Y - Y * b.X;
    public double Length => Math.Sqrt(X * X + Y * Y);
    public Vec2 Unit => this * (1.0 / Length);
    /// <summary>Turned 90° anticlockwise.</summary>
    public Vec2 Perp => new(-Y, X);
    public static Vec2 Dir(double angle) => new(Math.Cos(angle), Math.Sin(angle));
}

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vec3 operator *(double k, Vec3 a) => new(a.X * k, a.Y * k, a.Z * k);
    public static Vec3 operator -(Vec3 a) => new(-a.X, -a.Y, -a.Z);
    public double Dot(Vec3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Vec3 Cross(Vec3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public Vec3 Unit => this * (1.0 / Length);
    public static readonly Vec3 UnitX = new(1, 0, 0), UnitY = new(0, 1, 0), UnitZ = new(0, 0, 1);
    /// <summary>A point of a frame plane (x across, z up) on frame line y.</summary>
    public static Vec3 InFrame(Vec2 p, double y) => new(p.X, y, p.Y);
}

public static class Polygon
{
    public static double Area(IReadOnlyList<Vec2> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++) a += p[i].Cross(p[(i + 1) % p.Count]);
        return Math.Abs(a) / 2;
    }

    public static double SegDist(Vec2 p, Vec2 a, Vec2 b)
    {
        var ab = b - a;
        double l2 = ab.Dot(ab);
        double t = l2 > 0 ? Math.Clamp((p - a).Dot(ab) / l2, 0.0, 1.0) : 0.0;
        return (p - (a + ab * t)).Length;
    }

    public static bool Inside(IReadOnlyList<Vec2> poly, Vec2 p)
    {
        bool c = false;
        for (int i = 0; i < poly.Count; i++)
        {
            Vec2 a = poly[i], b = poly[(i + 1) % poly.Count];
            if ((a.Y > p.Y) != (b.Y > p.Y))
            {
                double x = a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                if (x > p.X) c = !c;
            }
        }
        return c;
    }

    /// <summary>Minimum distance between two polygons, 0 if they overlap (toolkit poly_gap).</summary>
    public static double Gap(IReadOnlyList<Vec2> P, IReadOnlyList<Vec2> Q)
    {
        if (P.Any(p => Inside(Q, p)) || Q.Any(q => Inside(P, q))) return 0.0;
        double d = double.MaxValue;
        for (int i = 0; i < Q.Count; i++)
            foreach (var p in P) d = Math.Min(d, SegDist(p, Q[i], Q[(i + 1) % Q.Count]));
        for (int i = 0; i < P.Count; i++)
            foreach (var q in Q) d = Math.Min(d, SegDist(q, P[i], P[(i + 1) % P.Count]));
        return d;
    }

    public static bool IsCounterClockwise(IReadOnlyList<Vec2> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++) a += p[i].Cross(p[(i + 1) % p.Count]);
        return a > 0;
    }

    /// <summary>Offset a polyline to both sides by half the wall thickness and close it: a thin-walled profile outline.</summary>
    public static List<Vec2> ThickPolyline(IReadOnlyList<Vec2> line, double t)
    {
        int n = line.Count;
        var left = new List<Vec2>(n);
        var right = new List<Vec2>(n);
        for (int i = 0; i < n; i++)
        {
            Vec2 nrm;
            double scale = 1.0;
            if (i == 0) nrm = (line[1] - line[0]).Unit.Perp;
            else if (i == n - 1) nrm = (line[i] - line[i - 1]).Unit.Perp;
            else
            {
                var n1 = (line[i] - line[i - 1]).Unit.Perp;
                var n2 = (line[i + 1] - line[i]).Unit.Perp;
                var sum = n1 + n2;
                nrm = sum.Length < 1e-9 ? n1 : sum.Unit;
                double c = nrm.Dot(n1);
                scale = c > 0.2 ? 1.0 / c : 5.0;
            }
            left.Add(line[i] + nrm * (t / 2 * scale));
            right.Add(line[i] - nrm * (t / 2 * scale));
        }
        right.Reverse();
        left.AddRange(right);
        return left;
    }
}
