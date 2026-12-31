namespace UQ.Core.Analysis;

/// <summary>An LRFD combination: factors on the basic load cases of a portal model.</summary>
public sealed record Combo(string Name, IReadOnlyList<(int Case, double Factor)> Terms);

/// <summary>The governing check of one member group of a portal frame (the frames.*.groups block of the design file).</summary>
public sealed record GroupCheck
{
    public required string Group { get; init; }
    public required string Member { get; init; }
    public double U { get; init; }
    public string Check { get; init; } = "";
    public string Combo { get; init; } = "";
    public double S { get; init; }
    public double Mu { get; init; }
    public double Nu { get; init; }
    public double Vu { get; init; }
    public double Lb { get; init; }
    public double Cb { get; init; }
    public string Flange { get; init; } = "";
    public double PhiMn { get; init; }
    public double PhiPn { get; init; }
    public double PhiVn { get; init; }
    public double Mne { get; init; }
    public double Mnl { get; init; }
    public double Mnd { get; init; }
    public double UPM { get; init; }
    public double UMV { get; init; }
    public double MaxM { get; init; }
    public double MaxN { get; init; }
    public double MaxV { get; init; }
    public (double Lx, double Ly, double Lt) Ax { get; init; }
}

public sealed record Serviceability(double Vert, double VertLim, double Drift, double DriftLim, string DriftCase)
{
    public double UVert => Vert / VertLim;
    public double UDrift => Drift / DriftLim;
}

/// <summary>Strength (AISI S100-16 DSM, chapter H interaction) and serviceability checks of a portal under the LRFD combinations of ASCE 7-16 2.3.</summary>
public sealed class PortalDesign
{
    public PortalModel Model { get; }
    public List<Combo> Combos { get; } = [];
    public List<Frame2D.Result> Results { get; } = [];
    public List<GroupCheck> Groups { get; } = [];
    public Serviceability Service { get; private set; } = null!;
    public Dictionary<string, (double H, double V)> MaxReactions { get; } = [];
    /// <summary>Envelope of the bending moment per element end (kN·m), for diagrams.</summary>
    public Dictionary<int, (double MinI, double MaxI, double MinJ, double MaxJ)> Envelope { get; } = [];

    public PortalDesign(PortalModel m)
    {
        Model = m;
        foreach (var lc in m.Cases) Results.Add(m.Frame.Solve(lc));
        BuildCombos();
        Check();
        Serve();
    }

    int Case(string name) => Model.Cases.FindIndex(c => c.Name == name);

    void BuildCombos()
    {
        int D = Case("D"), C = Case("C (collateral)"), Lr = Case("Lr"), T = Model.Cases.FindIndex(c => c.Name.StartsWith("Temperature"));
        var winds = Model.WindCases.Select(Case).ToList();
        (int, double)[] G(double f) => [(D, f), (C, f)];
        Combos.Add(new("1.4(D+C)", G(1.4)));
        foreach (int dir in new[] { 1, -1 })
        {
            int n = AddNotional(dir);
            foreach (int ts in new[] { 1, -1 })
                Combos.Add(new($"1.2(D+C) + 1.6Lr {(ts > 0 ? "+" : "−")} T [N{(dir > 0 ? "→" : "←")}]", [.. G(1.2), (Lr, 1.6), (T, ts), (n, 1.0)]));
        }
        foreach (int w in winds)
        {
            string wn = Model.Cases[w].Name;
            foreach (int ts in new[] { 1, -1 })
            {
                string t = ts > 0 ? "+ T" : "− T";
                Combos.Add(new($"1.2(D+C) + 1.6Lr + 0.5W [{wn}] {t}", [.. G(1.2), (Lr, 1.6), (w, 0.5), (T, ts)]));
                Combos.Add(new($"1.2(D+C) + 1.0W + 0.5Lr [{wn}] {t}", [.. G(1.2), (w, 1.0), (Lr, 0.5), (T, ts)]));
            }
            Combos.Add(new($"0.9D + 1.0W [{wn}]", [(D, 0.9), (w, 1.0)]));
        }
        foreach (var e in new[] { "Seismic →", "Seismic ←" })
        {
            int ei = Case(e);
            Combos.Add(new($"1.2(D+C) + 1.0E [{e}]", [.. G(1.2), (ei, 1.0)]));
            Combos.Add(new($"0.9D + 1.0E [{e}]", [(D, 0.9), (ei, 1.0)]));
        }
    }

    /// <summary>Notional lateral load (AISC C2.2b): the notional ratio times the factored gravity 1.2(D+C)+1.6Lr, at the column tops by tributary width.</summary>
    int AddNotional(int dir)
    {
        var m = Model;
        double W = 1.2 * m.Wseis + 1.6 * m.LrRed * m.Geo.Bay * m.Geo.B;
        var lc = new Frame2D.LoadCase(dir > 0 ? "Notional →" : "Notional ←");
        for (int c = 0; c < m.ColumnTops.Count; c++)
        {
            double share = (c == 0 || c == m.ColumnTops.Count - 1 ? 0.5 : 1.0) / m.Input.NSpans;
            lc.Nodal.Add((m.ColumnTops[c], dir * m.Input.Notional * W * share, 0, 0));
        }
        m.Cases.Add(lc);
        Results.Add(m.Frame.Solve(lc));
        return m.Cases.Count - 1;
    }

    readonly Dictionary<Combo, Frame2D.Result> _combo = [];
    Frame2D? _reduced;

    /// <summary>The combination solved as one load case, second-order unless the input asks for a first-order analysis.</summary>
    public Frame2D.Result Solve(Combo c)
    {
        if (_combo.TryGetValue(c, out var r)) return r;
        var lc = Frame2D.Combine(c.Name, c.Terms.Select(t => (Model.Cases[t.Case], t.Factor)));
        r = Model.Input.SecondOrder ? (_reduced ??= Model.Frame.Scaled(Model.Input.StiffnessReduction, Model.Input.StiffnessReduction)).SolveSecondOrder(lc) : Model.Frame.Solve(lc);
        _combo[c] = r;
        return r;
    }

    (double N, double V, double M) At(Combo c, int e, double s) => Solve(c).At(e, s);

    double MomentAlong(Combo c, FrameMember m, double s)
    {
        foreach (var (e, s0, L) in m.Elements)
            if (s >= s0 - 1e-9 && s <= s0 + L + 1e-9) return At(c, e, Math.Clamp(s - s0, 0, L)).M;
        return 0;
    }

    /// <summary>Brace points of a flange along the member (m): purlins and fly braces on rafters, girts and knee points on columns.</summary>
    public List<double> Braces(FrameMember m, string flange)
    {
        var g = Model.Geo;
        double L = m.Length, K = g.K;
        var b = new List<double> { 0, L };
        switch (m.Group)
        {
            case "raf":
                for (int k = 0; k <= 2 * (g.NP - 1); k++) b.Add(k * g.PSp);
                if (flange == "bottom") { b.Add(K); b.Add(L - K); }
                break;
            case "colExt":
                b.AddRange(g.Girts);
                if (flange == "inner") b.Add(g.He - K);
                break;
            case "colInt":
                b.Add(g.He / 2); b.Add(g.He - K);
                break;
        }
        return b.Where(x => x >= -1e-9 && x <= L + 1e-9).Select(x => Math.Round(x, 9)).Distinct().OrderBy(x => x).ToList();
    }

    (double Lx, double Ly, double Lt) Effective(FrameMember m)
    {
        var g = Model.Geo;
        return m.Group switch
        {
            "colExt" => (g.He, g.GSp, g.GSp),
            "colInt" => (g.He, g.He / 2, g.He / 2),
            "raf" => (g.Lraf, g.PSp, g.PSp),
            _ => (m.Length, m.Length, m.Length),
        };
    }

    static string Compressed(FrameMember m, double M)
    {
        bool plus = M >= 0;
        return m.PlusY switch
        {
            "top" => plus ? "top" : "bottom",
            "outer" => plus ? "outer" : "inner",
            "inner" => plus ? "inner" : "outer",
            _ => "either",
        };
    }

    void Check()
    {
        var inp = Model.Input;
        foreach (var grp in Model.Members.GroupBy(m => m.Group))
        {
            GroupCheck? best = null;
            double maxM = 0, maxN = 0, maxV = 0, bestPM = 0, bestMV = 0;
            foreach (var m in grp)
            {
                var ss = SectionStrength.Of(m.Section, inp.Fy);
                var ax = Effective(m);
                var axial = ss.Compression(ax.Lx, ax.Ly, ax.Lt);
                double phiPn = axial.Phi, phiTn = Steel.PhiT * ss.Py, phiVn = ss.PhiVn, phiMnlo = Steel.PhiB * ss.Mnlo, phiMy = Steel.PhiB * ss.My;
                var braces = new Dictionary<string, List<double>>();
                foreach (var c in Combos)
                    // stations at the end node of every element, with the brace segment on the element's side (as the design tool)
                    foreach (var (e, s0, L) in m.Elements)
                        foreach (var (local, side) in new[] { (L, -1) })
                        {
                            var (N, V, M) = At(c, e, local);
                            double s = s0 + local;
                            maxM = Math.Max(maxM, Math.Abs(M)); maxN = Math.Max(maxN, Math.Abs(N)); maxV = Math.Max(maxV, Math.Abs(V));
                            string fl = Compressed(m, M);
                            if (!braces.TryGetValue(fl, out var br)) braces[fl] = br = Braces(m, fl);
                            // the brace segment the element lies in at this end
                            double probe = s + side * 1e-6;
                            int k = br.FindLastIndex(x => x <= probe);
                            k = Math.Clamp(k, 0, br.Count - 2);
                            double a = br[k], bb = br[k + 1], lb = bb - a;
                            double cb = Cb(c, m, a, bb);
                            var fx = ss.Bending(lb, cb);
                            double phiMn = fx.Phi;
                            double uPM = N < 0
                                ? -N / phiPn + Math.Abs(M) / phiMn
                                : Math.Max(Math.Abs(M) / phiMy + N / phiTn, Math.Abs(M) / phiMn - N / phiTn);
                            double uMV = Math.Sqrt(Math.Pow(M / phiMnlo, 2) + Math.Pow(V / phiVn, 2));
                            bestPM = Math.Max(bestPM, uPM); bestMV = Math.Max(bestMV, uMV);
                            double u = Math.Max(uPM, uMV);
                            if (best is null || u > best.U + 1e-12)
                                best = new GroupCheck
                                {
                                    Group = grp.Key, Member = m.Name, U = u, Check = uPM >= uMV ? "Axial + bending (H1.2)" : "Bending + shear (H2)",
                                    Combo = c.Name, S = s, Mu = Math.Abs(M), Nu = N, Vu = Math.Abs(V), Lb = lb, Cb = cb, Flange = fl,
                                    PhiMn = phiMn, PhiPn = phiPn, PhiVn = phiVn, Mne = fx.Mne, Mnl = fx.Mnl, Mnd = fx.Mnd, Ax = ax,
                                };
                        }
            }
            if (best is not null) Groups.Add(best with { UPM = bestPM, UMV = bestMV, MaxM = maxM, MaxN = maxN, MaxV = maxV });
        }
    }

    /// <summary>AISI S100-16 F2.1.1 moment gradient factor over the unbraced segment [a, b].</summary>
    double Cb(Combo c, FrameMember m, double a, double b)
    {
        double mx = 0;
        for (int k = 0; k <= 20; k++) mx = Math.Max(mx, Math.Abs(MomentAlong(c, m, a + (b - a) * k / 20)));
        if (mx < 1e-9) return 1;
        double ma = Math.Abs(MomentAlong(c, m, a + (b - a) / 4)), mb = Math.Abs(MomentAlong(c, m, (a + b) / 2)), mc = Math.Abs(MomentAlong(c, m, a + 3 * (b - a) / 4));
        return 12.5 * mx / (2.5 * mx + 3 * ma + 4 * mb + 3 * mc);
    }

    void Serve()
    {
        var m = Model;
        var f = m.Frame;
        int D = Case("D"), C = Case("C (collateral)"), Lr = Case("Lr");
        // vertical: roof live load on the rafters, relative to the chord between the column tops
        double vert = 0;
        foreach (var ridge in m.RidgeNodes)
        {
            double uz = Results[Lr].Displacement(ridge).uz;
            vert = Math.Max(vert, Math.Abs(uz) * 1000);
        }
        double drift = 0;
        string driftCase = "";
        foreach (var w in m.WindCases.Where(w => !w.StartsWith("Wind minimum")))
        {
            var r = Results[Case(w)];
            foreach (var top in m.ColumnTops)
            {
                double d = Math.Abs(r.Displacement(top).ux) * m.Input.ServiceWind * 1000;
                if (d > drift + 1e-9) { drift = d; driftCase = w; }
            }
        }
        Service = new Serviceability(vert, m.Input.Span * 1000 / m.Input.VertLim, drift, m.Input.Eave * 1000 / m.Input.DriftLim, driftCase);
    }
}
