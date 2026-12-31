using System.Collections.Concurrent;
using UQ.Core.Geometry;
using UQ.Core.Model;

namespace UQ.Core.Analysis;

public static class Steel
{
    public const double E = 203000.0, G = 78000.0, Alpha = 12e-6;
    public const double PhiC = 0.85, PhiB = 0.90, PhiV = 0.95, PhiT = 0.90;
}

/// <summary>Elastic buckling stresses of one channel from the finite strip signature curve (MPa): bending at the extreme fibre,
/// axial uniform; with the distortional half-wavelengths (mm).</summary>
public sealed record Buckling(double FcrlM, double FcrdM, double FcrlP, double FcrdP, double LcrdM, double LcrdP);

/// <summary>AISI S100-16 Direct Strength Method resistances of a sigma section (single channel or back-to-back pair). N, mm, kN·m reported in kN and kN·m.</summary>
public sealed class SectionStrength
{
    public Section Section { get; }
    public double Fy { get; }
    public ThinWalledProps Channel { get; }
    public Buckling Buckling { get; }
    public double A, Ix, Iy, J, Cw, X0, Ro, Sx, Rx, Ry;

    static readonly ConcurrentDictionary<(string, double), SectionStrength> Cache = new();

    public static SectionStrength Of(Section s, double fy = 400) =>
        Cache.GetOrAdd((s.Id, fy), _ => new SectionStrength(s, fy));

    SectionStrength(Section s, double fy)
    {
        Section = s;
        Fy = fy;
        Channel = Props(s);
        Buckling = BucklingTable.Get(s.Series, s.D, s.T) ?? Compute(s);
        var c = Channel;
        if (!s.Pair)
        {
            A = c.A; Ix = c.Ix; Iy = c.Iy; J = c.J; Cw = c.Cw; X0 = c.X0;
        }
        else
        {
            // the design tool's pair: both channels about their common web centreline (the 10 mm gap is ignored)
            double dx = c.Xc - s.T / 2;
            double ds = s.T / 2 - c.Xo;
            A = 2 * c.A; Ix = 2 * c.Ix; Iy = 2 * (c.Iy + c.A * dx * dx); J = 2 * c.J;
            Cw = 2 * (c.Cw + ds * ds * c.Ix);
            X0 = 0;
        }
        Sx = Ix / (s.D / 2.0);
        Rx = Math.Sqrt(Ix / A); Ry = Math.Sqrt(Iy / A);
        Ro = Math.Sqrt(Rx * Rx + Ry * Ry + X0 * X0);
    }

    /// <summary>Channel properties as the design tool's catalogue basis: depth out to out, flange width to the lip centreline,
    /// lip shortened by the wall, bends rounded on the centreline (2.25t / 2t for UQS, 2.125t / 1.5t for UQH).
    /// Reproduces the catalogue A and Ix of the developer pack within 0.1 %.</summary>
    public static ThinWalledProps Props(Section s)
    {
        double t = s.T;
        double h = s.D / 2.0 - t / 2, b = s.Flange, c = t / 2, lip = s.Lip - t, ret = s.LipReturn;
        var pts = new List<Vec2>();
        if (ret > 0) pts.Add(new Vec2(b - ret, -h + lip));
        pts.Add(new Vec2(b, -h + lip));
        pts.Add(new Vec2(b, -h));
        pts.Add(new Vec2(c, -h));
        foreach (var vc in new[] { -SigmaProfile.RibCentre, SigmaProfile.RibCentre })
        {
            pts.Add(new Vec2(c, vc - SigmaProfile.RibWidth / 2));
            pts.Add(new Vec2(c + SigmaProfile.RibDepth, vc - SigmaProfile.RibFlat / 2));
            pts.Add(new Vec2(c + SigmaProfile.RibDepth, vc + SigmaProfile.RibFlat / 2));
            pts.Add(new Vec2(c, vc + SigmaProfile.RibWidth / 2));
        }
        pts.Add(new Vec2(c, h));
        pts.Add(new Vec2(b, h));
        pts.Add(new Vec2(b, h - lip));
        if (ret > 0) pts.Add(new Vec2(b - ret, h - lip));
        bool hs = s.Series == "H";
        var f = ThinWalledProps.Fillet(pts, (hs ? 2.125 : 2.25) * t, (hs ? 1.5 : 2.0) * t);
        return ThinWalledProps.Of(f, t, s.D / 2.0);
    }

    public static Buckling Compute(Section s)
    {
        var nodes = ThinWalledProps.Subdivide(SigmaProfile.Centreline(s with { Pair = false }), 10.0);
        double ymax = s.D / 2.0;
        var bend = nodes.Select(n => n.Y / ymax).ToList();
        var axial = nodes.Select(_ => 1.0).ToList();
        double localMax = 0.45 * s.D;
        var m = Fsm.Minima(nodes, s.T, bend, localMax);
        var p = Fsm.Minima(nodes, s.T, axial, localMax);
        return new Buckling(m.local, m.dist, p.local, p.dist, m.lcrd, p.lcrd);
    }

    public double My => Sx * Fy / 1e6;
    public double Py => A * Fy / 1e3;
    public double Mcrl => Buckling.FcrlM * Sx / 1e6;
    public double Mcrd => Buckling.FcrdM * Sx / 1e6;
    public double Pcrl => Buckling.FcrlP * A / 1e3;
    public double Pcrd => Buckling.FcrdP * A / 1e3;

    public sealed record Axial(double Pn, double Pne, double Pnl, double Pnd, double Fcre)
    {
        public double Phi => Steel.PhiC * Pn;
    }

    public sealed record Flexure(double Mn, double Mne, double Mnl, double Mnd)
    {
        public double Phi => Steel.PhiB * Mn;
    }

    /// <summary>Compression (chapter E): flexural, torsional and flexural-torsional buckling with effective lengths in metres.</summary>
    public Axial Compression(double lx, double ly, double lt)
    {
        double E = Steel.E, G = Steel.G;
        double sex = Euler(lx * 1000, Rx), sey = Euler(ly * 1000, Ry);
        double st = (G * J + Math.PI * Math.PI * E * Cw / Math.Pow(lt * 1000, 2)) / (A * Ro * Ro);
        double fcre;
        if (Section.Pair) fcre = Math.Min(Math.Min(sex, sey), st);
        else
        {
            double beta = 1 - Math.Pow(X0 / Ro, 2);
            double ft = ((sex + st) - Math.Sqrt(Math.Pow(sex + st, 2) - 4 * beta * sex * st)) / (2 * beta);
            fcre = Math.Min(ft, sey);
        }
        double lc = Math.Sqrt(Fy / fcre);
        double fn = lc <= 1.5 ? Math.Pow(0.658, lc * lc) * Fy : 0.877 / (lc * lc) * Fy;
        double pne = A * fn / 1e3;
        double pnl = Dsm(pne, Pcrl, 0.776, 0.15, 0.4);
        double py = Py;
        double ld = Math.Sqrt(py / Pcrd);
        double pnd = ld <= 0.561 ? py : (1 - 0.25 * Math.Pow(Pcrd / py, 0.6)) * Math.Pow(Pcrd / py, 0.6) * py;
        return new Axial(Math.Min(pnl, pnd), pne, pnl, pnd, fcre);
    }

    /// <summary>Major-axis bending (chapter F): lateral-torsional buckling over lb (m) with moment gradient factor cb, local and distortional.</summary>
    public Flexure Bending(double lb, double cb)
    {
        double my = My, mne;
        if (lb <= 1e-6) mne = my;
        else
        {
            double E = Steel.E, G = Steel.G, L = lb * 1000;
            double sey = Euler(L, Ry);
            double st = (G * J + Math.PI * Math.PI * E * Cw / (L * L)) / (A * Ro * Ro);
            double fcre = cb * Ro * A * Math.Sqrt(sey * st) / Sx;
            double fn = fcre >= 2.78 * Fy ? Fy : fcre > 0.56 * Fy ? 10.0 / 9.0 * Fy * (1 - 10 * Fy / (36 * fcre)) : fcre;
            mne = Math.Min(my, Sx * fn / 1e6);
        }
        double mnl = Dsm(mne, Mcrl, 0.776, 0.15, 0.4);
        double ld = Math.Sqrt(my / Mcrd);
        double mnd = ld <= 0.673 ? my : (1 - 0.22 * Math.Sqrt(Mcrd / my)) * Math.Sqrt(Mcrd / my) * my;
        return new Flexure(Math.Min(mnl, mnd), mne, mnl, mnd);
    }

    /// <summary>Local-buckling strength with no lateral-torsional reduction (Mnlo of the bending and shear interaction, H2).</summary>
    public double Mnlo => Dsm(My, Mcrl, 0.776, 0.15, 0.4);

    /// <summary>Web shear (G2.1) with no web stiffeners: flat web depth D − 4t per channel, kv = 5.34.</summary>
    public double Shear
    {
        get
        {
            double t = Section.T, h = Section.D - 4 * t, aw = h * t;
            double vy = 0.6 * aw * Fy;
            double vcr = aw * Math.PI * Math.PI * Steel.E * 5.34 / (12 * (1 - 0.09) * Math.Pow(h / t, 2));
            double lv = Math.Sqrt(vy / vcr);
            double vn = lv <= 0.815 ? vy : lv <= 1.227 ? 0.815 * Math.Sqrt(vcr * vy) : vcr;
            return vn / 1e3 * (Section.Pair ? 2 : 1);
        }
    }

    public double PhiVn => Steel.PhiV * Shear;

    static double Euler(double kl, double r) => Math.PI * Math.PI * Steel.E / Math.Pow(kl / r, 2);

    static double Dsm(double ne, double cr, double limit, double c, double e)
    {
        double l = Math.Sqrt(ne / cr);
        if (l <= limit) return ne;
        double r = Math.Pow(cr / ne, e);
        return (1 - c * r) * r * ne;
    }
}
