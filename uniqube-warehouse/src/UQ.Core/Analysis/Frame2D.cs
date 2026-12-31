namespace UQ.Core.Analysis;

/// <summary>Linear elastic plane frame (direct stiffness), units kN and m. Element local x runs from node I to node J,
/// local y is x turned +90°. Positive bending moment compresses the +y face.</summary>
public sealed class Frame2D
{
    public sealed record Element(int I, int J, double EA, double EI, bool HingeI = false, bool HingeJ = false, string Tag = "")
    {
        public int Index { get; init; }
    }

    /// <summary>Distributed load on an element per metre of its length, in local axes (qx along, qy across), or in global axes.</summary>
    public sealed record ElementLoad(int Element, double Qx, double Qy);

    public sealed class LoadCase(string name)
    {
        public string Name { get; } = name;
        public List<(int node, double fx, double fz, double m)> Nodal { get; } = [];
        public List<ElementLoad> Local { get; } = [];
        /// <summary>Uniform temperature change (strain) and through-depth curvature per element (1/m, + = +y face shortens).</summary>
        public List<(int element, double strain, double curvature)> Thermal { get; } = [];

        public void Global(Frame2D f, int e, double qX, double qZ, bool perHorizontal = false)
        {
            var (c, s, L) = f.Dir(e);
            double k = perHorizontal ? Math.Abs(c) : 1.0;
            Local.Add(new ElementLoad(e, (qX * c + qZ * s) * k, (-qX * s + qZ * c) * k));
        }
    }

    public readonly List<(double X, double Z)> Nodes = [];
    public readonly List<Element> Elements = [];
    public readonly Dictionary<int, (bool x, bool z, bool r)> Supports = [];

    public int Node(double x, double z)
    {
        for (int i = 0; i < Nodes.Count; i++)
            if (Math.Abs(Nodes[i].X - x) < 1e-7 && Math.Abs(Nodes[i].Z - z) < 1e-7) return i;
        Nodes.Add((x, z));
        return Nodes.Count - 1;
    }

    public int Add(Element e)
    {
        Elements.Add(e with { Index = Elements.Count });
        return Elements.Count - 1;
    }

    public (double c, double s, double L) Dir(int e)
    {
        var el = Elements[e];
        double dx = Nodes[el.J].X - Nodes[el.I].X, dz = Nodes[el.J].Z - Nodes[el.I].Z, L = Math.Sqrt(dx * dx + dz * dz);
        return (dx / L, dz / L, L);
    }

    public sealed class Result
    {
        public required Frame2D Frame { get; init; }
        public required LoadCase Case { get; init; }
        public required double[] U { get; init; }
        /// <summary>End forces on each element in local axes: Fx_i, Fy_i, M_i, Fx_j, Fy_j, M_j.</summary>
        public required double[][] EndForces { get; init; }
        public required Dictionary<int, (double H, double V, double M)> Reactions { get; init; }
        public required double[][] Q { get; init; }

        /// <summary>Axial force (tension +), shear and moment at distance s (m) from node I of element e.</summary>
        public (double N, double V, double M) At(int e, double s)
        {
            var f = EndForces[e];
            double qx = Q[e][0], qy = Q[e][1];
            return (-f[0] - qx * s, f[1] + qy * s, -f[2] + s * f[1] + qy * s * s / 2);
        }

        public (double ux, double uz) Displacement(int node) => (U[3 * node], U[3 * node + 1]);
    }

    double[,]? _k;
    double[,]? _lu;
    int[]? _perm;

    double[,] Local(Element el, double L)
    {
        double a = el.EA / L, b = 12 * el.EI / (L * L * L), c = 6 * el.EI / (L * L), d = 4 * el.EI / L, e = 2 * el.EI / L;
        var k = new double[6, 6]
        {
            { a, 0, 0, -a, 0, 0 }, { 0, b, c, 0, -b, c }, { 0, c, d, 0, -c, e },
            { -a, 0, 0, a, 0, 0 }, { 0, -b, -c, 0, b, -c }, { 0, c, e, 0, -c, d },
        };
        return k;
    }

    static void Condense(double[,] k, double[] f, int r)
    {
        double krr = k[r, r];
        if (Math.Abs(krr) < 1e-14) return;
        var col = new double[6];
        for (int i = 0; i < 6; i++) col[i] = k[i, r];
        double fr = f[r];
        for (int i = 0; i < 6; i++)
        {
            for (int j = 0; j < 6; j++) k[i, j] -= col[i] * col[j] / krr;
            f[i] -= col[i] * fr / krr;
        }
        for (int i = 0; i < 6; i++) { k[i, r] = 0; k[r, i] = 0; }
        f[r] = 0;
    }

    (double[,] k, double[] feq) ElementSystem(int e, LoadCase? lc, double[]? axial = null)
    {
        var el = Elements[e];
        var (_, _, L) = Dir(e);
        var k = Local(el, L);
        if (axial is not null) AddGeometric(k, axial[e], L);
        var f = new double[6];
        if (lc is not null)
        {
            foreach (var q in lc.Local)
            {
                if (q.Element != e) continue;
                f[0] += q.Qx * L / 2; f[3] += q.Qx * L / 2;
                f[1] += q.Qy * L / 2; f[4] += q.Qy * L / 2;
                f[2] += q.Qy * L * L / 12; f[5] -= q.Qy * L * L / 12;
            }
            foreach (var (te, strain, curv) in lc.Thermal)
            {
                if (te != e) continue;
                f[0] -= el.EA * strain; f[3] += el.EA * strain;
                f[2] -= el.EI * curv; f[5] += el.EI * curv;
            }
        }
        if (el.HingeI) Condense(k, f, 2);
        if (el.HingeJ) Condense(k, f, 5);
        return (k, f);
    }

    static double[,] T(double c, double s)
    {
        var t = new double[6, 6];
        for (int o = 0; o <= 3; o += 3)
        {
            t[o, o] = c; t[o, o + 1] = s; t[o + 1, o] = -s; t[o + 1, o + 1] = c; t[o + 2, o + 2] = 1;
        }
        return t;
    }

    void Assemble(double[]? axial = null)
    {
        int n = 3 * Nodes.Count;
        var K = new double[n, n];
        var connected = new bool[Nodes.Count];
        for (int e = 0; e < Elements.Count; e++)
        {
            var el = Elements[e];
            var (c, s, _) = Dir(e);
            var (k, _) = ElementSystem(e, null, axial);
            var t = T(c, s);
            var kg = Mul(Mul(Transpose(t), k), t);
            int[] map = [3 * el.I, 3 * el.I + 1, 3 * el.I + 2, 3 * el.J, 3 * el.J + 1, 3 * el.J + 2];
            for (int i = 0; i < 6; i++)
                for (int j = 0; j < 6; j++) K[map[i], map[j]] += kg[i, j];
            if (!el.HingeI) connected[el.I] = true;
            if (!el.HingeJ) connected[el.J] = true;
        }
        for (int i = 0; i < Nodes.Count; i++)
        {
            if (!connected[i]) K[3 * i + 2, 3 * i + 2] += 1e-6;
            if (Supports.TryGetValue(i, out var sup))
            {
                if (sup.x) Fix(K, 3 * i);
                if (sup.z) Fix(K, 3 * i + 1);
                if (sup.r) Fix(K, 3 * i + 2);
            }
        }
        _k = K;
        (_lu, _perm) = Lu(K);
    }

    static void Fix(double[,] K, int d)
    {
        int n = K.GetLength(0);
        for (int i = 0; i < n; i++) { K[i, d] = 0; K[d, i] = 0; }
        K[d, d] = 1;
    }

    /// <summary>A copy with every element's axial and flexural stiffness multiplied by f (AISC C2.3 direct analysis: 0.8).</summary>
    public Frame2D Scaled(double fEI, double fEA)
    {
        var o = new Frame2D();
        o.Nodes.AddRange(Nodes);
        foreach (var e in Elements) o.Elements.Add(e with { EA = e.EA * fEA, EI = e.EI * fEI });
        foreach (var (k, v) in Supports) o.Supports[k] = v;
        return o;
    }

    /// <summary>The factored sum of basic load cases as one case.</summary>
    public static LoadCase Combine(string name, IEnumerable<(LoadCase lc, double f)> terms)
    {
        var o = new LoadCase(name);
        foreach (var (lc, f) in terms)
        {
            o.Nodal.AddRange(lc.Nodal.Select(n => (n.node, n.fx * f, n.fz * f, n.m * f)));
            o.Local.AddRange(lc.Local.Select(q => q with { Qx = q.Qx * f, Qy = q.Qy * f }));
            o.Thermal.AddRange(lc.Thermal.Select(t => (t.element, t.strain * f, t.curvature * f)));
        }
        return o;
    }

    /// <summary>Second-order (P-Δ and P-δ) solution: the geometric stiffness of the element axial forces is iterated to convergence.</summary>
    public Result SolveSecondOrder(LoadCase lc, int iterations = 4)
    {
        var r = Solve(lc);
        for (int it = 0; it < iterations; it++)
        {
            var axial = r.EndForces.Select(f => f[3]).ToArray();   // tension +
            var saveLu = _lu; var savePerm = _perm;
            try
            {
                Assemble(axial);
                var r2 = Solve(lc, axial);
                double change = 0, size = 1e-9;
                for (int i = 0; i < r.U.Length; i++) { change = Math.Max(change, Math.Abs(r2.U[i] - r.U[i])); size = Math.Max(size, Math.Abs(r2.U[i])); }
                r = r2;
                if (change / size < 1e-4) break;
            }
            finally { _lu = saveLu; _perm = savePerm; }
        }
        return r;
    }

    static void AddGeometric(double[,] k, double N, double L)
    {
        double a = N / L;
        double[,] g =
        {
            { 0, 0, 0, 0, 0, 0 },
            { 0, 6.0 / 5, L / 10, 0, -6.0 / 5, L / 10 },
            { 0, L / 10, 2 * L * L / 15, 0, -L / 10, -L * L / 30 },
            { 0, 0, 0, 0, 0, 0 },
            { 0, -6.0 / 5, -L / 10, 0, 6.0 / 5, -L / 10 },
            { 0, L / 10, -L * L / 30, 0, -L / 10, 2 * L * L / 15 },
        };
        for (int i = 0; i < 6; i++)
            for (int j = 0; j < 6; j++) k[i, j] += a * g[i, j];
    }

    public Result Solve(LoadCase lc) => Solve(lc, null);

    Result Solve(LoadCase lc, double[]? axial)
    {
        if (_lu is null) Assemble();
        int n = 3 * Nodes.Count;
        var F = new double[n];
        foreach (var (node, fx, fz, m) in lc.Nodal) { F[3 * node] += fx; F[3 * node + 1] += fz; F[3 * node + 2] += m; }
        var feqs = new double[Elements.Count][];
        var Q = new double[Elements.Count][];
        for (int e = 0; e < Elements.Count; e++)
        {
            var el = Elements[e];
            var (c, s, _) = Dir(e);
            var (_, f) = ElementSystem(e, lc, axial);
            feqs[e] = f;
            Q[e] = [lc.Local.Where(q => q.Element == e).Sum(q => q.Qx), lc.Local.Where(q => q.Element == e).Sum(q => q.Qy)];
            var t = T(c, s);
            int[] map = [3 * el.I, 3 * el.I + 1, 3 * el.I + 2, 3 * el.J, 3 * el.J + 1, 3 * el.J + 2];
            for (int i = 0; i < 6; i++)
            {
                double g = 0;
                for (int j = 0; j < 6; j++) g += t[j, i] * f[j];
                F[map[i]] += g;
            }
        }
        var fixedDofs = new List<int>();
        foreach (var (i, sup) in Supports)
        {
            if (sup.x) fixedDofs.Add(3 * i);
            if (sup.z) fixedDofs.Add(3 * i + 1);
            if (sup.r) fixedDofs.Add(3 * i + 2);
        }
        var Fs = (double[])F.Clone();
        foreach (var d in fixedDofs) Fs[d] = 0;
        var U = LuSolve(_lu!, _perm!, Fs);
        var end = new double[Elements.Count][];
        var reactions = new Dictionary<int, (double, double, double)>();
        var R = new double[n];
        for (int e = 0; e < Elements.Count; e++)
        {
            var el = Elements[e];
            var (c, s, _) = Dir(e);
            var (k, _) = ElementSystem(e, lc, axial);
            var t = T(c, s);
            int[] map = [3 * el.I, 3 * el.I + 1, 3 * el.I + 2, 3 * el.J, 3 * el.J + 1, 3 * el.J + 2];
            var ul = new double[6];
            for (int i = 0; i < 6; i++)
                for (int j = 0; j < 6; j++) ul[i] += t[i, j] * U[map[j]];
            var fl = new double[6];
            for (int i = 0; i < 6; i++)
            {
                for (int j = 0; j < 6; j++) fl[i] += k[i, j] * ul[j];
                fl[i] -= feqs[e][i];
            }
            end[e] = fl;
            for (int i = 0; i < 6; i++)
            {
                double g = 0;
                for (int j = 0; j < 6; j++) g += t[j, i] * fl[j];
                R[map[i]] += g;
            }
        }
        foreach (var (node, fx, fz, m) in lc.Nodal) { R[3 * node] -= fx; R[3 * node + 1] -= fz; R[3 * node + 2] -= m; }
        foreach (var (i, _) in Supports) reactions[i] = (R[3 * i], R[3 * i + 1], R[3 * i + 2]);
        return new Result { Frame = this, Case = lc, U = U, EndForces = end, Reactions = reactions, Q = Q };
    }

    static double[,] Mul(double[,] a, double[,] b)
    {
        int n = a.GetLength(0), m = b.GetLength(1), p = a.GetLength(1);
        var r = new double[n, m];
        for (int i = 0; i < n; i++)
            for (int k = 0; k < p; k++)
            {
                double v = a[i, k];
                if (v == 0) continue;
                for (int j = 0; j < m; j++) r[i, j] += v * b[k, j];
            }
        return r;
    }

    static double[,] Transpose(double[,] a)
    {
        var r = new double[a.GetLength(1), a.GetLength(0)];
        for (int i = 0; i < a.GetLength(0); i++)
            for (int j = 0; j < a.GetLength(1); j++) r[j, i] = a[i, j];
        return r;
    }

    static (double[,], int[]) Lu(double[,] a)
    {
        int n = a.GetLength(0);
        var lu = (double[,])a.Clone();
        var p = Enumerable.Range(0, n).ToArray();
        for (int k = 0; k < n; k++)
        {
            int piv = k;
            double best = Math.Abs(lu[k, k]);
            for (int i = k + 1; i < n; i++)
                if (Math.Abs(lu[i, k]) > best) { best = Math.Abs(lu[i, k]); piv = i; }
            if (best < 1e-18) throw new InvalidOperationException("frame is unstable (singular stiffness)");
            if (piv != k)
            {
                for (int j = 0; j < n; j++) (lu[k, j], lu[piv, j]) = (lu[piv, j], lu[k, j]);
                (p[k], p[piv]) = (p[piv], p[k]);
            }
            for (int i = k + 1; i < n; i++)
            {
                double f = lu[i, k] /= lu[k, k];
                if (f == 0) continue;
                for (int j = k + 1; j < n; j++) lu[i, j] -= f * lu[k, j];
            }
        }
        return (lu, p);
    }

    static double[] LuSolve(double[,] lu, int[] p, double[] b)
    {
        int n = b.Length;
        var x = new double[n];
        for (int i = 0; i < n; i++)
        {
            double v = b[p[i]];
            for (int j = 0; j < i; j++) v -= lu[i, j] * x[j];
            x[i] = v;
        }
        for (int i = n - 1; i >= 0; i--)
        {
            double v = x[i];
            for (int j = i + 1; j < n; j++) v -= lu[i, j] * x[j];
            x[i] = v / lu[i, i];
        }
        return x;
    }
}
