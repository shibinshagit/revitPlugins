using UQ.Core.Catalogue;
using UQ.Core.Design;
using UQ.Core.Frames;
using UQ.Core.Geometry;
using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Building;

public sealed record LayoutOptions(bool ExportJob = false, bool Secondary = true)
{
    public double PieceLimit => ExportJob ? SigmaRules.MaxLenExport : SigmaRules.MaxLenLine;
}

/// <summary>Places every member and joint of the building (spec section 7). Frame members are exact (toolkit rules);
/// gable members, purlins and girts are placed from the design geometry and marked provisional until the M1 rules.</summary>
public static class Layout
{
    public static string FrameId(int line) => $"F{line:00}";
    public static string GridLetter(int i) => i < 26 ? ((char)('A' + i)).ToString() : $"A{(char)('A' + i - 26)}";

    public static BuildingModel Build(DesignFile d, PlateCatalogue cat, LayoutOptions? options = null)
    {
        var o = options ?? new LayoutOptions();
        var frames = new Dictionary<string, FrameSet> { ["int"] = FrameBuilder.Build(d, "int"), ["end"] = FrameBuilder.Build(d, "end") };
        var members = new List<MemberInstance>();
        var joints = new List<JointInstance>();
        var warnings = new List<string>();
        int n = d.FrameLines, nS = d.NSpans;
        double bay = d.BayM * 1000.0, span = d.SpanM * 1000.0, B = d.BM * 1000.0, he = d.EaveM * 1000.0, L = (n - 1) * bay;
        var frameY = Enumerable.Range(0, n).Select(j => j * bay).ToList();
        var colX = Enumerable.Range(0, nS + 1).Select(c => c * span).ToList();

        for (int line = 1; line <= n; line++)
        {
            string kind = d.FrameKindOfLine(line);
            double y = frameY[line - 1];
            if (kind == "gable") { Gable(d, frames["int"], line, y, B, he, span, o, members, joints, warnings); continue; }
            Portal(d, cat, frames[kind], kind, line, y, members, joints);
        }
        if (o.Secondary) Secondary(d, frames["int"], frameY, B, he, span, L, o, members);
        var braced = BracedBays(n - 1, d.BracedBays);
        var rods = o.Secondary ? Rods(d, frames["int"], frameY, braced) : [];

        return new BuildingModel
        {
            Design = d, Catalogue = cat, Frames = frames, Members = members, Joints = joints,
            FrameY = frameY, ColumnX = colX, Warnings = warnings, Rods = rods, BracedBays = braced,
        };
    }

    /// <summary>The braced bays: the second bay from each end and the next ones inwards (the end bay itself when the building is short).</summary>
    public static List<int> BracedBays(int nBays, int perEnd)
    {
        perEnd = Math.Max(1, perEnd);
        int first = nBays >= 4 ? 1 : 0;
        var set = new SortedSet<int>();
        for (int k = 0; k < perEnd; k++)
        {
            int a = first + k, b = nBays - 1 - first - k;
            if (a < nBays) set.Add(a);
            if (b >= 0) set.Add(b);
        }
        return [.. set];
    }

    /// <summary>X-bracing rods: roof panels of RoofBracePanels purlin spaces on every half-rafter, side-wall tiers from base to eave.</summary>
    static List<RodInstance> Rods(DesignFile d, FrameSet fs, List<double> frameY, List<int> bays)
    {
        var rods = new List<RodInstance>();
        double th = fs.Theta, span = d.SpanM * 1000.0, he = d.EaveM * 1000.0, B = d.BM * 1000.0;
        int Dr = fs.Rafter.D, Dc = fs.Column.D;
        foreach (int bay in bays)
        {
            double y0 = frameY[bay], y1 = frameY[bay + 1];
            int k = 0;
            for (int s = 0; s < d.NSpans; s++)
                foreach (bool a in new[] { true, false })
                {
                    var lines = fs.PurlinS1;
                    double x0 = s * span + (a ? 0 : span);
                    var u = new Vec3(a ? Math.Cos(th) : -Math.Cos(th), 0, Math.Sin(th));
                    var nrm = new Vec3(a ? -Math.Sin(th) : Math.Sin(th), 0, Math.Cos(th));
                    var stops = new List<double>();
                    for (int i = 0; i < lines.Count; i += Math.Max(1, d.RoofBracePanels)) stops.Add(lines[i]);
                    if (stops[^1] < lines[^1] - 1) stops.Add(lines[^1]);
                    for (int p = 0; p + 1 < stops.Count; p++)
                    {
                        var lo = new Vec3(x0, 0, he) + u * stops[p] + nrm * (Dr / 2.0);
                        var hi = new Vec3(x0, 0, he) + u * stops[p + 1] + nrm * (Dr / 2.0);
                        Vec3 At(Vec3 v, double y) => new(v.X, y, v.Z);
                        rods.Add(new($"XR-B{bay + 1:00}-{++k:00}", "XR", "ROOF", bay, At(lo, y0), At(hi, y1), d.RoofRodDia));
                        rods.Add(new($"XR-B{bay + 1:00}-{++k:00}", "XR", "ROOF", bay, At(hi, y0), At(lo, y1), d.RoofRodDia));
                    }
                }
            k = 0;
            int tiers = Math.Max(1, d.WallTiers);
            for (int w = 0; w < 2; w++)
            {
                double x = w == 0 ? -Dc / 2.0 : B + Dc / 2.0;
                for (int t = 0; t < tiers; t++)
                {
                    double z0 = he * t / tiers, z1 = he * (t + 1) / tiers;
                    rods.Add(new($"XW-B{bay + 1:00}-{++k:00}", "XW", "WALL", bay, new(x, y0, z0), new(x, y1, z1), d.WallRodDia));
                    rods.Add(new($"XW-B{bay + 1:00}-{++k:00}", "XW", "WALL", bay, new(x, y0, z1), new(x, y1, z0), d.WallRodDia));
                }
            }
        }
        return rods;
    }

    static void Portal(DesignFile d, PlateCatalogue cat, FrameSet fs, string kind, int line, double y,
        List<MemberInstance> members, List<JointInstance> joints)
    {
        string F = FrameId(line), batch = kind == "int" ? "B01" : "B02";
        int nS = d.NSpans;
        double span = d.SpanM * 1000.0, he = d.EaveM * 1000.0, th = fs.Theta, K = fs.K;
        double tan = Math.Tan(th);
        int Dc = fs.Column.D, Dv = fs.ValleyColumn.D, Dr = fs.Rafter.D;

        MemberInstance Add(string uq, MemberType t, Vec2 start, Vec2 axis, Vec2 top)
        {
            var m = new MemberInstance
            {
                UqId = uq, Mark = t.Mark, Role = t.Role, Section = t.Section, FrameLine = line,
                Start = Vec3.InFrame(start, y), Axis = Vec3.InFrame(axis, 0), Top = Vec3.InFrame(top, 0),
                Length = t.Length, Category = t.Role.StartsWith("COL") ? MemberCategory.Column : MemberCategory.Framing,
                Group = "Frames", Type = t, Batch = batch,
            };
            members.Add(m);
            return m;
        }
        void Joint(string uq, string code, string mark, Vec2 wp, bool rh, params string[] ms)
        {
            var p = cat[mark];
            joints.Add(new JointInstance
            {
                UqId = uq, Code = code, Mark = mark, Kind = "frame", FrameLine = line, WorkPoint = wp, Y = y, RightHand = rh,
                Bolts = p.Holes.Count, Members = ms, Plates = [mark], Mass = p.Mass,
            });
        }
        void Base(string uq, MemberInstance col, bool endZone, Vec2 at)
        {
            int D = col.Section.D;
            string bp = (endZone ? "BP2-" : "BP1-") + D, fin = "FN-" + D;
            joints.Add(new JointInstance
            {
                UqId = uq, Code = endZone ? "C-02" : "C-01", Mark = (endZone ? "B2-" : "B1-") + D, Kind = "base", FrameLine = line,
                WorkPoint = at, Y = y, RightHand = false, Bolts = cat[fin].Holes.Count, Members = [col.UqId], Plates = [bp, fin],
                Mass = cat[bp].Mass + cat[fin].Mass,
            });
        }

        // columns
        var cols = new MemberInstance[nS + 1];
        for (int c = 0; c <= nS; c++)
        {
            bool ext = c == 0 || c == nS;
            var t = fs[ext ? "C1" : "C2"];
            string uq = ext ? $"{F}-C1-{(c == 0 ? 1 : 2)}" : $"{F}-C2-{c}";
            var top = c == nS ? new Vec2(-1, 0) : new Vec2(1, 0);
            cols[c] = Add(uq, t, new Vec2(c * span, t.StartCut), new Vec2(0, 1), top);
            Base($"{F}-BASE-{c + 1}", cols[c], ext && kind == "end", new Vec2(c * span, 0));
        }

        for (int s = 0; s < nS; s++)
        {
            double x0 = s * span, ridgeX = x0 + span / 2;
            var R = new Vec2(ridgeX, he + span / 2 * tan);
            var rafters = new List<MemberInstance>();
            foreach (bool a in new[] { true, false })
            {
                bool eave = a ? s == 0 : s == nS - 1;
                var P = new Vec2(a ? x0 : x0 + span, he);
                var u = a ? new Vec2(Math.Cos(th), Math.Sin(th)) : new Vec2(-Math.Cos(th), Math.Sin(th));
                var nrm = a ? new Vec2(-Math.Sin(th), Math.Cos(th)) : new Vec2(Math.Sin(th), Math.Cos(th));
                string half = $"{s + 1}{(a ? "A" : "B")}";
                var rt = fs[eave ? "R1" : "R2"];
                var raf = Add($"{F}-{(eave ? "R1" : "R2")}-{half}", rt, P + u * rt.StartCut, u, nrm);
                rafters.Add(raf);
                var kt = fs[eave ? "K1" : "K2"];
                var A = new Vec2(P.X, he - K);
                var Bp = P + u * K;
                var kd = (Bp - A).Unit;
                var kn = a ? kd.Perp : new Vec2(kd.Y, -kd.X);
                var knee = Add($"{F}-{(eave ? "K1" : "K2")}-{half}", kt, A + kd * kt.StartCut, kd, kn);
                var col = cols[a ? s : s + 1];
                bool rh = !a;
                Joint($"{F}-KB-{half}", "C-07", $"PKR-{Dr}", Bp, rh, raf.UqId, knee.UqId);
                if (eave)
                {
                    Joint($"{F}-EAVE-{(a ? "L" : "R")}", "C-03", $"PE-{Dc}-{Dr}", P, rh, col.UqId, raf.UqId);
                    Joint($"{F}-KA-{(a ? "L" : "R")}", "C-06", $"PKC-{Dc}-{Dr}", A, rh, col.UqId, knee.UqId);
                }
            }
            Joint($"{F}-APEX-{s + 1}", "C-04", $"PA-{Dr}", R, false, rafters[0].UqId, rafters[1].UqId);
        }
        for (int v = 1; v < nS; v++)
        {
            var V = new Vec2(v * span, he);
            string left = $"{F}-R2-{v}B", right = $"{F}-R2-{v + 1}A";
            Joint($"{F}-VALLEY-{v}", "C-05", $"PV-{Dv}-{Dr}", V, false, cols[v].UqId, left, right);
            Joint($"{F}-VKNEE-{v}", "C-08", $"PVK-{Dv}-{Dr}", new Vec2(V.X, he - K), false, cols[v].UqId, $"{F}-K2-{v}B", $"{F}-K2-{v + 1}A");
        }
    }

    /// <summary>Roof line height (work line) at x, mm.</summary>
    static double RoofZ(double x, double span, double he, double th)
    {
        double xs = x % span;
        if (xs < 0) xs += span;
        return he + (span / 2 - Math.Abs(xs - span / 2)) * Math.Tan(th);
    }

    static void Gable(DesignFile d, FrameSet fs, int line, double y, double B, double he, double span, LayoutOptions o,
        List<MemberInstance> members, List<JointInstance> joints, List<string> warnings)
    {
        string F = FrameId(line);
        double th = fs.Theta;
        var post = d.Sel.GetValueOrDefault("post");
        var graf = d.Sel.GetValueOrDefault("gableRaf");
        var corner = d.Sel.GetValueOrDefault("corner");
        if (post is null || graf is null || corner is null) { warnings.Add("design file has no gable sections; gable ends not placed"); return; }
        bool cornerOnB1 = corner.D is 300 or 350;
        if (d.CornerDouble && cornerOnB1) corner = corner with { Pair = true };
        double inward = line == 1 ? 1 : -1;
        double under = graf.D / 2.0 / Math.Cos(th) + 10.0;

        MemberInstance Add(string uq, string role, Section s, Vec3 start, Vec3 axis, Vec3 top, Vec3 open, double length, MemberCategory cat) =>
            Push(members, new MemberInstance
            {
                UqId = uq, Mark = uq[(F.Length + 1)..], Role = role, Section = s, FrameLine = line, Start = start, Axis = axis, Top = top,
                Open = open, Length = Py.Round(length, 1), Category = cat, Group = "Gables", Provisional = true, Batch = "B03",
            });

        for (int c = 0; c < 2; c++)
        {
            double x = c == 0 ? 0 : B;
            var m = Add($"{F}-CC-{c + 1}", "CORNER", corner, new Vec3(x, y, 10.0), Vec3.UnitZ, new Vec3(c == 0 ? 1 : -1, 0, 0),
                new Vec3(0, inward, 0), he - under - 10.0, MemberCategory.Column);
            if (cornerOnB1)
                joints.Add(new JointInstance
                {
                    UqId = $"{F}-BASE-{c + 1}", Code = "C-19", Mark = $"B1-{corner.D}", Kind = "base", FrameLine = line,
                    WorkPoint = new Vec2(x, 0), Y = y, RightHand = false, Bolts = 12, Members = [m.UqId],
                    Plates = [$"BP1-{corner.D}", $"FN-{corner.D}"],
                });
            else joints.Add(Bent($"{F}-BASE-{c + 1}", "C-19", "GB-2", line, new Vec2(x, 0), y, m.UqId));
        }
        int pi = 0;
        foreach (var gp in d.GablePosts)
        {
            pi++;
            double x = gp.X * 1000.0, top = gp.H * 1000.0 - under;
            var m = Add($"{F}-GP-{pi:00}", "POST", post, new Vec3(x, y, 10.0), Vec3.UnitZ, new Vec3(0, inward, 0), new Vec3(1, 0, 0),
                top - 10.0, MemberCategory.Column);
            joints.Add(Bent($"{F}-GB-{pi:00}", "C-17", "GB-1", line, new Vec2(x, 0), y, m.UqId));
            joints.Add(Bent($"{F}-GT-{pi:00}", "C-18", "GT-1", line, new Vec2(x, gp.H * 1000.0), y, m.UqId));
        }
        for (int s = 0; s < d.NSpans; s++)
            foreach (bool a in new[] { true, false })
            {
                double x0 = s * span + (a ? 0 : span);
                var u = new Vec3(a ? Math.Cos(th) : -Math.Cos(th), 0, Math.Sin(th));
                var nrm = new Vec3(a ? -Math.Sin(th) : Math.Sin(th), 0, Math.Cos(th));
                double len = d.LrafM * 1000.0 - JointCuts.Apex(graf.D, th);
                var start = new Vec3(x0, y, he);
                var pieces = len > o.PieceLimit ? new[] { len / 2, len / 2 } : new[] { len };
                double run = 0;
                for (int k = 0; k < pieces.Length; k++)
                {
                    Add($"{F}-GR-{s + 1}{(a ? "A" : "B")}{(pieces.Length > 1 ? $"-{k + 1}" : "")}", "GRAF", graf, start + u * run, u, nrm,
                        new Vec3(0, inward, 0), pieces[k] - (k < pieces.Length - 1 ? 5 : 0), MemberCategory.Framing);
                    run += pieces[k] + 5;
                }
            }
    }

    static JointInstance Bent(string uq, string code, string mark, int line, Vec2 wp, double y, string member) => new()
    {
        UqId = uq, Code = code, Mark = mark, Kind = "bent", FrameLine = line, WorkPoint = wp, Y = y, RightHand = false,
        Bolts = BentParts.All[mark].Bolts, Members = [member], Plates = [], Mass = BentParts.All[mark].Mass,
    };

    static MemberInstance Push(List<MemberInstance> list, MemberInstance m) { list.Add(m); return m; }

    /// <summary>Whole-bay pieces up to the piece limit, joints staggered between neighbouring lines.</summary>
    public static List<(int first, int bays)> Pieces(int nBays, double bay, double limit, bool stagger)
    {
        int max = Math.Max(1, (int)Math.Floor(limit / bay + 1e-9));
        var o = new List<(int, int)>();
        int at = 0;
        if (stagger && nBays > max)
        {
            int first = Math.Max(1, (max + 1) / 2);
            o.Add((0, first));
            at = first;
        }
        while (at < nBays)
        {
            int b = Math.Min(max, nBays - at);
            o.Add((at, b));
            at += b;
        }
        return o;
    }

    static void Secondary(DesignFile d, FrameSet fs, List<double> frameY, double B, double he, double span, double L, LayoutOptions o,
        List<MemberInstance> members)
    {
        double th = fs.Theta, bay = d.BayM * 1000.0;
        int nBays = frameY.Count - 1;
        var pI = d.Sel.GetValueOrDefault("purlinI");
        var pE = d.Sel.GetValueOrDefault("purlinE") ?? pI;
        var girt = d.Sel.GetValueOrDefault("girt");
        var post = d.Sel.GetValueOrDefault("post");
        int Dr = fs.Rafter.D, Dc = fs.Column.D;

        void Run(string id, string role, Section s, Vec3 origin, Vec3 axis, Vec3 top, Vec3 open, double total, IReadOnlyList<(double at, double len)> pieces)
        {
            int k = 0;
            foreach (var (at, len) in pieces)
            {
                k++;
                members.Add(new MemberInstance
                {
                    UqId = $"{id}-{k:00}", Mark = $"{id}-{k:00}", Role = role, Section = s, FrameLine = 0,
                    Start = origin + axis * at, Axis = axis, Top = top, Open = open, Length = Py.Round(len, 1),
                    Category = MemberCategory.Framing, Group = "Secondary", Provisional = true, Batch = role == "PURLIN" ? "B04" : "B05",
                });
            }
        }

        if (pI is not null)
            for (int s = 0; s < d.NSpans; s++)
                foreach (bool a in new[] { true, false })
                {
                    bool eave = a ? s == 0 : s == d.NSpans - 1;
                    var lines = eave ? fs.PurlinS1 : fs.PurlinS2;
                    double x0 = s * span + (a ? 0 : span);
                    var u = new Vec3(a ? Math.Cos(th) : -Math.Cos(th), 0, Math.Sin(th));
                    var nrm = new Vec3(a ? -Math.Sin(th) : Math.Sin(th), 0, Math.Cos(th));
                    for (int i = 0; i < lines.Count; i++)
                    {
                        var sec = eave && i == 0 ? pE! : pI;
                        var origin = new Vec3(x0, 0, he) + u * lines[i] + nrm * (Dr / 2.0 + sec.D / 2.0);
                        var pcs = Pieces(nBays, bay, o.PieceLimit, i % 2 == 1)
                            .Select(p => (p.first * bay, p.bays * bay - 10.0)).ToList();
                        Run($"P-{s + 1}{(a ? "A" : "B")}-{i + 1:00}", "PURLIN", sec, origin, Vec3.UnitY, nrm, u, L, pcs);
                    }
                }

        if (girt is not null)
        {
            for (int w = 0; w < 2; w++)
            {
                double x = w == 0 ? -Dc / 2.0 - girt.D / 2.0 : B + Dc / 2.0 + girt.D / 2.0;
                var top = new Vec3(w == 0 ? -1 : 1, 0, 0);
                for (int i = 0; i < fs.GirtZ.Count; i++)
                {
                    var pcs = Pieces(nBays, bay, o.PieceLimit, i % 2 == 1).Select(p => (p.first * bay, p.bays * bay - 10.0)).ToList();
                    Run($"G-S{w + 1}-{i + 1:00}", "GIRT", girt, new Vec3(x, 0, fs.GirtZ[i]), Vec3.UnitY, top, -Vec3.UnitZ, L, pcs);
                }
            }
            double off = (post?.D ?? 300) / 2.0 + girt.D / 2.0;
            var stops = new List<double> { 0 };
            stops.AddRange(d.GablePosts.Select(p => p.X * 1000.0));
            stops.Add(B);
            stops = stops.Distinct().OrderBy(v => v).ToList();
            for (int w = 0; w < 2; w++)
            {
                double y = w == 0 ? -off : L + off;
                var top = new Vec3(0, w == 0 ? -1 : 1, 0);
                for (int i = 0; i < fs.GirtZ.Count; i++)
                {
                    var pcs = new List<(double, double)>();
                    double from = 0;
                    for (int k = 1; k < stops.Count; k++)
                        if (stops[k] - from > o.PieceLimit || k == stops.Count - 1)
                        {
                            double to = stops[k] - from > o.PieceLimit ? stops[k - 1] : stops[k];
                            if (to <= from) to = stops[k];
                            pcs.Add((from, to - from - 10.0));
                            from = to;
                        }
                    if (from < B - 1) pcs.Add((from, B - from));
                    Run($"G-E{w + 1}-{i + 1:00}", "GIRT", girt, new Vec3(0, y, fs.GirtZ[i]), Vec3.UnitX, top, -Vec3.UnitZ, B, pcs);
                }
            }
        }
    }
}
