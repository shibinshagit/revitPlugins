using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UQ.Core.Analysis;
using UQ.Core.Catalogue;
using UQ.Core.Model;
namespace UQ.Core.Design;

/// <summary>One line of the design summary: a member group or joint with its governing utilisation.</summary>
public sealed record DesignRow(string Group, string Name, string Section, double U, string Combo, string Check);

/// <summary>The engine's design of a building: sections, analysis, checks and the design file UQ Builder models from.</summary>
public sealed class EngineResult
{
    public required DesignInput Input { get; init; }
    public required Analysis.Geometry Geo { get; init; }
    public required IReadOnlyDictionary<string, Section> Sel { get; init; }
    public required IReadOnlyDictionary<string, PortalDesign> Frames { get; init; }
    public required IReadOnlyDictionary<string, JointDesign> Joints { get; init; }
    public required SecondaryDesign Secondary { get; init; }
    public required List<DesignRow> Rows { get; init; }
    public required List<string> Fails { get; init; }
    public required List<string> Log { get; init; }
    public required double SteelKg { get; init; }
    public required byte[] Json { get; init; }
    public required DesignFile Design { get; init; }
    public bool Passes => Fails.Count == 0;
    public double KgPerM2 => SteelKg / (Geo.B * Geo.Length);
    public DesignRow Worst => Rows.MaxBy(r => r.U)!;
}

/// <summary>Designs a warehouse from the project form: ASCE 7-16 loads, second-order frame analysis, AISI S100-16 / AISC 360-16 checks.
/// Every group gets the lightest catalogue section that passes, unless the engineer locked it.</summary>
public static class Engine
{
    public const string Basis = "ASCE 7-16 · AISI S100-16 (DSM) · AISC 360-16 · LRFD";

    static readonly string[] FrameKeys = ["colExt", "colInt", "raf"];
    static readonly string[] SecondaryKeys = ["purlinI", "purlinE", "girt", "post", "gableRaf", "corner"];

    /// <summary>Catalogue sections usable for a group, lightest first. Frame members are back-to-back pairs 300 or 350 deep (spec section 3).</summary>
    public static IReadOnlyList<Section> Candidates(string key)
    {
        bool frame = FrameKeys.Contains(key);
        bool pairs = frame || key is "post" or "gableRaf" or "corner";
        bool singles = !frame;
        int minD = key is "purlinI" or "purlinE" or "girt" ? 220 : 150;
        var list = new List<Section>();
        foreach (var e in SectionCatalogue.All)
        {
            if (frame && e.D is not (300 or 350)) continue;
            if (e.D < minD) continue;
            string t = e.T.ToString("0.0", CultureInfo.InvariantCulture);
            if (singles) list.Add(DesignInput.SectionOf($"S{e.Series}{e.D}x{t}"));
            if (pairs) list.Add(DesignInput.SectionOf($"D{e.Series}{e.D}x{t}"));
        }
        return list.OrderBy(s => s.MassPerMetre).ThenBy(s => s.D).ToList();
    }

    /// <summary>Input faults of the project form; any fault stops the design.</summary>
    public static List<string> Validate(DesignInput i)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(i.Job) || !i.Job.All(char.IsLetterOrDigit)) e.Add("Job number: letters and digits only, e.g. QW60");
        if (i.NSpans is < 1 or > 6) e.Add("Spans: 1 to 6");
        if (i.Span is < 12 or > 24) e.Add("Span width: 12 to 24 m");
        if (i.Eave is < 6 or > 10) e.Add("Eave height: 6 to 10 m");
        if (i.Bay is < 1.5 or > 3.0) e.Add("Frame spacing: 1.5 to 3.0 m");
        if (i.Length < 3 * i.Bay) e.Add("Length: at least 3 bays");
        if (i.V is < 25 or > 75) e.Add("Wind speed: 25 to 75 m/s");
        if (i.Exposure is not ("B" or "C" or "D")) e.Add("Exposure: B, C or D");
        if (Math.Abs(i.Theta - 10) > 1e-9) e.Add("Roof pitch: 10° (v1)");
        foreach (var (k, id) in i.Locks)
            if (!Section.TryParseId(id, out _, out _, out _, out _) || !Candidates(k).Any(s => s.Id == id))
                e.Add($"Locked section {id} is not allowed for {k}");
        return e;
    }

    /// <summary>The UNIQUBE standard knee: 1.0 m to 12 m spans, 1.5 m to 18 m, 2.5 m beyond; never under the R09 minimum for the rafter depth.</summary>
    public static double KneeFor(DesignInput i, int rafD)
    {
        double k = i.Knee > 0 ? i.Knee : i.Span <= 12 + 1e-9 ? 1.0 : i.Span <= 18 + 1e-9 ? 1.5 : 2.5;
        return Math.Max(k, DesignFile.MinKnee(rafD));
    }

    public static EngineResult Run(DesignInput input, Action<string>? progress = null)
    {
        var faults = Validate(input);
        if (faults.Count > 0) throw new ArgumentException(string.Join("; ", faults));
        var log = new List<string>();
        void Log(string s) { log.Add(s); progress?.Invoke(s); }

        var i = input;
        int bays = Math.Max(1, (int)Math.Round(i.Length / i.Bay));
        if (Math.Abs(i.Length / bays - i.Bay) > 1e-6) Log($"Frame spacing set to {F(i.Length / bays)} m ({bays} equal bays in {F(i.Length)} m)");

        var sel = new Dictionary<string, Section>();

        // bracing first (it sets the wind on the end frames): braced bays so the rods stay at M30 or less, two once there are more than 21 frame lines
        double kneeM = KneeFor(i, 300);
        var dIn = i with { Knee = kneeM };
        var geo = Analysis.Geometry.Of(dIn, kneeM);
        int nb = i.BracedBays > 0 ? i.BracedBays : geo.Lines > 21 ? 2 : 1;
        SecondaryDesign sd;
        for (; ; nb++)
        {
            dIn = dIn with { BracedBays = nb };
            sd = SizeSecondary(dIn, geo, sel);
            bool rodsOk = sd.RoofRod <= 30 && sd.WallRod <= 30;
            bool strutsOk = sd.Checks.Where(c => c.Key is "purlinE" or "gableRaf").All(c => c.U <= 1 + 1e-9);
            if ((rodsOk && strutsOk) || nb >= Math.Max(2, geo.Lines / 4) || i.BracedBays > 0) break;
        }
        Log($"Bracing: {nb} braced bay(s) per side, roof rods M{sd.RoofRod:0}, wall rods M{sd.WallRod:0}");
        foreach (var c in sd.Checks) Log($"{c.Name}: {c.Section.Id} u {c.U:0.00}");

        // the rafter depth decides the knee, and the knee changes the frame: size again until it settles
        Dictionary<string, PortalDesign> frames = [];
        for (int pass = 0; pass < 3; pass++)
        {
            frames = SizeFrames(dIn, geo, sel, Log);
            double k = Math.Max(kneeM, Math.Max(KneeFor(i, sel["int_raf"].D), KneeFor(i, sel["end_raf"].D)));
            if (Math.Abs(k - kneeM) < 1e-9) break;
            kneeM = k;
            dIn = dIn with { Knee = kneeM };
            geo = Analysis.Geometry.Of(dIn, kneeM);
            Log($"Knee length {F(kneeM)} m for {sel["int_raf"].D} deep rafters; sizing again");
        }
        if (i.NSpans == 1) { sel["int_colInt"] = sel["int_colExt"]; sel["end_colInt"] = sel["end_colExt"]; }
        var joints = frames.ToDictionary(kv => kv.Key, kv => new JointDesign(kv.Value));
        return Finish(i, dIn, geo, sel, frames, joints, sd, nb, log, Log);
    }

    static Dictionary<string, PortalDesign> SizeFrames(DesignInput i, Analysis.Geometry geo, Dictionary<string, Section> sel, Action<string> Log)
    {
        var frames = new Dictionary<string, PortalDesign>();
        // interior first; end-zone frames start from the interior sections
        foreach (var kind in new[] { "int", "end" })
        {
            var idx = new Dictionary<string, int>();
            foreach (var k in FrameKeys)
            {
                var cands = Candidates(k);
                string key = $"{kind}_{k}";
                if (i.Locks.TryGetValue(key, out var lk)) { idx[k] = cands.ToList().FindIndex(s => s.Id == lk); continue; }
                idx[k] = kind == "end" ? cands.ToList().FindIndex(s => s.Id == sel[$"int_{k}"].Id) : 0;
            }
            for (int iter = 0; ; iter++)
            {
                foreach (var k in FrameKeys) sel[$"{kind}_{k}"] = Candidates(k)[idx[k]];
                var pm = PortalModel.Build(i, geo, kind, sel);
                var pd = new PortalDesign(pm);
                var jd = new JointDesign(pd);
                var bump = new HashSet<string>();
                foreach (var g in pd.Groups.Where(g => g.U > 1 + 1e-9))
                    bump.Add(g.Group == "knee" ? "raf" : g.Group);
                if (pd.Service.Vert > pd.Service.VertLim) bump.Add("raf");
                if (pd.Service.Drift > pd.Service.DriftLim) bump.Add("colExt");
                foreach (var b in jd.Bolts.Values.Where(b => b.U > 1 + 1e-9))
                    bump.Add(b.Key == "eaveColumn" ? "colExt" : "raf");
                if (i.NSpans == 1) bump.Remove("colInt");
                string sum = string.Join(", ", pd.Groups.Select(g => $"{g.Group} {sel.GetValueOrDefault($"{kind}_{(g.Group == "knee" ? "raf" : g.Group)}")?.Id} u {g.U:0.00}"));
                Log($"{(kind == "int" ? "Interior" : "End-zone")} frame, trial {iter + 1}: {sum}");
                var movable = bump.Where(k => !i.Locks.ContainsKey($"{kind}_{k}") && idx[k] + 1 < Candidates(k).Count).ToList();
                if (bump.Count == 0 || movable.Count == 0 || iter > 60)
                {
                    frames[kind] = pd;
                    break;
                }
                foreach (var k in movable) idx[k]++;
            }
        }
        return frames;
    }

    static EngineResult Finish(DesignInput i, DesignInput dIn, Analysis.Geometry geo, Dictionary<string, Section> sel, Dictionary<string, PortalDesign> frames,
        Dictionary<string, JointDesign> joints, SecondaryDesign sd, int nb, List<string> log, Action<string> Log)
    {

        var rows = new List<DesignRow>();
        string Name(string g) => g switch { "colExt" => "Exterior columns", "colInt" => "Interior columns", "raf" => "Rafters", "knee" => "Knee braces", _ => g };
        foreach (var (kind, pd) in frames)
        {
            string grp = kind == "int" ? "Interior frames" : "End-zone frames";
            foreach (var g in pd.Groups)
            {
                if (g.Group == "colInt" && i.NSpans == 1) continue;
                var s = sel[$"{kind}_{(g.Group == "knee" ? "raf" : g.Group)}"];
                rows.Add(new(grp, Name(g.Group), s.Id, g.U, g.Combo, g.Check));
            }
            rows.Add(new(grp, "Vertical deflection", "", pd.Service.UVert, "Lr", $"{pd.Service.Vert:0.0} mm ≤ span/{i.VertLim:0}"));
            rows.Add(new(grp, "Eave drift", "", pd.Service.UDrift, pd.Service.DriftCase, $"{pd.Service.Drift:0.0} mm ≤ eave/{i.DriftLim:0}"));
            foreach (var b in joints[kind].Bolts.Values)
                rows.Add(new(grp, $"Joint {b.Key}", $"{b.N} × M16 8.8", b.U, b.Force.Combo, b.Gov));
        }
        foreach (var c in sd.Checks)
        {
            rows.Add(new(c.Key is "post" or "gableRaf" or "corner" ? "Gable end frames" : "Secondary", c.Name, c.Section.Id, c.U, c.Combo, c.Mode));
            if (c.DeflLim > 0) rows.Add(new(c.Key is "post" or "gableRaf" or "corner" ? "Gable end frames" : "Secondary", c.Name + " deflection", c.Section.Id, c.UDefl, "service", $"{c.Defl:0.0} mm ≤ L/{i.SecDeflLim:0}"));
        }
        rows.Add(new("Bracing", "Roof X-bracing rods", $"M{sd.RoofRod:0}", sd.URoofRods, "minimum wind", "tension"));
        rows.Add(new("Bracing", "Wall X-bracing rods", $"M{sd.WallRod:0}", sd.UWallRods, "minimum wind", "tension"));

        var fails = rows.Where(r => r.U > 1 + 1e-9).Select(r => $"{r.Group} {r.Name} {r.Section}: u {r.U:0.000}").ToList();
        double kg = SteelKg(dIn, geo, sel);
        Log(fails.Count == 0
            ? $"All utilisations ≤ 1.00 · design passes · {kg / (geo.B * geo.Length):0.0} kg/m²"
            : $"{fails.Count} check(s) over 1.00: {string.Join("; ", fails.Take(3))}");

        var json = Write(dIn, geo, sel, frames, joints, sd, rows, fails, kg, nb);
        var design = DesignFile.Parse(json, $"engine:{i.Job}", i.Job);
        var bad = design.Validate().Where(f => f.Rule != "R15").ToList();
        if (bad.Count > 0) throw new InvalidOperationException("design file fails validation: " + string.Join("; ", bad.Select(f => f.Message)));
        return new EngineResult
        {
            Input = dIn, Geo = geo, Sel = sel, Frames = frames, Joints = joints, Secondary = sd, Rows = rows, Fails = fails, Log = log,
            SteelKg = kg, Json = json, Design = design,
        };
    }

    static SecondaryDesign SizeSecondary(DesignInput i, Analysis.Geometry g, Dictionary<string, Section> sel)
    {
        var idx = SecondaryKeys.ToDictionary(k => k, k =>
            i.Locks.TryGetValue(k, out var lk) ? Candidates(k).ToList().FindIndex(s => s.Id == lk) : 0);
        for (int iter = 0; ; iter++)
        {
            foreach (var k in SecondaryKeys) sel[k] = Candidates(k)[idx[k]];
            var sd = new SecondaryDesign(i, g, sel);
            var bump = sd.Checks.Where(c => (c.U > 1 + 1e-9 || c.UDefl > 1 + 1e-9) && !i.Locks.ContainsKey(c.Key) && idx[c.Key] + 1 < Candidates(c.Key).Count)
                .Select(c => c.Key).ToList();
            if (bump.Count == 0 || iter > 80) return sd;
            foreach (var k in bump) idx[k]++;
        }
    }

    /// <summary>Steel mass of the primary and secondary members (kg), as the BOQ of the design tool.</summary>
    public static double SteelKg(DesignInput i, Analysis.Geometry g, IReadOnlyDictionary<string, Section> sel)
    {
        double W(string k) => SectionStrength.Of(sel[k], i.Fy).A * 7.85e-3;
        double knee = Math.Sqrt(2) * g.K;
        double Frame(string f) => 2 * g.He * W($"{f}_colExt") + (i.NSpans - 1) * g.He * W($"{f}_colInt")
                                  + i.NSpans * 2 * g.Lraf * W($"{f}_raf") + 2 * i.NSpans * knee * W($"{f}_raf");
        double kg = g.NInt * Frame("int") + g.NEnd * Frame("end");
        kg += 2 * (2 * g.He * W("corner") + i.NSpans * 2 * g.Lraf * W("gableRaf") + g.Posts.Sum(p => p.H) * W("post"));
        int purlinLines = 2 * i.NSpans * g.NP;
        int edgeLines = 4 * i.NSpans;
        kg += edgeLines * g.Length * W("purlinE") + (purlinLines - edgeLines) * g.Length * W("purlinI");
        kg += g.NG * (2 * g.Length + 2 * g.B) * W("girt");
        return kg;
    }

    static byte[] Write(DesignInput i, Analysis.Geometry g, IReadOnlyDictionary<string, Section> sel, Dictionary<string, PortalDesign> frames,
        Dictionary<string, JointDesign> joints, SecondaryDesign sd, List<DesignRow> rows, List<string> fails, double kg, int nb)
    {
        double deg = i.Theta;
        var selJ = new JsonObject();
        foreach (var (k, s) in sel)
        {
            if (k.EndsWith("colInt") && i.NSpans == 1 && !sel.ContainsKey(k)) continue;
            selJ[k] = new JsonObject
            {
                ["id"] = s.Id, ["series"] = s.Series, ["kind"] = s.Pair ? "double" : "single", ["D"] = s.D, ["tl"] = s.T,
                ["w"] = Math.Round(SectionStrength.Of(s, i.Fy).A * 7.85e-3 * 1, 6), ["short"] = s.Short,
            };
        }
        var framesJ = new JsonObject();
        foreach (var (kind, pd) in frames)
        {
            var groups = new JsonObject();
            foreach (var gc in pd.Groups)
                groups[gc.Group] = new JsonObject
                {
                    ["u"] = gc.U, ["uPM"] = gc.UPM, ["uMV"] = gc.UMV, ["combo"] = gc.Combo, ["check"] = gc.Check, ["member"] = gc.Member,
                    ["s"] = gc.S, ["Mu"] = gc.Mu, ["Nu"] = gc.Nu, ["Vu"] = gc.Vu, ["Lb"] = gc.Lb, ["Cb"] = gc.Cb,
                    ["phiMn"] = gc.PhiMn, ["phiPn"] = gc.PhiPn, ["phiVn"] = gc.PhiVn,
                };
            var bolts = new JsonObject();
            foreach (var b in joints[kind].Bolts.Values)
                bolts[b.Key] = new JsonObject { ["n"] = b.N, ["fmax"] = b.FMax, ["cap"] = b.Cap, ["u"] = b.U, ["gov"] = b.Gov };
            var jts = new JsonObject();
            foreach (var (k, j) in joints[kind].Joints)
                jts[k] = new JsonObject { ["M"] = j.M, ["V"] = j.V, ["N"] = j.N, ["combo"] = j.Combo };
            framesJ[kind] = new JsonObject
            {
                ["groups"] = groups,
                ["service"] = new JsonObject
                {
                    ["vert"] = pd.Service.Vert, ["vertLim"] = pd.Service.VertLim, ["drift"] = pd.Service.Drift, ["driftLim"] = pd.Service.DriftLim,
                    ["driftCase"] = pd.Service.DriftCase,
                },
                ["bolts"] = bolts, ["joints"] = jts, ["diagram"] = Diagram(pd),
                ["reactions"] = new JsonArray(pd.Model.Cases.Select((lc, k) => (JsonNode)new JsonObject
                {
                    ["name"] = lc.Name,
                    ["R"] = new JsonArray(pd.Model.Bases.Select(bn =>
                    {
                        var (H, V, M) = pd.Results[k].Reactions[bn];
                        return (JsonNode)new JsonObject { ["H"] = H, ["V"] = V, ["M"] = M };
                    }).ToArray()),
                }).ToArray()),
                ["LrRed"] = pd.Model.LrRed, ["Wseis"] = pd.Model.Wseis * 1000,
            };
        }
        var secJ = new JsonObject();
        var gableJ = new JsonObject
        {
            ["posts"] = new JsonArray(g.Posts.Select(p => (JsonNode)new JsonObject { ["x"] = p.X, ["h"] = p.H }).ToArray()),
            ["psp"] = g.Psp,
            ["corner"] = new JsonObject { ["double"] = sel["corner"].Pair },
            ["bracing"] = new JsonObject
            {
                ["nb"] = nb,
                ["roof"] = new JsonObject { ["F"] = sd.RoofRodForce, ["d"] = sd.RoofRod, ["cap"] = SecondaryDesign.RodCap(sd.RoofRod), ["u"] = sd.URoofRods },
                ["wall"] = new JsonObject { ["F"] = sd.WallRodForce, ["d"] = sd.WallRod, ["cap"] = SecondaryDesign.RodCap(sd.WallRod), ["u"] = sd.UWallRods },
            },
        };
        foreach (var c in sd.Checks)
        {
            var o = new JsonObject
            {
                ["u"] = c.U, ["name"] = c.Combo, ["mode"] = c.Mode, ["M"] = c.M, ["P"] = c.P, ["phiMn"] = c.PhiMn, ["phiPn"] = c.PhiPn,
                ["defl"] = c.Defl, ["deflLim"] = c.DeflLim, ["sec"] = c.Section.Id,
            };
            if (c.Key is "post" or "gableRaf") gableJ[c.Key] = o;
            else if (c.Key == "corner") ((JsonObject)gableJ["corner"]!)["col"] = o;
            else secJ[c.Key] = o;
        }
        var worst = rows.MaxBy(r => r.U)!;
        var root = new JsonObject
        {
            ["inp"] = new JsonObject
            {
                ["job"] = i.Job, ["client"] = i.Client, ["site"] = i.Site, ["project"] = i.Project,
                ["nSpans"] = i.NSpans, ["span"] = i.Span, ["length"] = i.Length, ["bay"] = g.Bay, ["eave"] = i.Eave, ["theta"] = deg,
                ["purlinMax"] = i.PurlinMax, ["girtMax"] = i.GirtMax, ["girtFirst"] = i.GirtFirst, ["postMax"] = i.PostMax,
                ["bracedBays"] = nb, ["roofBracePanels"] = i.RoofBracePanels, ["wallTiers"] = i.WallTiers,
                ["roofDead"] = i.RoofDead, ["collateral"] = i.Collateral, ["roofLive"] = i.RoofLive, ["liveReduce"] = i.LiveReduce, ["wallDead"] = i.WallDead,
                ["V"] = i.V, ["exposure"] = i.Exposure, ["enclosure"] = i.Enclosure, ["Kzt"] = i.Kzt, ["Ke"] = i.Ke,
                ["SDS"] = i.SDS, ["R"] = i.R, ["Ie"] = i.Ie, ["Fy"] = i.Fy, ["Fu"] = i.Fu, ["notional"] = i.Notional,
                ["serviceWind"] = i.ServiceWind, ["vertLim"] = i.VertLim, ["driftLim"] = i.DriftLim, ["secDeflLim"] = i.SecDeflLim,
                ["dT"] = i.DT, ["dTg"] = i.DTg, ["pMinWall"] = i.PMinWall, ["pMinRoof"] = i.PMinRoof, ["pMinCC"] = i.PMinCC,
                ["frameKind"] = "double", ["cornerMode"] = sel["corner"].Pair ? "double" : "single", ["knee"] = true,
                ["kneeCol"] = g.K, ["kneeRaf"] = g.K, ["kneeEnds"] = "pinned", ["ridgeChord"] = 0,
                ["boltRows"] = JointDesign.Rows, ["boltCols"] = JointDesign.Cols, ["boltPitch"] = JointDesign.Pitch, ["boltGauge"] = JointDesign.Gauge, ["boltDia"] = JointDesign.BoltDia,
            },
            ["geo"] = new JsonObject
            {
                ["nS"] = g.NSpans, ["span"] = g.Span, ["B"] = g.B, ["he"] = g.He, ["hr"] = g.Hr, ["rise"] = g.Rise, ["theta"] = deg,
                ["Lraf"] = g.Lraf, ["bay"] = g.Bay, ["nP"] = g.NP, ["pSp"] = g.PSp,
                ["girts"] = new JsonArray(g.Girts.Select(x => (JsonNode)x).ToArray()), ["gSp"] = g.GSp, ["hMean"] = g.He, ["K"] = g.K,
            },
            ["wind"] = new JsonObject { ["a"] = g.A, ["qh"] = sd.Qh },
            ["sel"] = selJ,
            ["rows"] = new JsonArray(rows.Select(r => (JsonNode)new JsonObject
            {
                ["grp"] = r.Group, ["name"] = r.Name, ["sec"] = r.Section, ["u"] = r.U, ["combo"] = r.Combo, ["check"] = r.Check,
            }).ToArray()),
            ["worst"] = new JsonObject { ["grp"] = worst.Group, ["name"] = worst.Name, ["u"] = worst.U },
            ["fails"] = new JsonArray(fails.Select(f => (JsonNode)f).ToArray()),
            ["frames"] = framesJ,
            ["ez"] = new JsonObject { ["perEnd"] = g.PerEnd, ["nEnd"] = g.NEnd, ["nInt"] = g.NInt },
            ["gable"] = gableJ,
            ["secondary"] = secJ,
            ["boq"] = new JsonObject { ["kg"] = kg, ["kgm2"] = kg / (g.B * g.Length) },
            ["engine"] = new JsonObject
            {
                ["tool"] = "UQ Builder design engine", ["basis"] = Basis, ["passes"] = fails.Count == 0,
                ["secondOrder"] = i.SecondOrder, ["stiffnessReduction"] = i.StiffnessReduction,
                ["note"] = "Designed by UQ Builder. The engineer of record reviews and signs off the calculation before release.",
            },
        };
        return JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Frame outline with the moment envelope at every element end (kN·m), for the design-results diagram.</summary>
    public static JsonObject Diagram(PortalDesign pd)
    {
        var f = pd.Model.Frame;
        var mn = new double[f.Elements.Count * 2];
        var mx = new double[f.Elements.Count * 2];
        foreach (var c in pd.Combos)
        {
            var r = pd.Solve(c);
            for (int e = 0; e < f.Elements.Count; e++)
            {
                var (_, _, L) = f.Dir(e);
                double mi = r.At(e, 0).M, mj = r.At(e, L).M;
                mn[2 * e] = Math.Min(mn[2 * e], mi); mx[2 * e] = Math.Max(mx[2 * e], mi);
                mn[2 * e + 1] = Math.Min(mn[2 * e + 1], mj); mx[2 * e + 1] = Math.Max(mx[2 * e + 1], mj);
            }
        }
        return new JsonObject
        {
            ["nodes"] = new JsonArray(f.Nodes.Select(n => (JsonNode)new JsonArray(n.X, n.Z)).ToArray()),
            ["els"] = new JsonArray(f.Elements.Select((e, k) => (JsonNode)new JsonObject
            {
                ["i"] = e.I, ["j"] = e.J, ["tag"] = e.Tag,
                ["mMin"] = new JsonArray(mn[2 * k], mn[2 * k + 1]), ["mMax"] = new JsonArray(mx[2 * k], mx[2 * k + 1]),
            }).ToArray()),
        };
    }

    static string F(double x) => x.ToString("0.###", CultureInfo.InvariantCulture);
}
