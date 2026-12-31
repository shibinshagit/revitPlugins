using UQ.Core.Model;

namespace UQ.Core.Analysis;

/// <summary>One secondary-member check: governing combination, design moment and axial force, strengths, deflection.</summary>
public sealed record SecondaryCheck(string Key, string Name, Section Section, double U, string Combo, string Mode,
    double M, double P, double PhiMn, double PhiPn, double Defl, double DeflLim)
{
    public double UDefl => DeflLim > 0 ? Defl / DeflLim : 0;
}

/// <summary>Simply supported secondary members (ASCE 7-16 chapter 30 pressures, AISI S100-16 DSM strengths):
/// purlins and girts over one bay, gable posts over their height, gable rafters between posts, corner columns, X-bracing rods.</summary>
public sealed class SecondaryDesign
{
    public const double RodFy = 250, RodDia = 16;

    public List<SecondaryCheck> Checks { get; } = [];
    public double Qh { get; }
    public double RoofRodForce { get; private set; }
    public double WallRodForce { get; private set; }
    public double RodCapacity { get; }
    public double RoofRodLength { get; private set; }
    public double WallRodLength { get; private set; }

    readonly DesignInput _i;
    readonly Geometry _g;
    readonly IReadOnlyDictionary<string, Section> _sel;
    readonly double _gcpi;

    const double G = 9.81e-3;

    public SecondaryDesign(DesignInput i, Geometry g, IReadOnlyDictionary<string, Section> sel)
    {
        _i = i; _g = g; _sel = sel;
        Qh = Asce7.Q(g.He, i);
        _gcpi = Asce7.GCpi(i.Enclosure);
        RodCapacity = Steel.PhiT * RodFy * Math.PI * RodDia * RodDia / 4 / 1000;
        if (sel.ContainsKey("purlinI")) Purlin("purlinI", interior: true);
        if (sel.ContainsKey("purlinE")) Purlin("purlinE", interior: false);
        if (sel.ContainsKey("girt")) Girt();
        if (sel.ContainsKey("post")) Post();
        if (sel.ContainsKey("gableRaf")) GableRafter();
        if (sel.ContainsKey("corner")) Corner();
        Rods();
    }

    SectionStrength S(Section s) => SectionStrength.Of(s, _i.Fy);
    double Kgm(Section s) => S(s).A * 7.85e-3;

    double Pos(double gcp) => Math.Max(Qh * (gcp + _gcpi), _i.PMinCC);
    double Neg(double gcp) => Math.Min(Qh * (gcp - _gcpi), -_i.PMinCC);

    double Defl(Section s, double w, double L) => 5 * w * Math.Pow(L * 1000, 4) / (384 * Steel.E * S(s).Ix);

    /// <summary>Strength with the sheeted flange in compression (fully braced) and with the free flange in compression over the span.</summary>
    double PhiBraced(Section s) { var b = S(s).Bending(0.001, 1); return b.Phi; }
    double PhiFree(Section s, double L) => S(s).Bending(L, 1.136).Phi;

    void Purlin(string key, bool interior)
    {
        var s = _sel[key];
        var g = _g;
        double th = g.Theta, c = Math.Cos(th), L = g.Bay, w0 = g.PSp;
        double at = w0 * L;
        double lr = _i.LiveReduce ? Math.Max(_i.RoofLive * Asce7.LiveReduction(at, _i.Theta), Math.Min(_i.RoofLive, 0.58)) : _i.RoofLive;
        var cc = Asce7.RoofCC(at);
        double pos = Pos(cc.pos), neg = Neg(interior ? cc.interior : cc.edge);
        double D = (_i.RoofDead * w0 + Kgm(s) * G) * c, C = _i.Collateral * w0 * c * c, Lr = lr * w0 * c * c, Wp = pos * w0, Wu = neg * w0;
        var down = new (string, double)[]
        {
            ("1.4(D+C)", 1.4 * (D + C)),
            ("1.2(D+C)+1.6Lr+0.5W", 1.2 * (D + C) + 1.6 * Lr + 0.5 * Wp),
            ("1.2(D+C)+1.0W+0.5Lr", 1.2 * (D + C) + 1.0 * Wp + 0.5 * Lr),
        };
        var (dn, dw) = down.MaxBy(x => x.Item2);
        double up = 0.9 * D + Wu;
        double mDown = dw * L * L / 8, mUp = Math.Abs(up) * L * L / 8;
        double phiB = PhiBraced(s), phiF = PhiFree(s, L), phiV = S(s).PhiVn;
        // edge purlins are the eave struts of the roof bracing
        double P = interior ? 0 : ChordForce, phiPn = S(s).Compression(L, L, L).Phi;
        double uDown = Math.Max(mDown / phiB + P / phiPn, dw * L / 2 / phiV);
        double uUp = up < 0 ? Math.Max(mUp / phiF + P / phiPn, Math.Abs(up) * L / 2 / phiV) : 0;
        double defl = Defl(s, Math.Max(lr * w0, _i.ServiceWind * Math.Abs(neg) * w0), L);
        var name = interior ? "Interior purlins" : "Edge purlins";
        Checks.Add(uDown >= uUp
            ? new SecondaryCheck(key, name, s, uDown, dn, "attached flange in compression (braced)", mDown, P, phiB, phiPn, defl, L * 1000 / _i.SecDeflLim)
            : new SecondaryCheck(key, name, s, uUp, "0.9D+1.0W (uplift)", "free flange in compression (LTB over span)", mUp, P, phiF, phiPn, defl, L * 1000 / _i.SecDeflLim));
    }

    /// <summary>Weak-axis yield moment of a single channel (kN·m, φ applied).</summary>
    double PhiMy(Section s)
    {
        var c = S(s).Channel;
        double xmax = Math.Max(c.Xc, s.Flange - c.Xc);
        return Steel.PhiB * c.Iy / xmax * _i.Fy / 1e6;
    }

    void Girt()
    {
        var s = _sel["girt"];
        double L = _g.Bay, w0 = _g.GSp, a = w0 * L;
        var (pos5, neg5) = Asce7.WallCC("5", a, _i.Theta);
        double pos = Pos(pos5), neg = Neg(neg5);
        double mP = pos * w0 * L * L / 8, mS = Math.Abs(neg) * w0 * L * L / 8;
        double phiB = PhiBraced(s), phiF = PhiFree(s, L);
        double defl = Defl(s, _i.ServiceWind * Math.Abs(neg) * w0, L);
        // the cladding and the girt's own weight bend it about the weak axis
        double my = 1.4 * (_i.WallDead * w0 + Kgm(s) * G) * L * L / 8, uy = my / PhiMy(s);
        double phiV = S(s).PhiVn;
        double uP = Math.Max(mP / phiB + uy, pos * w0 * L / 2 / phiV), uS = Math.Max(mS / phiF + uy, Math.Abs(neg) * w0 * L / 2 / phiV);
        Checks.Add(uS >= uP
            ? new SecondaryCheck("girt", "Girts", s, uS, "1.2D + 1.0W (suction)", "free flange in compression (LTB over span)", mS, 0, phiF, 0, defl, L * 1000 / _i.SecDeflLim)
            : new SecondaryCheck("girt", "Girts", s, uP, "1.2D + 1.0W (pressure)", "attached flange in compression (braced)", mP, 0, phiB, 0, defl, L * 1000 / _i.SecDeflLim));
    }

    void Post()
    {
        var s = _sel["post"];
        if (_g.Posts.Count == 0) return;
        double h = _g.Posts.Max(p => p.H), psp = _g.Psp, a = h * psp;
        var (pos4, neg4) = Asce7.WallCC("4", a, _i.Theta);
        double pos = Pos(pos4), neg = Neg(neg4);
        double trib = psp * _g.Bay / 2;
        double lr = _i.LiveReduce ? Math.Max(_i.RoofLive * Asce7.LiveReduction(trib, _i.Theta), Math.Min(_i.RoofLive, 0.58)) : _i.RoofLive;
        double P = 1.2 * (_i.RoofDead + _i.Collateral) * trib + 1.2 * Kgm(s) * G * h + 0.5 * lr * trib;
        double mP = pos * psp * h * h / 8, mS = Math.Abs(neg) * psp * h * h / 8;
        var ss = S(s);
        double phiPn = ss.Compression(h, _g.GSp, _g.GSp).Phi;
        double uP = P / phiPn + mP / PhiBraced(s), uS = P / phiPn + mS / PhiFree(s, _g.GSp);
        double defl = Defl(s, _i.ServiceWind * Math.Max(pos, Math.Abs(neg)) * psp, h);
        Checks.Add(uP >= uS
            ? new SecondaryCheck("post", "Gable posts", s, uP, "1.2D+1.0W+0.5Lr (pressure)", "axial + bending", mP, P, PhiBraced(s), phiPn, defl, h * 1000 / _i.SecDeflLim)
            : new SecondaryCheck("post", "Gable posts", s, uS, "1.2D+1.0W+0.5Lr (suction)", "axial + bending", mS, P, PhiFree(s, _g.GSp), phiPn, defl, h * 1000 / _i.SecDeflLim));
    }

    /// <summary>Gable wind taken by the roof bracing (half the end wall), kN.</summary>
    public double RoofBraceForce => _i.PMinWall * GableArea / 2;
    /// <summary>The eave strut force of the roof bracing (per braced bay, kN).</summary>
    public double ChordForce => RoofBraceForce / 2 / Math.Max(1, _i.BracedBays);
    /// <summary>The roof bracing truss spans the width; the gable rafter is its chord (kN).</summary>
    public double GableChordForce => RoofBraceForce * _g.B / 8 / (_g.Bay * Math.Max(1, _i.BracedBays));
    double GableArea => _g.B * _g.He + _i.NSpans * _g.Span * _g.Rise / 2;

    void GableRafter()
    {
        var s = _sel["gableRaf"];
        double c = Math.Cos(_g.Theta), L = _g.Psp / c, trib = _g.Bay / 2, a = L * Math.Max(trib, L / 3);
        var cc = Asce7.RoofCC(a);
        double D = (_i.RoofDead * trib + Kgm(s) * G) * c, C = _i.Collateral * trib * c * c;
        double lr = _i.LiveReduce ? Math.Max(_i.RoofLive * Asce7.LiveReduction(a, _i.Theta), Math.Min(_i.RoofLive, 0.58)) : _i.RoofLive;
        double down = Math.Max(1.2 * (D + C) + 1.6 * lr * trib * c * c + 0.5 * Pos(cc.pos) * trib, 1.4 * (D + C));
        double up = 0.9 * D + Neg(cc.edge) * trib;
        double P = GableChordForce;
        var ss = S(s);
        // the purlins brace it out of plane
        double phiPn = ss.Compression(L, _g.PSp, _g.PSp).Phi;
        double phiF = S(s).Bending(L, 1.0).Phi;
        double mD = down * L * L / 8, mU = Math.Abs(up) * L * L / 8;
        double uD = P / phiPn + mD / PhiBraced(s), uU = P / phiPn + mU / phiF;
        double defl = Defl(s, Math.Max(lr * trib, _i.ServiceWind * Math.Abs(Neg(cc.edge)) * trib), L);
        Checks.Add(uU >= uD
            ? new SecondaryCheck("gableRaf", "Gable rafters", s, uU, "0.9D+1.0W (uplift)", "axial + bending", mU, P, phiF, phiPn, defl, L * 1000 / _i.SecDeflLim)
            : new SecondaryCheck("gableRaf", "Gable rafters", s, uD, "1.2(D+C)+1.6Lr+0.5W", "axial + bending", mD, P, PhiBraced(s), phiPn, defl, L * 1000 / _i.SecDeflLim));
    }

    void Corner()
    {
        var s = _sel["corner"];
        double he = _g.He, trib = _g.Bay / 2, a = he * trib;
        var (_, neg5) = Asce7.WallCC("5", a, _i.Theta);
        double w = Math.Abs(Neg(neg5)) * trib;
        double M = w * he * he / 8;
        double roof = _g.Span / 2 * _g.Bay / 2 / 2;
        double lr = _i.RoofLive;
        double brace = ChordForce * he / _g.Bay;
        double P = brace + 1.2 * (_i.RoofDead + _i.Collateral) * roof + 0.5 * lr * roof + 1.2 * Kgm(s) * G * he;
        var ss = S(s);
        double phiPn = ss.Compression(he, _g.GSp, _g.GSp).Phi, phiMn = PhiFree(s, _g.GSp);
        double u = P / phiPn + M / phiMn;
        Checks.Add(new SecondaryCheck("corner", "Corner columns", s, u, "1.2D+1.0W+0.5Lr, side-wall suction (strong axis)", "axial + bending", M, P, phiMn, phiPn,
            Defl(s, _i.ServiceWind * w, he), he * 1000 / _i.SecDeflLim));
    }

    void Rods()
    {
        double chord = ChordForce;
        double lp = _i.RoofBracePanels * _g.PSp;
        RoofRodLength = Math.Sqrt(_g.Bay * _g.Bay + lp * lp);
        WallRodLength = Math.Sqrt(_g.Bay * _g.Bay + Math.Pow(_g.He / Math.Max(1, _i.WallTiers), 2));
        RoofRodForce = chord * RoofRodLength / _g.Bay;
        WallRodForce = chord * WallRodLength / _g.Bay;
    }

    public static readonly double[] RodSizes = [12, 16, 20, 24, 27, 30, 36];
    public static double RodCap(double d) => Steel.PhiT * RodFy * Math.PI * d * d / 4 / 1000;
    /// <summary>The smallest rod (diameter, mm) that carries the force, at least M16 (UNIQUBE standard).</summary>
    public static double RodFor(double force) => RodSizes.Where(d => d >= RodDia).FirstOrDefault(d => RodCap(d) >= force, RodSizes[^1]);
    public double RoofRod => RodFor(RoofRodForce);
    public double WallRod => RodFor(WallRodForce);
    public double URoofRods => RoofRodForce / RodCap(RoofRod);
    public double UWallRods => WallRodForce / RodCap(WallRod);
}
