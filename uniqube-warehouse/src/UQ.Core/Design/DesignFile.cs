using System.Security.Cryptography;
using System.Text.Json;
using UQ.Core.Catalogue;
using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Design;

public sealed record GablePost(double X, double H);

/// <summary>The design tool's JSON output. UQ Builder reads the fields of spec section 3 and ignores the rest.</summary>
public sealed class DesignFile
{
    public required string Path { get; init; }
    public required string Sha256 { get; init; }
    public required string Job { get; init; }
    public required JsonElement Root { get; init; }

    // inp
    public int NSpans { get; private init; }
    public double SpanM { get; private init; }
    public double LengthM { get; private init; }
    public double Theta { get; private init; }
    public double KneeColM { get; private init; }
    public double KneeRafM { get; private init; }
    public double RidgeChord { get; private init; }
    public string KneeEnds { get; private init; } = "";
    public double WindSpeed { get; private init; }
    public string Exposure { get; private init; } = "";

    // geo
    public double BM { get; private init; }
    public double EaveM { get; private init; }
    public double RidgeM { get; private init; }
    public double LrafM { get; private init; }
    public double BayM { get; private init; }
    public int NPurlins { get; private init; }
    public double PurlinSpacingM { get; private init; }
    public IReadOnlyList<double> GirtsM { get; private init; } = [];

    // ez
    public int EndFramesPerEnd { get; private init; }
    public int NEnd { get; private init; }
    public int NInt { get; private init; }

    // gable
    public IReadOnlyList<GablePost> GablePosts { get; private init; } = [];
    public bool CornerDouble { get; private init; }
    public int BracedBays { get; private init; }
    public double RoofRodDia { get; private init; } = 16;
    public double WallRodDia { get; private init; } = 16;
    public int RoofBracePanels { get; private init; } = 2;
    public int WallTiers { get; private init; } = 2;
    /// <summary>Designed by the UQ Builder engine (engine block), with its pass/fail state.</summary>
    public bool IsEngine => Root.TryGetProperty("engine", out _);

    public IReadOnlyDictionary<string, Section> Sel { get; private init; } = new Dictionary<string, Section>();
    public IReadOnlyList<string> Fails { get; private init; } = [];

    /// <summary>Generated from the dimensions by UQ Builder (not designed); the reference design its sections came from.</summary>
    public string? PreliminaryBasis => Root.TryGetProperty("preliminary", out var p) && p.TryGetProperty("basis", out var b) ? b.GetString() : null;
    public bool IsPreliminary => PreliminaryBasis is not null;

    public int FrameLines => (int)Math.Round(LengthM / BayM) + 1;

    public Section Col(string frame) => Sel[$"{frame}_colExt"];
    public Section ColInt(string frame) => Sel[$"{frame}_colInt"];
    public Section Raf(string frame) => Sel[$"{frame}_raf"];

    /// <summary>Job number from the file name: fd_QW-12.json gives QW12.</summary>
    public static string JobFromFileName(string path)
    {
        string n = System.IO.Path.GetFileNameWithoutExtension(path);
        if (n.StartsWith("fd_", StringComparison.OrdinalIgnoreCase)) n = n[3..];
        return new string(n.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    }

    public static DesignFile Load(string path, string? job = null)
    {
        byte[] bytes = File.ReadAllBytes(path);
        return Parse(bytes, path, job);
    }

    public static DesignFile Parse(byte[] bytes, string path, string? job = null)
    {
        string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { AllowTrailingCommas = true });
        var r = doc.RootElement;
        var inp = r.GetProperty("inp");
        var geo = r.GetProperty("geo");
        var ez = r.GetProperty("ez");

        var sel = new Dictionary<string, Section>();
        foreach (var p in r.GetProperty("sel").EnumerateObject())
        {
            var s = p.Value;
            sel[p.Name] = new Section(
                Id: Str(s, "id"), Series: Str(s, "series"), Pair: Str(s, "kind") == "double",
                D: (int)Math.Round(Num(s, "D")), T: Num(s, "tl"), MassPerMetre: Num(s, "w", 0), Label: Str(s, "short", Str(s, "id")));
        }

        var posts = new List<GablePost>();
        bool cornerDouble = false;
        int nb = 1;
        double roofRod = 16, wallRod = 16;
        if (r.TryGetProperty("gable", out var gable))
        {
            if (gable.TryGetProperty("posts", out var ps))
                foreach (var p in ps.EnumerateArray()) posts.Add(new GablePost(Num(p, "x"), Num(p, "h")));
            if (gable.TryGetProperty("corner", out var c) && c.TryGetProperty("double", out var dbl)) cornerDouble = dbl.ValueKind == JsonValueKind.True;
            if (gable.TryGetProperty("bracing", out var b))
            {
                nb = (int)Num(b, "nb", 1);
                if (b.TryGetProperty("roof", out var rr)) roofRod = Num(rr, "d", 16);
                if (b.TryGetProperty("wall", out var wr)) wallRod = Num(wr, "d", 16);
            }
        }
        var fails = new List<string>();
        if (r.TryGetProperty("fails", out var f) && f.ValueKind == JsonValueKind.Array)
            foreach (var x in f.EnumerateArray()) fails.Add(x.ToString());

        return new DesignFile
        {
            Path = path, Sha256 = sha, Job = job ?? JobFromFileName(path), Root = r.Clone(),
            NSpans = (int)Num(inp, "nSpans"), SpanM = Num(inp, "span"), LengthM = Num(inp, "length"),
            Theta = Num(inp, "theta"), KneeColM = Num(inp, "kneeCol"), KneeRafM = Num(inp, "kneeRaf", Num(inp, "kneeCol")),
            RidgeChord = Num(inp, "ridgeChord", 0), KneeEnds = Str(inp, "kneeEnds", "pinned"),
            WindSpeed = Num(inp, "V", 0), Exposure = Str(inp, "exposure", ""),
            BM = Num(geo, "B"), EaveM = Num(geo, "he"), RidgeM = Num(geo, "hr"), LrafM = Num(geo, "Lraf"), BayM = Num(geo, "bay"),
            NPurlins = (int)Num(geo, "nP"), PurlinSpacingM = Num(geo, "pSp"),
            GirtsM = geo.GetProperty("girts").EnumerateArray().Select(x => x.GetDouble()).ToList(),
            EndFramesPerEnd = (int)Num(ez, "perEnd"), NEnd = (int)Num(ez, "nEnd"), NInt = (int)Num(ez, "nInt"),
            GablePosts = posts, CornerDouble = cornerDouble, BracedBays = nb, RoofRodDia = roofRod, WallRodDia = wallRod,
            RoofBracePanels = (int)Num(inp, "roofBracePanels", 2), WallTiers = (int)Num(inp, "wallTiers", 2),
            Sel = sel, Fails = fails,
        };
    }

    static double Num(JsonElement e, string name, double? fallback = null)
    {
        if (e.TryGetProperty(name, out var v))
        {
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            if (v.ValueKind == JsonValueKind.True) return 1;
            if (v.ValueKind == JsonValueKind.False) return 0;
        }
        return fallback ?? throw new InvalidDataException($"design file: '{name}' is missing or not a number");
    }

    static string Str(JsonElement e, string name, string? fallback = null)
    {
        if (e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString()!;
        return fallback ?? throw new InvalidDataException($"design file: '{name}' is missing");
    }

    /// <summary>Minimum knee length (m) for a knee of depth d (spec rule R09).</summary>
    public static double MinKnee(int d) => d >= 350 ? 1.5 : 1.0;

    /// <summary>Import validation of spec section 3. Any fault refuses the file.</summary>
    public List<Fault> Validate()
    {
        var e = new List<Fault>();
        if (Math.Abs(Theta - 10.0) > 1e-9) e.Add(Fault.Error("IMPORT", $"roof slope inp.theta is {Theta}°; v1 supports 10° only"));
        if (Math.Abs(RidgeChord) > 1e-9) e.Add(Fault.Error("IMPORT", "inp.ridgeChord must be 0 (no ridge chord in v1)"));
        if (KneeEnds != "pinned") e.Add(Fault.Error("IMPORT", $"inp.kneeEnds is '{KneeEnds}'; knee struts must be pinned"));
        if (Math.Abs(KneeColM - KneeRafM) > 1e-9) e.Add(Fault.Error("IMPORT", $"inp.kneeCol {KneeColM} and inp.kneeRaf {KneeRafM} must be equal"));
        if (NSpans < 1 || NSpans > 6) e.Add(Fault.Error("IMPORT", $"{NSpans} spans; v1 supports 1 to 6"));
        foreach (var (key, s) in Sel)
        {
            if (!Section.TryParseId(s.Id, out _, out _, out _, out _) || !SectionCatalogue.Contains(s))
                e.Add(Fault.Error("IMPORT", $"section {s.Id} ({key}) is not in the catalogue"));
        }
        foreach (var frame in new[] { "int", "end" })
            foreach (var key in new[] { $"{frame}_colExt", $"{frame}_colInt", $"{frame}_raf" })
            {
                if (!Sel.TryGetValue(key, out var s)) { e.Add(Fault.Error("IMPORT", $"sel.{key} is missing")); continue; }
                if (key.EndsWith("colInt") && NSpans == 1) continue;
                if (!s.Pair) e.Add(Fault.Error("IMPORT", $"sel.{key} {s.Id} must be a back-to-back pair"));
                if (s.D != 300 && s.D != 350) e.Add(Fault.Error("IMPORT", $"sel.{key} {s.Id}: frame pairs must be 300 or 350 deep"));
            }
        foreach (var frame in new[] { "int", "end" })
            if (Sel.TryGetValue($"{frame}_raf", out var raf) && KneeColM + 1e-9 < MinKnee(raf.D))
                e.Add(Fault.Error("R09", $"knee length K {KneeColM:0.0#} m is under the {MinKnee(raf.D):0.0} m minimum for {raf.D} deep knees ({frame} frames)"));
        if (Math.Abs(BM - NSpans * SpanM) > 1e-6) e.Add(Fault.Error("IMPORT", $"geo.B {BM} is not nSpans × span"));
        double bays = LengthM / BayM;
        if (Math.Abs(bays - Math.Round(bays)) > 1e-6) e.Add(Fault.Error("IMPORT", $"length {LengthM} m is not a whole number of {BayM} m bays"));
        int lines = FrameLines;
        if (2 + NEnd + NInt != lines) e.Add(Fault.Error("IMPORT", $"ez: 2 gables + {NEnd} end + {NInt} interior frames ≠ {lines} frame lines"));
        if (Fails.Count > 0) e.Add(Fault.Error("R15", $"design run lists {Fails.Count} failing checks: {string.Join("; ", Fails.Take(3))}"));
        return e;
    }

    /// <summary>R15: member and joint utilisations recorded in the design file must not exceed 1.00.</summary>
    public List<Fault> CheckUtilisation()
    {
        var e = new List<Fault>();
        if (IsPreliminary)
            e.Add(Fault.Error("R15", $"preliminary design: sections taken from reference {PreliminaryBasis}, not designed. " +
                                     "Run the UNIQUBE design tool for this building and use Import design before Release"));
        if (Root.TryGetProperty("rows", out var rows))
            foreach (var row in rows.EnumerateArray())
                if (row.TryGetProperty("u", out var u) && u.ValueKind == JsonValueKind.Number && u.GetDouble() > 1.0 + 1e-9)
                    e.Add(Fault.Error("R15", $"{Str(row, "grp", "")} {Str(row, "name", "")}: utilisation {u.GetDouble():0.000} over 1.00"));
        if (Root.TryGetProperty("frames", out var frames))
            foreach (var fr in frames.EnumerateObject())
                if (fr.Value.TryGetProperty("bolts", out var bolts))
                    foreach (var b in bolts.EnumerateObject())
                        if (b.Value.TryGetProperty("u", out var u) && u.ValueKind == JsonValueKind.Number && u.GetDouble() > 1.0 + 1e-9)
                            e.Add(Fault.Error("R15", $"{fr.Name} frame joint {b.Name}: bolt utilisation {u.GetDouble():0.000} over 1.00"));
        return e;
    }

    public string FrameKindOfLine(int line)
    {
        int n = FrameLines;
        if (line == 1 || line == n) return "gable";
        if (line <= 1 + EndFramesPerEnd || line >= n - EndFramesPerEnd) return "end";
        return "int";
    }
}
