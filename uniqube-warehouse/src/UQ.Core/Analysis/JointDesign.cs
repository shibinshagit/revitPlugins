namespace UQ.Core.Analysis;

/// <summary>Design forces at a frame joint: the governing member-end forces over the strength combinations (kN, kN·m).</summary>
public sealed record JointForce(double M, double V, double N, string Combo);

/// <summary>A bolt group check (AISC J3): the elastic force on the most loaded bolt against bolt shear and bearing on the member webs.</summary>
public sealed record BoltCheck(string Key, int N, double FMax, double Cap, string Gov, double U, JointForce Force);

/// <summary>Moment joints of a portal frame (eave, valley, ridge, knee ends), all on the UNIQUBE standard 4 × 3 M16 bolt pattern through both webs of the pair.</summary>
public sealed class JointDesign
{
    public const int Rows = 4, Cols = 3;
    public const double Pitch = 91, Gauge = 65, BoltDia = 16;
    /// <summary>Nominal shear stress of the 8.8 bolts, threads included (MPa).</summary>
    public const double Fnv = 372;
    /// <summary>φ·C·mf for bearing of the bolts on one web (AISI J3.3.1 with the UNIQUBE cleat detail).</summary>
    public const double BearingFactor = 2.394;

    public Dictionary<string, JointForce> Joints { get; } = [];
    public Dictionary<string, BoltCheck> Bolts { get; } = [];

    public static int BoltCount => Rows * Cols;
    static double Ab => Math.PI * BoltDia * BoltDia / 4;
    public static double ShearCap => 0.75 * Fnv * Ab * 2 / 1000;
    public static double BearingCap(double t, double fu) => 2 * BearingFactor * BoltDia * t * fu / 1000;

    static readonly double Ip = Polar();
    static double Polar()
    {
        double s = 0;
        for (int r = 0; r < Rows; r++)
            for (int c = 0; c < Cols; c++)
            {
                double y = (r - (Rows - 1) / 2.0) * Pitch, x = (c - (Cols - 1) / 2.0) * Gauge;
                s += x * x + y * y;
            }
        return s;
    }

    /// <summary>Resultant on the corner bolt: the moment about the group centroid plus N and V shared equally (kN).</summary>
    public static double FMax(double M, double V, double N)
    {
        double ym = (Rows - 1) / 2.0 * Pitch, xm = (Cols - 1) / 2.0 * Gauge, m = Math.Abs(M) * 1000;
        double fx = m * ym / Ip + Math.Abs(N) / BoltCount, fy = m * xm / Ip + Math.Abs(V) / BoltCount;
        return Math.Sqrt(fx * fx + fy * fy);
    }

    public JointDesign(PortalDesign d)
    {
        var m = d.Model;
        var f = m.Frame;
        var eaves = m.EaveNodes.ToHashSet();
        var ridges = m.RidgeNodes.ToHashSet();
        int ext0 = m.EaveNodes.Count > 0 ? m.EaveNodes[0] : -1, ext1 = m.EaveNodes.Count > 0 ? m.EaveNodes[^1] : -1;

        void Take(string key, JointForce j)
        {
            if (!Joints.TryGetValue(key, out var o) || FMax(j.M, j.V, j.N) > FMax(o.M, o.V, o.N)) Joints[key] = j;
        }

        foreach (var c in d.Combos)
        {
            var r = d.Solve(c);
            foreach (var mem in m.Members)
            {
                if (mem.Group == "raf")
                {
                    var (e0, _, _) = mem.Elements[0];
                    var (e1, _, l1) = mem.Elements[^1];
                    foreach (var (e, s, node) in new[] { (e0, 0.0, f.Elements[e0].I), (e1, l1, f.Elements[e1].J) })
                    {
                        var (n, v, mm) = r.At(e, s);
                        Take(node == ext0 || node == ext1 ? "eave" : "valley", new(mm, v, n, c.Name));
                    }
                    foreach (var (e, _, l) in mem.Elements)
                        if (ridges.Contains(f.Elements[e].J))
                        {
                            var (n, v, mm) = r.At(e, l);
                            Take("ridge", new(mm, v, n, c.Name));
                        }
                }
                else if (mem.Group == "knee")
                {
                    var (e, _, _) = mem.Elements[0];
                    var (n, v, mm) = r.At(e, 0);
                    Take("knee", new(mm, v, n, c.Name));
                }
            }
        }

        double fu = m.Input.Fu;
        var raf = m.Members.First(x => x.Group == "raf").Section;
        var colExt = m.Members.First(x => x.Group == "colExt").Section;
        void Bolt(string key, string joint, double t)
        {
            if (!Joints.TryGetValue(joint, out var j)) return;
            double fmax = FMax(j.M, j.V, j.N), bearing = BearingCap(t, fu), shear = ShearCap;
            bool b = bearing < shear;
            double cap = b ? bearing : shear;
            Bolts[key] = new BoltCheck(key, BoltCount, fmax, cap, b ? "bearing on member webs (J3.3)" : "bolt shear (J3.4)", fmax / cap, j);
        }
        Bolt("eaveRafter", "eave", raf.T);
        Bolt("eaveColumn", "eave", colExt.T);
        Bolt("ridge", "ridge", raf.T);
        if (m.Input.NSpans > 1) Bolt("valley", "valley", raf.T);
        Bolt("kneeEnd", "knee", raf.T);
    }
}
