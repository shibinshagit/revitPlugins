namespace UQ.Core.Frames;

/// <summary>Member end cuts at the work points (spec section 4, toolkit uq_plates_geom.py). Angles in radians, lengths in mm.</summary>
public static class JointCuts
{
    public const double Clear = 10.0;

    public static (double th, double phi) Angles(double thetaDeg)
    {
        double th = Py.Radians(thetaDeg);
        return (th, Math.Atan2(1 + Math.Sin(th), Math.Cos(th)));
    }

    /// <summary>Column top below E, and rafter end from E (negative = beyond E).</summary>
    public static (double col, double raf) Eave(double dc, double dr, double th) =>
        (dc / 2 * Math.Tan(th) + dr / 2 / Math.Cos(th) + Clear, (-dc / 2 + dr / 2 * Math.Sin(th)) / Math.Cos(th));

    /// <summary>Knee end cut from the work point on a member it meets at angle ang between the axes.</summary>
    public static double Knee(double dm, double dk, double ang) => (dm / 2 + Clear + dk / 2 * Math.Cos(ang)) / Math.Sin(ang);

    /// <summary>Rafter end short of R: square cut, bottom corners 5 mm each side of the ridge line.</summary>
    public static double Apex(double dr, double th) => (5.0 + dr / 2 * Math.Sin(th)) / Math.Cos(th);

    public static double ValleyRafter(double dr, double th) => (dr / 2 * Math.Sin(th) + 5.0) / Math.Cos(th);

    public static double ValleyColumn(double dr, double th)
    {
        double s = ValleyRafter(dr, th);
        return -(s * Math.Sin(th) - dr / 2 * Math.Cos(th)) + Clear;
    }
}
