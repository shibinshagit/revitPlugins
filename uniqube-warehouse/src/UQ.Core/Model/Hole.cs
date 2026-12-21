namespace UQ.Core.Model;

/// <summary>One hole on the L channel as made. X from the leading end, Y from mid-depth (web) or from the back of the web (flange).</summary>
public readonly record struct Hole(double X, string Face, double Y, string Type, string Gauge, string Source = "")
    : IComparable<Hole>
{
    /// <summary>Same order as a Python sort of (x, face, y, type, gauge) tuples.</summary>
    public int CompareTo(Hole o)
    {
        int c = X.CompareTo(o.X);
        if (c != 0) return c;
        c = string.CompareOrdinal(Face, o.Face);
        if (c != 0) return c;
        c = Y.CompareTo(o.Y);
        if (c != 0) return c;
        c = string.CompareOrdinal(Type, o.Type);
        return c != 0 ? c : string.CompareOrdinal(Gauge, o.Gauge);
    }

    public bool SameAs(Hole o) => CompareTo(o) == 0;
}

public static class Faces
{
    public const string Web = "WEB", FlangeTop = "FLT", FlangeBottom = "FLB";
}
