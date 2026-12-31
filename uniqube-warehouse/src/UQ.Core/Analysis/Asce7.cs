namespace UQ.Core.Analysis;

/// <summary>ASCE 7-16 loads used by the warehouse design: velocity pressure (chapter 26), low-rise MWFRS coefficients (figure 28.3-1),
/// components and cladding (chapter 30), roof live load reduction (4.8) and the equivalent lateral force coefficient (12.8).</summary>
public static class Asce7
{
    public const double Kd = 0.85;

    public static double Kz(double z, string exposure)
    {
        var (alpha, zg) = exposure switch { "B" => (7.0, 365.76), "D" => (11.5, 213.36), _ => (9.5, 274.32) };
        return 2.01 * Math.Pow(Math.Max(z, 4.57) / zg, 2 / alpha);
    }

    /// <summary>Velocity pressure at height z, kN/m².</summary>
    public static double Q(double z, DesignInput i) => 0.613 * Kz(z, i.Exposure) * i.Kzt * Kd * i.Ke * i.V * i.V / 1000;

    public static double GCpi(string enclosure) => enclosure switch { "open" => 0.0, "partially enclosed" => 0.55, _ => 0.18 };

    static readonly string[] ZonesA = ["1", "2", "3", "4", "1E", "2E", "3E", "4E"];
    static readonly double[] A0 = [0.40, -0.69, -0.37, -0.29, 0.61, -1.07, -0.53, -0.43];
    static readonly double[] A20 = [0.53, -0.69, -0.48, -0.43, 0.80, -1.07, -0.69, -0.64];
    static readonly double[] A30 = [0.56, 0.21, -0.43, -0.37, 0.69, 0.27, -0.53, -0.48];
    static readonly double[] A90 = [0.56, 0.56, -0.37, -0.37, 0.69, 0.69, -0.48, -0.48];

    /// <summary>Load case A (transverse) coefficients GCpf for roof angle θ (degrees), zones 1–4 and 1E–4E.</summary>
    public static Dictionary<string, double> CaseA(double theta)
    {
        var o = new Dictionary<string, double>();
        for (int z = 0; z < ZonesA.Length; z++)
        {
            double v = theta <= 5 ? A0[z]
                : theta <= 20 ? A0[z] + (A20[z] - A0[z]) * (theta - 5) / 15
                : theta <= 30 ? A20[z] + (A30[z] - A20[z]) * (theta - 20) / 10
                : theta <= 45 ? A30[z]
                : A30[z] + (A90[z] - A30[z]) * (theta - 45) / 45;
            o[ZonesA[z]] = Math.Round(v, 3);
        }
        return o;
    }

    /// <summary>Load case B (longitudinal) coefficients, independent of θ.</summary>
    public static Dictionary<string, double> CaseB() => new()
    {
        ["z1"] = -0.45, ["z2"] = -0.69, ["z3"] = -0.37, ["z4"] = -0.45, ["z5"] = 0.40, ["z6"] = -0.29,
        ["z1E"] = -0.48, ["z2E"] = -1.07, ["z3E"] = -0.53, ["z4E"] = -0.48, ["z5E"] = 0.61, ["z6E"] = -0.43,
    };

    /// <summary>Reduced roof live load factor R1·R2 for tributary area At (m²).</summary>
    public static double LiveReduction(double at, double thetaDeg)
    {
        double r1 = at <= 18.58 ? 1 : at >= 55.74 ? 0.6 : 1.2 - 0.011 * at;
        double f = 0.12 * Math.Tan(thetaDeg * Math.PI / 180) * 100;
        double r2 = f <= 4 ? 1 : f >= 12 ? 0.6 : 1.2 - 0.05 * f;
        return r1 * r2;
    }

    public static double Cs(DesignInput i) => i.SDS / (i.R / i.Ie);

    const double Ft2 = 0.09290304;

    /// <summary>Components and cladding GCp of gable roofs 7° &lt; θ ≤ 20° (figure 30.3-2B) as the design tool takes them, log-linear in the effective
    /// area between 10 and 300 ft²: interior zones −2.0 → −0.5, edge and corner zones −3.6 → −2.04, positive 0.7 → 0.3 (to 100 ft²).</summary>
    public static (double pos, double interior, double edge) RoofCC(double areaM2)
    {
        double lg = Math.Log10(Math.Clamp(areaM2 / Ft2, 10, 300)) - 1;
        double pos = 0.7 - 0.3 * Math.Min(lg, 1);
        double interior = -2.0 + 1.5 / Math.Log10(30) * lg;
        double edge = -3.6 + 1.05937 * lg;
        return (pos, interior, edge);
    }

    /// <summary>Components and cladding GCp for walls (figure 30.3-1), zones 4 and 5, reduced 10 % for θ ≤ 10°.</summary>
    public static (double pos, double neg) WallCC(string zone, double area, double theta)
    {
        double a = Math.Clamp(area, 10 * Ft2, 500 * Ft2);
        double f = Math.Log10(a / (10 * Ft2)) / Math.Log10(50);
        double pos = 1.0 + (0.7 - 1.0) * Math.Min(f, 1);
        double neg = zone == "5" ? -1.4 + (-0.8 + 1.4) * f : -1.1 + (-0.8 + 1.1) * f;
        double k = theta <= 10 ? 0.9 : 1.0;
        return (pos * k, neg * k);
    }
}
