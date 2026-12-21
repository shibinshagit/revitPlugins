using UQ.Core.Model;

namespace UQ.Core.Geometry;

/// <summary>Sigma channel outline (drawings UQ-01/UQ-02) in channel coordinates:
/// u from the back of the web towards the flange tips, v from mid-depth towards FLT. Dimensions on the wall centreline.</summary>
public static class SigmaProfile
{
    public const double RibCentre = 39.0, RibWidth = 29.0, RibFlat = 10.0, RibDepth = 9.5;

    public static List<Vec2> Centreline(Section s)
    {
        double t = s.T, h = s.D / 2.0 - t / 2, b = s.Flange - t / 2, c = t / 2;
        double lip = s.Lip - t / 2, ret = s.LipReturn;
        var pts = new List<Vec2>();
        if (ret > 0) pts.Add(new Vec2(b - ret, -h + lip));
        pts.Add(new Vec2(b, -h + lip));
        pts.Add(new Vec2(b, -h));
        pts.Add(new Vec2(c, -h));
        foreach (var vc in new[] { -RibCentre, RibCentre })
        {
            pts.Add(new Vec2(c, vc - RibWidth / 2));
            pts.Add(new Vec2(c + RibDepth, vc - RibFlat / 2));
            pts.Add(new Vec2(c + RibDepth, vc + RibFlat / 2));
            pts.Add(new Vec2(c, vc + RibWidth / 2));
        }
        pts.Add(new Vec2(c, h));
        pts.Add(new Vec2(b, h));
        pts.Add(new Vec2(b, h - lip));
        if (ret > 0) pts.Add(new Vec2(b - ret, h - lip));
        return pts;
    }

    public static List<Vec2> Outline(Section s) => Polygon.ThickPolyline(Centreline(s), s.T);

    /// <summary>The simple band shown at coarse detail: web and flange envelope.</summary>
    public static List<Vec2> Band(Section s) =>
        [new(0, -s.D / 2.0), new(s.Flange, -s.D / 2.0), new(s.Flange, s.D / 2.0), new(0, s.D / 2.0)];
}
