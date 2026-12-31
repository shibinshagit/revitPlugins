using UQ.Core.Model;

namespace UQ.Core.Analysis;

/// <summary>A member of the frame for design checks: its elements in order, its length coordinate and which flange is on local +y.</summary>
public sealed class FrameMember
{
    public required string Group { get; init; }           // colExt, colInt, raf, knee
    public required string Name { get; init; }
    public required Section Section { get; init; }
    public List<(int element, double s0, double length)> Elements { get; } = [];
    /// <summary>The flange on the local +y face: "outer", "inner", "top", "bottom" or "either".</summary>
    public string PlusY { get; init; } = "either";
    public double Length => Elements.Sum(e => e.length);
}

/// <summary>The plane frame of one portal (interior or end-zone) with its basic load cases, laid out like the design tool:
/// columns in four elements (three below the knee point), rafters in six per half (eave to knee point, then five equal),
/// knee struts pinned at both ends, pinned bases.</summary>
public sealed class PortalModel
{
    public required DesignInput Input { get; init; }
    public required Geometry Geo { get; init; }
    public required string Kind { get; init; }              // int or end
    public required Frame2D Frame { get; init; }
    public required List<FrameMember> Members { get; init; }
    public required List<int> Bases { get; init; }
    public required List<int> EaveNodes { get; init; }
    public required List<int> RidgeNodes { get; init; }
    public required List<int> ColumnTops { get; init; }
    public required Dictionary<string, Section> Sections { get; init; }
    public List<Frame2D.LoadCase> Cases { get; } = [];
    public List<string> WindCases { get; } = [];
    public double Wseis { get; set; }
    public double LrRed { get; set; }

    const double Gravity = 9.81e-3;      // kN per kg

    public static PortalModel Build(DesignInput inp, Geometry g, string kind, IReadOnlyDictionary<string, Section> sel)
    {
        var f = new Frame2D();
        var colExt = sel[$"{kind}_colExt"];
        var colInt = sel.TryGetValue($"{kind}_colInt", out var ci) ? ci : colExt;
        var raf = sel[$"{kind}_raf"];
        var ssE = SectionStrength.Of(colExt, inp.Fy);
        var ssI = SectionStrength.Of(colInt, inp.Fy);
        var ssR = SectionStrength.Of(raf, inp.Fy);
        double E = Steel.E * 1000;   // kN/m²
        double EAc = E * ssE.A * 1e-6, EIc = E * ssE.Ix * 1e-12, EAv = E * ssI.A * 1e-6, EIv = E * ssI.Ix * 1e-12;
        double EAr = E * ssR.A * 1e-6, EIr = E * ssR.Ix * 1e-12;
        double he = g.He, K = g.K, th = g.Theta;
        var members = new List<FrameMember>();
        var bases = new List<int>();
        var tops = new List<int>();
        var kneeNodes = new List<int>();
        int nS = inp.NSpans;
        for (int c = 0; c <= nS; c++)
        {
            bool ext = c == 0 || c == nS;
            double x = c * inp.Span;
            double[] zs = [0, (he - K) / 3, 2 * (he - K) / 3, he - K, he];
            var m = new FrameMember
            {
                Group = ext ? "colExt" : "colInt", Name = $"column {c + 1}", Section = ext ? colExt : colInt,
                PlusY = !ext ? "either" : c == 0 ? "outer" : "inner",
            };
            int prev = f.Node(x, 0);
            bases.Add(prev);
            f.Supports[prev] = (true, true, false);
            for (int k = 1; k < zs.Length; k++)
            {
                int n = f.Node(x, zs[k]);
                int e = f.Add(new Frame2D.Element(prev, n, ext ? EAc : EAv, ext ? EIc : EIv, Tag: m.Group));
                m.Elements.Add((e, zs[k - 1], zs[k] - zs[k - 1]));
                prev = n;
                if (k == 3) kneeNodes.Add(n);
            }
            tops.Add(prev);
            members.Add(m);
        }
        var eaves = new List<int> { tops[0], tops[^1] };
        var ridges = new List<int>();
        for (int s = 0; s < nS; s++)
        {
            double x0 = s * inp.Span;
            var m = new FrameMember { Group = "raf", Name = $"rafter span {s + 1}", Section = raf, PlusY = "top" };
            double c = Math.Cos(th), sn = Math.Sin(th);
            var st = new List<double> { 0, K };
            for (int k = 1; k <= 5; k++) st.Add(K + (g.Lraf - K) * k / 5);
            // left half, eave to ridge
            int prev = tops[s];
            for (int k = 1; k < st.Count; k++)
            {
                int n = f.Node(x0 + st[k] * c, he + st[k] * sn);
                int e = f.Add(new Frame2D.Element(prev, n, EAr, EIr, Tag: "raf"));
                m.Elements.Add((e, st[k - 1], st[k] - st[k - 1]));
                if (k == 1) AddKnee(f, members, kneeNodes[s], n, raf, EAr, EIr, $"knee span {s + 1}A");
                prev = n;
            }
            ridges.Add(prev);
            // right half, ridge to eave
            double xr = x0 + inp.Span;
            for (int k = st.Count - 2; k >= 0; k--)
            {
                int n = k == 0 ? tops[s + 1] : f.Node(xr - st[k] * c, he + st[k] * sn);
                int e = f.Add(new Frame2D.Element(prev, n, EAr, EIr, Tag: "raf"));
                m.Elements.Add((e, 2 * g.Lraf - st[k + 1], st[k + 1] - st[k]));
                if (k == 1) AddKnee(f, members, n, kneeNodes[s + 1], raf, EAr, EIr, $"knee span {s + 1}B");
                prev = n;
            }
            members.Add(m);
        }
        var pm = new PortalModel
        {
            Input = inp, Geo = g, Kind = kind, Frame = f, Members = members, Bases = bases, EaveNodes = eaves, RidgeNodes = ridges,
            ColumnTops = tops, Sections = new Dictionary<string, Section>(sel),
        };
        pm.AddCases();
        return pm;
    }

    static void AddKnee(Frame2D f, List<FrameMember> members, int a, int b, Section raf, double EA, double EI, string name)
    {
        var m = new FrameMember { Group = "knee", Name = name, Section = raf, PlusY = "either" };
        int e = f.Add(new Frame2D.Element(a, b, EA, EI, true, true, "knee"));
        var (_, _, L) = f.Dir(e);
        m.Elements.Add((e, 0, L));
        members.Add(m);
    }

    IEnumerable<FrameMember> Of(string group) => Members.Where(m => m.Group == group);

    double Kgm(Section s) => SectionStrength.Of(s, Input.Fy).A * 7.85e-3;

    void AddCases()
    {
        var i = Input;
        var g = Geo;
        var f = Frame;
        double bay = g.Bay;

        // D: self weight, roof dead load along the slope, purlins, girts and wall cladding on the exterior columns
        var D = new Frame2D.LoadCase("D");
        double total = 0;
        foreach (var m in Members)
            foreach (var (e, _, L) in m.Elements)
            {
                double w = Kgm(m.Section) * Gravity;
                D.Global(f, e, 0, -w);
                total += w * L;
            }
        var pI = Sections.GetValueOrDefault("purlinI");
        var girt = Sections.GetValueOrDefault("girt");
        double purlinPerHalf = pI is null ? 0 : g.NP * Kgm(pI) * Gravity * bay;
        foreach (var m in Of("raf"))
            foreach (var (e, _, L) in m.Elements)
            {
                double q = i.RoofDead * bay + purlinPerHalf / g.Lraf;
                D.Global(f, e, 0, -q);
                total += q * L;
            }
        double girtLine = girt is null ? 0 : g.NG * Kgm(girt) * Gravity * bay;
        foreach (var m in Of("colExt"))
            foreach (var (e, _, L) in m.Elements)
            {
                double q = i.WallDead * bay + girtLine / g.He;
                D.Global(f, e, 0, -q);
                total += q * L;
            }
        Cases.Add(D);

        var C = new Frame2D.LoadCase("C (collateral)");
        double totalC = 0;
        foreach (var m in Of("raf"))
            foreach (var (e, _, L) in m.Elements)
            {
                C.Global(f, e, 0, -i.Collateral * bay, perHorizontal: true);
                totalC += i.Collateral * bay * L * Math.Cos(g.Theta);
            }
        Cases.Add(C);
        Wseis = total + totalC;

        LrRed = i.LiveReduce ? Math.Max(i.RoofLive * Asce7.LiveReduction(i.Span * bay, i.Theta), Math.Min(i.RoofLive, 0.58)) : i.RoofLive;
        var Lr = new Frame2D.LoadCase("Lr");
        foreach (var m in Of("raf"))
            foreach (var (e, _, _) in m.Elements) Lr.Global(f, e, 0, -LrRed * bay, perHorizontal: true);
        Cases.Add(Lr);

        AddWind();

        double cs = Asce7.Cs(i);
        foreach (int dir in new[] { 1, -1 })
        {
            var Eq = new Frame2D.LoadCase(dir > 0 ? "Seismic →" : "Seismic ←");
            for (int c = 0; c < ColumnTops.Count; c++)
            {
                double share = (c == 0 || c == ColumnTops.Count - 1 ? 0.5 : 1.0) / i.NSpans;
                Eq.Nodal.Add((ColumnTops[c], dir * cs * Wseis * share, 0, 0));
            }
            Cases.Add(Eq);
        }

        var T = new Frame2D.LoadCase("Temperature +ΔT, roof top face hotter");
        foreach (var m in Of("raf"))
            foreach (var (e, _, _) in m.Elements)
                T.Thermal.Add((e, Steel.Alpha * i.DT, -Steel.Alpha * i.DTg / (m.Section.D / 1000.0)));
        // knee struts sit below the roof sheet and take half the rise
        foreach (var m in Of("knee"))
            foreach (var (e, _, _) in m.Elements) T.Thermal.Add((e, Steel.Alpha * i.DT / 2, 0));
        Cases.Add(T);
    }

    /// <summary>The ten wind cases of the design tool: case A both ways, case B with roof zone 2 on either half, each with ±GCpi, and the minimum load.</summary>
    void AddWind()
    {
        var i = Input;
        var g = Geo;
        bool end = Kind == "end";
        double qh = Asce7.Q(g.He, i), gcpi = Asce7.GCpi(i.Enclosure), bay = g.Bay;
        var A = Asce7.CaseA(i.Theta);
        var Bc = Asce7.CaseB();
        string E = end ? "E" : "";
        double zone2 = Math.Min(0.5 * g.B, 2.5 * g.He);

        foreach (int dir in new[] { 1, -1 })
            foreach (int sg in new[] { 1, -1 })
            {
                string name = $"Wind A {(dir > 0 ? "→ (transverse, from left)" : "← (transverse, from right)")} ({(sg > 0 ? "+" : "−")}GCpi)";
                var lc = new Frame2D.LoadCase(name);
                double pi = sg * gcpi;
                Wall(lc, windward: true, dir, qh * (A["1" + E] - pi) * bay);
                Wall(lc, windward: false, dir, qh * (A["4" + E] - pi) * bay);
                Roof(lc, (x, up) =>
                {
                    double xw = dir > 0 ? x : g.B - x;
                    bool windwardSlope = dir > 0 ? up : !up;
                    string z = windwardSlope && xw < zone2 ? "2" : "3";
                    return qh * (A[z + E] - pi) * bay;
                });
                Cases.Add(lc);
                WindCases.Add(name);
            }
        foreach (bool leftHalf in new[] { true, false })
            foreach (int sg in new[] { 1, -1 })
            {
                string name = $"Wind B (longitudinal), zone 2 {(leftHalf ? "left" : "right")} half ({(sg > 0 ? "+" : "−")}GCpi)";
                var lc = new Frame2D.LoadCase(name);
                double pi = sg * gcpi;
                Wall(lc, windward: true, 1, qh * (Bc["z1" + E] - pi) * bay);
                Wall(lc, windward: false, 1, qh * (Bc["z4" + E] - pi) * bay);
                Roof(lc, (x, _) => qh * (Bc[((x < g.B / 2) == leftHalf ? "z2" : "z3") + E] - pi) * bay);
                if (end)
                    foreach (int top in new[] { ColumnTops[0], ColumnTops[^1] }) lc.Nodal.Add((top, 0, -BraceColumnForce, 0));
                Cases.Add(lc);
                WindCases.Add(name);
            }
        foreach (int dir in new[] { 1, -1 })
        {
            string name = $"Wind minimum (1 kN/m²) {(dir > 0 ? "→" : "←")}";
            var lc = new Frame2D.LoadCase(name);
            var col = dir > 0 ? Members.First(m => m.Group == "colExt") : Members.Last(m => m.Group == "colExt");
            foreach (var (e, _, _) in col.Elements) lc.Global(Frame, e, dir * i.PMinWall * bay, 0);
            // only the windward slope of the windward span is exposed; downstream spans are shielded
            var raf = dir > 0 ? Members.First(m => m.Group == "raf") : Members.Last(m => m.Group == "raf");
            foreach (var (e, _, _) in raf.Elements)
            {
                var (c, s, _) = Frame.Dir(e);
                bool rising = (c > 0) == (s > 0);
                if (dir > 0 ? rising : !rising) lc.Global(Frame, e, dir * i.PMinRoof * bay * Math.Abs(s), 0);
            }
            Cases.Add(lc);
            WindCases.Add(name);
        }
    }

    /// <summary>Longitudinal wind on the upper half of the gable wall, shared by both side walls and the braced bays of one end (kN per side).</summary>
    public double BraceSideForce
    {
        get
        {
            double gable = Geo.B * Geo.He + Input.NSpans * Geo.Span * Geo.Rise / 2;
            return Input.PMinWall * gable / 4 / Math.Max(1, Input.BracedBays);
        }
    }

    /// <summary>Axial compression the wall X-bracing puts into the exterior column of a braced-bay frame (kN).</summary>
    public double BraceColumnForce => BraceSideForce * Geo.He / Geo.Bay;

    /// <summary>Wall pressure p (kN/m, + toward the wall) on the windward or leeward exterior column for wind blowing in direction dir.</summary>
    void Wall(Frame2D.LoadCase lc, bool windward, int dir, double p)
    {
        var left = Members.First(m => m.Group == "colExt");
        var right = Members.Last(m => m.Group == "colExt");
        bool onLeft = windward == (dir > 0);
        var col = onLeft ? left : right;
        double gx = onLeft ? p : -p;   // pressure on the left wall pushes +X, on the right wall −X
        foreach (var (e, _, _) in col.Elements) lc.Global(Frame, e, gx, 0);
    }

    /// <summary>Roof pressure p(x, rising) in kN/m (+ toward the surface) applied normal to each rafter element.</summary>
    void Roof(Frame2D.LoadCase lc, Func<double, bool, double> p)
    {
        foreach (var m in Members.Where(m => m.Group == "raf"))
            foreach (var (e, _, _) in m.Elements)
            {
                var el = Frame.Elements[e];
                double xm = (Frame.Nodes[el.I].X + Frame.Nodes[el.J].X) / 2;
                var (c, s, _) = Frame.Dir(e);
                bool rising = (c > 0) == (s > 0);
                // outward normal of the roof surface; pressure acts against it
                double nx = rising ? -Math.Sin(Geo.Theta) : Math.Sin(Geo.Theta), nz = Math.Cos(Geo.Theta);
                double q = p(xm, rising);
                lc.Global(Frame, e, -q * nx, -q * nz);
            }
    }
}
