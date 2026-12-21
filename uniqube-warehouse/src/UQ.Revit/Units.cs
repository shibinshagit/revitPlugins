using Autodesk.Revit.DB;
using UQ.Core.Geometry;

namespace UQ.Revit;

/// <summary>The only place where millimetres become Revit internal units.</summary>
public static class Units
{
    public static double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
    public static double Mm(double ft) => UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters);
    public static XYZ Xyz(Vec3 mm) => new(Ft(mm.X), Ft(mm.Y), Ft(mm.Z));
    public static XYZ Dir(Vec3 v) => new XYZ(v.X, v.Y, v.Z).Normalize();
}
