using UQ.Core.Geometry;

namespace UQ.Core.Analysis;

/// <summary>Semi-analytical finite strip method, simply supported ends, one half-wave (the signature curve).
/// Gives the elastic local and distortional buckling loads that AISI S100 Appendix 2 accepts as a rational analysis.</summary>
public static class Fsm
{
    const double Nu = 0.3;
    static readonly (double x, double w)[] Gauss =
    [
        (-0.8611363115940526, 0.3478548451374538), (-0.3399810435848563, 0.6521451548625461),
        (0.3399810435848563, 0.6521451548625461), (0.8611363115940526, 0.3478548451374538),
    ];

    /// <summary>Load factor of the first buckling mode at half-wavelength a for the reference stress at each node (MPa, compression positive).</summary>
    public static double LoadFactor(IReadOnlyList<Vec2> nodes, double t, IReadOnlyList<double> stress, double a, double E = Steel.E)
    {
        int n = nodes.Count, dof = 4 * n;
        var K = new double[dof, dof];
        var Kg = new double[dof, dof];
        var k8 = new double[8, 8];
        var g8 = new double[8, 8];
        var R = new double[8, 8];
        for (int s = 0; s + 1 < n; s++)
        {
            var d = nodes[s + 1] - nodes[s];
            double b = d.Length, c = d.X / b, sn = d.Y / b;
            Strip(b, t, a, stress[s], stress[s + 1], E, k8, g8);
            Array.Clear(R);
            for (int o = 0; o <= 4; o += 4)
            {
                R[o, o] = c; R[o, o + 2] = sn; R[o + 1, o + 1] = 1; R[o + 2, o] = -sn; R[o + 2, o + 2] = c; R[o + 3, o + 3] = 1;
            }
            int at = 4 * s;
            for (int i = 0; i < 8; i++)
                for (int j = 0; j < 8; j++)
                {
                    double kk = 0, gg = 0;
                    for (int p = 0; p < 8; p++)
                    {
                        if (R[p, i] == 0) continue;
                        for (int q = 0; q < 8; q++)
                        {
                            if (R[q, j] == 0) continue;
                            kk += R[p, i] * k8[p, q] * R[q, j];
                            gg += R[p, i] * g8[p, q] * R[q, j];
                        }
                    }
                    K[at + i, at + j] += kk;
                    Kg[at + i, at + j] += gg;
                }
        }
        double mu = LargestEigenvalue(K, Kg);
        return mu > 0 ? 1 / mu : double.PositiveInfinity;
    }

    static void Strip(double b, double t, double a, double f1, double f2, double E, double[,] K, double[,] G)
    {
        Array.Clear(K);
        Array.Clear(G);
        double k = Math.PI / a, Dm = E * t / (1 - Nu * Nu), Db = E * t * t * t / (12 * (1 - Nu * Nu));
        int[] iu = [0, 4], iv = [1, 5], iw = [2, 3, 6, 7];
        Span<double> bs0 = stackalloc double[8], bs1 = stackalloc double[8], bc = stackalloc double[8];
        Span<double> ks0 = stackalloc double[8], ks1 = stackalloc double[8], kc = stackalloc double[8];
        foreach (var (gx, gw) in Gauss)
        {
            double xi = (gx + 1) / 2, wx = gw * b / 2;
            double[] N = [1 - xi, xi], dN = [-1 / b, 1 / b];
            double[] H = [1 - 3 * xi * xi + 2 * xi * xi * xi, b * (xi - 2 * xi * xi + xi * xi * xi), 3 * xi * xi - 2 * xi * xi * xi, b * (xi * xi * xi - xi * xi)];
            double[] dH = [(-6 * xi + 6 * xi * xi) / b, 1 - 4 * xi + 3 * xi * xi, (6 * xi - 6 * xi * xi) / b, 3 * xi * xi - 2 * xi];
            double[] ddH = [(-6 + 12 * xi) / (b * b), (-4 + 6 * xi) / b, (6 - 12 * xi) / (b * b), (6 * xi - 2) / b];
            bs0.Clear(); bs1.Clear(); bc.Clear(); ks0.Clear(); ks1.Clear(); kc.Clear();
            for (int i = 0; i < 2; i++)
            {
                bs0[iu[i]] = dN[i]; bs1[iv[i]] = -k * N[i];
                bc[iu[i]] = k * N[i]; bc[iv[i]] = dN[i];
            }
            for (int i = 0; i < 4; i++) { ks0[iw[i]] = -ddH[i]; ks1[iw[i]] = k * k * H[i]; kc[iw[i]] = -2 * k * dH[i]; }
            double T = t * (f1 * (1 - xi) + f2 * xi);
            for (int i = 0; i < 8; i++)
                for (int j = 0; j < 8; j++)
                {
                    double m = Dm * (bs0[i] * bs0[j] + bs1[i] * bs1[j] + Nu * (bs0[i] * bs1[j] + bs1[i] * bs0[j])) + Dm * (1 - Nu) / 2 * bc[i] * bc[j];
                    double f = Db * (ks0[i] * ks0[j] + ks1[i] * ks1[j] + Nu * (ks0[i] * ks1[j] + ks1[i] * ks0[j])) + Db * (1 - Nu) / 2 * kc[i] * kc[j];
                    K[i, j] += wx * (m + f) * a / 2;
                }
            for (int i = 0; i < 2; i++)
                for (int j = 0; j < 2; j++)
                {
                    double v = wx * T * k * k * N[i] * N[j] * a / 2;
                    G[iu[i], iu[j]] += v;
                    G[iv[i], iv[j]] += v;
                }
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++) G[iw[i], iw[j]] += wx * T * k * k * H[i] * H[j] * a / 2;
        }
    }

    /// <summary>Largest eigenvalue μ of Kg φ = μ K φ (K positive definite): Cholesky, then Householder and QL.</summary>
    static double LargestEigenvalue(double[,] K, double[,] Kg)
    {
        int n = K.GetLength(0);
        var L = (double[,])K.Clone();
        for (int j = 0; j < n; j++)
        {
            double s = L[j, j];
            for (int k = 0; k < j; k++) s -= L[j, k] * L[j, k];
            if (s <= 0) throw new InvalidOperationException("finite strip stiffness is not positive definite");
            L[j, j] = Math.Sqrt(s);
            for (int i = j + 1; i < n; i++)
            {
                double v = L[i, j];
                for (int k = 0; k < j; k++) v -= L[i, k] * L[j, k];
                L[i, j] = v / L[j, j];
            }
            for (int i = 0; i < j; i++) L[i, j] = 0;
        }
        // A = L^-1 Kg L^-T
        var Y = (double[,])Kg.Clone();
        for (int c = 0; c < n; c++)
            for (int i = 0; i < n; i++)
            {
                double v = Y[i, c];
                for (int k = 0; k < i; k++) v -= L[i, k] * Y[k, c];
                Y[i, c] = v / L[i, i];
            }
        var A = new double[n, n];
        for (int r = 0; r < n; r++)
            for (int i = 0; i < n; i++)
            {
                double v = Y[r, i];
                for (int k = 0; k < i; k++) v -= L[i, k] * A[r, k];
                A[r, i] = v / L[i, i];
            }
        for (int i = 0; i < n; i++)
            for (int j = i + 1; j < n; j++) { double m = (A[i, j] + A[j, i]) / 2; A[i, j] = m; A[j, i] = m; }
        var d = new double[n];
        var e = new double[n];
        Tridiagonalise(A, d, e);
        Ql(d, e);
        return d.Max();
    }

    static void Tridiagonalise(double[,] a, double[] d, double[] e)
    {
        int n = d.Length;
        for (int i = n - 1; i > 0; i--)
        {
            int l = i - 1;
            double h = 0, scale = 0;
            if (l > 0)
            {
                for (int k = 0; k <= l; k++) scale += Math.Abs(a[i, k]);
                if (scale == 0) e[i] = a[i, l];
                else
                {
                    for (int k = 0; k <= l; k++) { a[i, k] /= scale; h += a[i, k] * a[i, k]; }
                    double f = a[i, l];
                    double g = f >= 0 ? -Math.Sqrt(h) : Math.Sqrt(h);
                    e[i] = scale * g;
                    h -= f * g;
                    a[i, l] = f - g;
                    f = 0;
                    for (int j = 0; j <= l; j++)
                    {
                        g = 0;
                        for (int k = 0; k <= j; k++) g += a[j, k] * a[i, k];
                        for (int k = j + 1; k <= l; k++) g += a[k, j] * a[i, k];
                        e[j] = g / h;
                        f += e[j] * a[i, j];
                    }
                    double hh = f / (h + h);
                    for (int j = 0; j <= l; j++)
                    {
                        f = a[i, j];
                        e[j] = g = e[j] - hh * f;
                        for (int k = 0; k <= j; k++) a[j, k] -= f * e[k] + g * a[i, k];
                    }
                }
            }
            else e[i] = a[i, l];
            d[i] = h;
        }
        for (int i = 0; i < n; i++) d[i] = a[i, i];
    }

    static void Ql(double[] d, double[] e)
    {
        int n = d.Length;
        for (int i = 1; i < n; i++) e[i - 1] = e[i];
        e[n - 1] = 0;
        for (int l = 0; l < n; l++)
        {
            int iter = 0, m;
            do
            {
                for (m = l; m < n - 1; m++)
                {
                    double dd = Math.Abs(d[m]) + Math.Abs(d[m + 1]);
                    if (Math.Abs(e[m]) <= 1e-15 * dd) break;
                }
                if (m != l)
                {
                    if (iter++ == 60) throw new InvalidOperationException("finite strip eigenvalues did not converge");
                    double g = (d[l + 1] - d[l]) / (2 * e[l]);
                    double r = Hypot(g, 1);
                    g = d[m] - d[l] + e[l] / (g + (g >= 0 ? Math.Abs(r) : -Math.Abs(r)));
                    double s = 1, c = 1, p = 0;
                    int i;
                    for (i = m - 1; i >= l; i--)
                    {
                        double f = s * e[i], b = c * e[i];
                        e[i + 1] = r = Hypot(f, g);
                        if (r == 0) { d[i + 1] -= p; e[m] = 0; break; }
                        s = f / r; c = g / r;
                        g = d[i + 1] - p;
                        r = (d[i] - g) * s + 2 * c * b;
                        d[i + 1] = g + (p = s * r);
                        g = c * r - b;
                    }
                    if (r == 0 && i >= l) continue;
                    d[l] -= p; e[l] = g; e[m] = 0;
                }
            } while (m != l);
        }
    }

    static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

    /// <summary>Signature curve minima. Local buckling is the lowest point with a half-wavelength up to localMax (mm),
    /// distortional the first minimum beyond it (the lowest point there if the curve has no distinct minimum).
    /// Returns the load factors and the distortional half-wavelength (mm).</summary>
    public static (double local, double dist, double lcrd) Minima(IReadOnlyList<Vec2> nodes, double t, IReadOnlyList<double> stress, double localMax)
    {
        var lengths = new List<double>();
        for (double a = 20; a <= 2500; a *= 1.08) lengths.Add(a);
        var f = lengths.Select(a => LoadFactor(nodes, t, stress, a)).ToList();
        int split = lengths.FindLastIndex(a => a <= localMax);
        int iLoc = Enumerable.Range(0, split + 1).MinBy(i => f[i]);
        int iDist = -1;
        for (int i = split + 1; i + 1 < f.Count && iDist < 0; i++)
            if (f[i] <= f[i - 1] && f[i] <= f[i + 1]) iDist = i;
        if (iDist < 0) iDist = Enumerable.Range(split + 1, f.Count - split - 1).MinBy(i => f[i]);
        (double a, double v) Refine(int i)
        {
            if (i == 0 || i == f.Count - 1 || f[i] > f[i - 1] || f[i] > f[i + 1]) return (lengths[i], f[i]);
            double lo = lengths[i - 1], hi = lengths[i + 1];
            double g = (Math.Sqrt(5) - 1) / 2;
            double x1 = hi - g * (hi - lo), x2 = lo + g * (hi - lo);
            double f1 = LoadFactor(nodes, t, stress, x1), f2 = LoadFactor(nodes, t, stress, x2);
            for (int k = 0; k < 14; k++)
            {
                if (f1 < f2) { hi = x2; x2 = x1; f2 = f1; x1 = hi - g * (hi - lo); f1 = LoadFactor(nodes, t, stress, x1); }
                else { lo = x1; x1 = x2; f1 = f2; x2 = lo + g * (hi - lo); f2 = LoadFactor(nodes, t, stress, x2); }
            }
            return f1 < f2 ? (x1, f1) : (x2, f2);
        }
        var loc = Refine(iLoc);
        var dist = Refine(iDist);
        return (loc.v, dist.v, dist.a);
    }
}
