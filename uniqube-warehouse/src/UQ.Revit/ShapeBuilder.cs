using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using UQ.Core.Building;
using UQ.Core.Catalogue;
using UQ.Core.Geometry;
using static UQ.Revit.Units;

namespace UQ.Revit;

/// <summary>Solids for members, plates and bases. Members get the true sigma profile; holes, bolts and stitches stay data.</summary>
public static class ShapeBuilder
{
    const double MinSegMm = 1.0;

    public static List<GeometryObject> Member(MemberInstance m, SolidOptions opt)
    {
        var axis = Dir(m.Axis);
        var top = Dir(m.Top);
        var origin = Xyz(m.Start);
        double len = Ft(m.Length);
        var outline = SigmaProfile.Outline(m.Section);
        var band = SigmaProfile.Band(m.Section);
        var o = new List<GeometryObject>();
        if (m.Section.Pair)
        {
            var lat = Math.Abs(axis.Y) < 1e-6 ? XYZ.BasisY : top.CrossProduct(axis).Normalize();
            foreach (int side in new[] { -1, 1 })
            {
                XYZ P(Vec2 p) => origin + top * Ft(p.Y) + lat * (side * Ft(5.0 + p.X));
                o.Add(ExtrudeOrBand(outline.Select(P).ToList(), band.Select(P).ToList(), axis, len, opt));
            }
        }
        else
        {
            var open = Dir(m.Open);
            XYZ P(Vec2 p) => origin + top * Ft(p.Y) + open * Ft(p.X);
            o.Add(ExtrudeOrBand(outline.Select(P).ToList(), band.Select(P).ToList(), axis, len, opt));
        }
        return o;
    }

    /// <summary>Frame gusset: the catalogue outline placed at its work point in the gap plane, 10 mm thick.</summary>
    public static List<GeometryObject> FramePlate(JointInstance j, Plate p, SolidOptions opt)
    {
        var poly = p.Placed(j.WorkPoint, j.RightHand);
        double half = p.T / 2;
        var pts = poly.Select(v => Xyz(new Vec3(v.X, j.Y - half, v.Y))).ToList();
        return [Extrude(pts, XYZ.BasisY, Ft(p.T), opt)];
    }

    /// <summary>Base weldment: base plate (top at Z = 0) and the fin in the gap.</summary>
    public static List<GeometryObject> Base(JointInstance j, PlateCatalogue cat, SolidOptions opt)
    {
        var o = new List<GeometryObject>();
        var bp = cat.Find(j.Plates[0]);
        if (bp is not null)
        {
            double w = bp.Outline.Max(v => v.X), l = bp.Outline.Max(v => v.Y), t = bp.T;
            double x0 = j.WorkPoint.X - w / 2, y0 = j.Y - l / 2;
            o.Add(Extrude(Rect(new Vec3(x0, y0, -t), new Vec3(w, 0, 0), new Vec3(0, l, 0)), XYZ.BasisZ, Ft(t), opt));
        }
        var fin = j.Plates.Count > 1 ? cat.Find(j.Plates[1]) : null;
        if (fin is not null)
        {
            double w = fin.Outline.Max(v => v.X), h = fin.Outline.Max(v => v.Y);
            o.Add(Extrude(Rect(new Vec3(j.WorkPoint.X - w / 2, j.Y - fin.T / 2, 0), new Vec3(w, 0, 0), new Vec3(0, 0, h)), XYZ.BasisY, Ft(fin.T), opt));
        }
        return o;
    }

    /// <summary>Bent parts (GB-1, GB-2, GT-1) as simple blocks until their families exist.</summary>
    public static List<GeometryObject> Bent(JointInstance j, SolidOptions opt)
    {
        double s = j.Mark == "GT-1" ? 120 : 200, t = j.Mark == "GT-1" ? 6 : 10;
        double z = j.Mark == "GT-1" ? j.WorkPoint.Y - 300 : -t;
        return [Extrude(Rect(new Vec3(j.WorkPoint.X - s / 2, j.Y - s / 2, z), new Vec3(s, 0, 0), new Vec3(0, s, 0)), XYZ.BasisZ, Ft(t), opt)];
    }

    static List<XYZ> Rect(Vec3 o, Vec3 a, Vec3 b) => [Xyz(o), Xyz(o + a), Xyz(o + a + b), Xyz(o + b)];

    static Solid ExtrudeOrBand(List<XYZ> outline, List<XYZ> band, XYZ dir, double len, SolidOptions opt)
    {
        try { return Extrude(outline, dir, len, opt); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return Extrude(band, dir, len, opt); }
        catch (ArgumentException) { return Extrude(band, dir, len, opt); }
    }

    public static Solid Extrude(List<XYZ> pts, XYZ dir, double len, SolidOptions opt)
    {
        var clean = new List<XYZ>();
        double tol = Ft(MinSegMm);
        foreach (var p in pts)
            if (clean.Count == 0 || clean[^1].DistanceTo(p) > tol) clean.Add(p);
        while (clean.Count > 2 && clean[^1].DistanceTo(clean[0]) <= tol) clean.RemoveAt(clean.Count - 1);
        var loop = new CurveLoop();
        for (int i = 0; i < clean.Count; i++) loop.Append(Line.CreateBound(clean[i], clean[(i + 1) % clean.Count]));
        try { return GeometryCreationUtilities.CreateExtrusionGeometry([loop], dir, len, opt); }
        catch (Autodesk.Revit.Exceptions.ApplicationException)
        {
            loop.Flip();
            return GeometryCreationUtilities.CreateExtrusionGeometry([loop], dir, len, opt);
        }
    }

    static string R(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    static string R(Vec3 v) => $"{R(v.X)},{R(v.Y)},{R(v.Z)}";

    /// <summary>What was built: a second build with the same design leaves an element alone when this is unchanged.</summary>
    public static string Signature(MemberInstance m) =>
        Hash($"M|{m.Section.Id}|{m.Section.Pair}|{R(m.Start)}|{R(m.Axis)}|{R(m.Top)}|{R(m.Open)}|{R(m.Length)}|{m.Mark}|{m.Batch}|{m.Provisional}|" +
             (m.Type is null ? "" : string.Join(";", m.Type.Holes.Select(h => $"{R(h.X)}{h.Face}{R(h.Y)}{h.Type}{h.Gauge}"))));

    /// <summary>A bracing rod: a 12-sided prism of the rod diameter between its end points.</summary>
    public static List<GeometryObject> Rod(RodInstance r, SolidOptions opt)
    {
        var a = Units.Xyz(r.A);
        var axis = Units.Xyz(r.B) - a;
        var dir = axis.Normalize();
        var u = Math.Abs(dir.Z) < 0.9 ? dir.CrossProduct(XYZ.BasisZ).Normalize() : dir.CrossProduct(XYZ.BasisX).Normalize();
        var v = dir.CrossProduct(u);
        double rad = Ft(r.Dia / 2);
        var pts = Enumerable.Range(0, 12).Select(k => a + (u * Math.Cos(k * Math.PI / 6) + v * Math.Sin(k * Math.PI / 6)) * rad).ToList();
        return [Extrude(pts, dir, axis.GetLength(), opt)];
    }

    public static string Signature(RodInstance r) => Hash($"R|{R(r.A)}|{R(r.B)}|{R(r.Dia)}");

    public static string Signature(JointInstance j) =>
        Hash($"J|{j.Mark}|{string.Join("+", j.Plates)}|{R(j.WorkPoint.X)},{R(j.WorkPoint.Y)}|{R(j.Y)}|{j.RightHand}|{j.Bolts}|{string.Join(",", j.Members)}");

    static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..16];
}
