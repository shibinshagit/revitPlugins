using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using UQ.Core.Catalogue;
using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Design;

/// <summary>The project-form fields of spec section 3 that decide the building.</summary>
public sealed record BuildingInput(string Job, int NSpans, double SpanM, double LengthM, double BayM, double EaveM,
    double WindSpeed = 45, string Exposure = "C");

/// <summary>Writes a preliminary design file from the building dimensions alone, without the design tool.
/// Geometry follows the design tool's rules exactly (purlins, girts, gable posts, end zones); sections, knee length and
/// bracing come from the closest reference design. A preliminary design is for modelling, quantities and quotes:
/// it cannot be released (R15) until the design tool has designed the building.</summary>
public static class Preliminary
{
    const double Theta = 10.0, PurlinMax = 1.6, GirtMax = 2.0, GirtFirst = 0.85, GirtTopBelowEave = 0.3, PostMax = 3.0;

    /// <summary>A reference design of the developer pack: its dimensions and the sections the design tool chose.</summary>
    public sealed record Reference(string Name, int NSpans, double SpanM, double LengthM, double BayM, double EaveM, double WindSpeed, string Exposure,
        double KneeM, int BracedBays, IReadOnlyDictionary<string, string> Sections);

    static Dictionary<string, string> S(string colExt, string colInt, string raf, string post, string gableRaf, string corner,
        string purlinI = "SS220x1.5", string purlinE = "SS220x1.5", string girt = "SS220x1.5") => new()
    {
        ["int_colExt"] = colExt, ["int_colInt"] = colInt, ["int_raf"] = raf,
        ["end_colExt"] = colExt, ["end_colInt"] = colInt, ["end_raf"] = raf,
        ["post"] = post, ["gableRaf"] = gableRaf, ["corner"] = corner,
        ["purlinI"] = purlinI, ["purlinE"] = purlinE, ["girt"] = girt,
    };

    public static readonly IReadOnlyList<Reference> References =
    [
        new("QW-12", 1, 12, 60, 3.0, 6, 45, "C", 1.0, 1, S("DS300x3.0", "DS300x3.0", "DS300x2.5", "SS300x2.0", "SS220x1.5", "SS300x1.5")),
        new("QW-15", 1, 15, 60, 2.0, 7, 45, "C", 1.5, 2, S("DS350x3.0", "DS350x3.0", "DS300x2.5", "SS350x2.0", "SS220x1.5", "SS220x2.0")),
        new("QW-24", 2, 12, 66, 2.75, 8, 45, "C", 1.0, 2, S("DS300x3.0", "DS350x3.0", "DS300x3.0", "SS350x2.5", "SS220x2.0", "SS250x2.5")),
        new("QW-30", 2, 15, 60, 2.0, 8, 45, "C", 1.5, 2, S("DS350x2.5", "DS300x2.0", "DS350x2.5", "SS350x2.5", "SS220x2.5", "SS300x2.5")),
        new("QW-42", 3, 14, 82.5, 2.75, 8, 45, "C", 1.5, 2, S("DS300x3.0", "DS300x2.5", "DS350x2.5", "SS300x2.5", "SS220x3.0", "SS300x3.0", purlinE: "SS300x1.5")),
        new("QW-56", 4, 14, 85, 2.5, 9, 45, "C", 1.0, 2, S("DS300x3.0", "DS350x3.0", "DS300x3.0", "SS350x3.0", "DS300x3.0", "DS300x2.5", purlinE: "SS220x2.0")),
        new("RC-100D", 5, 20, 100, 1.8, 10, 50, "D", 2.5, 8, S("DS350x3.0", "DS350x2.5", "DS350x2.5", "DS350x2.5", "DH300x3.5", "SH350x4.0")),
    ];

    /// <summary>Input faults; any fault stops the generation. Ranges are the v1 scope of spec section 1.</summary>
    public static List<string> Validate(BuildingInput i)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(i.Job) || !i.Job.All(char.IsLetterOrDigit)) e.Add("Job number: letters and digits only, e.g. QW60");
        if (i.NSpans is < 1 or > 6) e.Add("Spans: 1 to 6");
        if (i.SpanM is < 12 or > 24) e.Add("Span width: 12 to 24 m");
        if (i.EaveM is < 6 or > 10) e.Add("Eave height: 6 to 10 m");
        if (i.BayM is < 1.5 or > 3.0) e.Add("Bay spacing: 1.5 to 3.0 m");
        if (i.LengthM < 3 * i.BayM) e.Add("Length: at least 3 bays");
        else
        {
            double bays = i.LengthM / i.BayM;
            if (Math.Abs(bays - Math.Round(bays)) > 1e-6)
            {
                int n = (int)Math.Round(bays);
                e.Add($"Length {F(i.LengthM)} m is not a whole number of {F(i.BayM)} m bays; use {F(n * i.BayM)} m ({n} bays)" +
                      (Math.Abs(n * i.BayM - i.LengthM) > 1e-6 && n > 0 ? $" or set the bay to {F(i.LengthM / n)} m" : ""));
            }
        }
        if (i.WindSpeed is < 25 or > 75) e.Add("Wind speed: 25 to 75 m/s");
        if (i.Exposure is not ("B" or "C" or "D")) e.Add("Exposure: B, C or D");
        return e;
    }

    /// <summary>The reference whose sections are used: the closest one that is at least as wide, high, windy and widely
    /// spaced as the input (so its sections should be on the safe side); the closest overall when none covers it.</summary>
    public static (Reference reference, bool covers) Pick(BuildingInput i)
    {
        double Dist(Reference r) => Math.Abs(r.SpanM - i.SpanM) / 3 + Math.Abs(r.EaveM - i.EaveM) + Math.Abs(r.NSpans - i.NSpans) * 0.5
                                    + Math.Abs(r.BayM - i.BayM) / 0.5 + Math.Abs(r.WindSpeed - i.WindSpeed) / 5;
        int Exp(string x) => x switch { "B" => 0, "C" => 1, _ => 2 };
        var covering = References.Where(r => r.SpanM >= i.SpanM - 1e-9 && r.EaveM >= i.EaveM - 1e-9 && r.BayM >= i.BayM - 1e-9
                                             && r.WindSpeed >= i.WindSpeed - 1e-9 && Exp(r.Exposure) >= Exp(i.Exposure)).ToList();
        return covering.Count > 0 ? (covering.MinBy(Dist)!, true) : (References.MinBy(Dist)!, false);
    }

    public sealed record Result(byte[] Json, DesignFile Design, Reference Reference, bool Covers, IReadOnlyList<string> Notes);

    public static Result Generate(BuildingInput i)
    {
        var faults = Validate(i);
        if (faults.Count > 0) throw new ArgumentException(string.Join("; ", faults));
        var (r, covers) = Pick(i);
        var notes = new List<string>
        {
            $"Sections from reference design {r.Name} ({r.NSpans} × {F(r.SpanM)} m, eave {F(r.EaveM)} m, bay {F(r.BayM)} m, {F(r.WindSpeed)} m/s {r.Exposure}).",
        };
        if (!covers) notes.Add("The building is larger, higher or windier than every reference design: the sections are a rough guess and are likely to change.");

        double th = Py.Radians(Theta), tan = Math.Tan(th);
        double B = i.NSpans * i.SpanM, rise = i.SpanM / 2 * tan, lraf = i.SpanM / 2 / Math.Cos(th);
        int nP = (int)Math.Ceiling(lraf / PurlinMax - 1e-9) + 1;
        double top = i.EaveM - GirtTopBelowEave;
        int nG = (int)Math.Ceiling((top - GirtFirst) / GirtMax - 1e-9) + 1;
        double gSp = (top - GirtFirst) / (nG - 1);
        var girts = Enumerable.Range(0, nG).Select(k => GirtFirst + k * gSp).ToList();

        double least = Math.Min(B, i.LengthM);
        double a = Math.Max(Math.Max(Math.Min(0.1 * least, 0.4 * i.EaveM), 0.04 * least), 0.9);
        int perEnd = Math.Max(1, (int)Math.Ceiling(2 * a / i.BayM - 0.5 - 1e-9));
        int lines = (int)Math.Round(i.LengthM / i.BayM) + 1;
        int nEnd = 2 * perEnd, nInt = lines - 2 - nEnd;
        if (nInt < 0) { perEnd = (lines - 2) / 2; nEnd = 2 * perEnd; nInt = lines - 2 - nEnd; notes.Add("Short building: every frame is an end-zone frame."); }

        int m = (int)Math.Ceiling(i.SpanM / PostMax - 1e-9);
        double psp = i.SpanM / m;
        var posts = new JsonArray();
        for (int s = 0; s < i.NSpans; s++)
            for (int k = 1; k < m; k++)
            {
                double x = k * psp;
                posts.Add(new JsonObject { ["x"] = s * i.SpanM + x, ["h"] = i.EaveM + Math.Min(x, i.SpanM - x) * tan });
            }
        for (int c = 1; c < i.NSpans; c++) posts.Add(new JsonObject { ["x"] = c * i.SpanM, ["h"] = i.EaveM });

        var sel = new JsonObject();
        foreach (var (key, id) in r.Sections) sel[key] = SectionJson(id);
        int rafD = SectionOf(r.Sections["int_raf"]).D;
        double knee = Math.Max(r.KneeM, DesignFile.MinKnee(rafD));

        var root = new JsonObject
        {
            ["inp"] = new JsonObject
            {
                ["nSpans"] = i.NSpans, ["span"] = i.SpanM, ["length"] = i.LengthM, ["bay"] = i.BayM, ["eave"] = i.EaveM, ["theta"] = Theta,
                ["purlinMax"] = PurlinMax, ["girtMax"] = GirtMax, ["girtFirst"] = GirtFirst, ["postMax"] = PostMax,
                ["bracedBays"] = r.BracedBays, ["V"] = i.WindSpeed, ["exposure"] = i.Exposure,
                ["frameKind"] = "double", ["cornerMode"] = "double", ["knee"] = true, ["kneeCol"] = knee, ["kneeRaf"] = knee,
                ["kneeEnds"] = "pinned", ["ridgeChord"] = 0,
            },
            ["geo"] = new JsonObject
            {
                ["nS"] = i.NSpans, ["span"] = i.SpanM, ["B"] = B, ["he"] = i.EaveM, ["hr"] = i.EaveM + rise, ["rise"] = rise, ["theta"] = Theta,
                ["Lraf"] = lraf, ["bay"] = i.BayM, ["nP"] = nP, ["pSp"] = lraf / (nP - 1),
                ["girts"] = new JsonArray(girts.Select(g => (JsonNode)g).ToArray()), ["gSp"] = gSp, ["hMean"] = i.EaveM,
            },
            ["wind"] = new JsonObject { ["a"] = a },
            ["sel"] = sel,
            ["fails"] = new JsonArray(),
            ["ez"] = new JsonObject { ["perEnd"] = perEnd, ["nEnd"] = nEnd, ["nInt"] = nInt },
            ["gable"] = new JsonObject
            {
                ["posts"] = posts, ["psp"] = psp,
                ["corner"] = new JsonObject { ["double"] = true },
                ["bracing"] = new JsonObject { ["nb"] = r.BracedBays },
            },
            ["preliminary"] = new JsonObject
            {
                ["basis"] = r.Name, ["covers"] = covers,
                ["note"] = "Generated by UQ Builder from the building dimensions. Not designed: run the UNIQUBE design tool and import its design file before release.",
            },
        };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
        var d = DesignFile.Parse(json, $"generated:{i.Job}", i.Job);
        var bad = d.Validate();
        if (bad.Count > 0) throw new InvalidOperationException("generated design fails validation: " + string.Join("; ", bad.Select(f => f.Message)));
        return new Result(json, d, r, covers, notes);
    }

    static Section SectionOf(string id)
    {
        if (!Section.TryParseId(id, out bool pair, out string series, out int d, out double t)) throw new InvalidDataException("bad section id " + id);
        var c = SectionCatalogue.Find(series, d, t) ?? throw new InvalidDataException(id + " is not in the section catalogue");
        return new Section(id, series, pair, d, t, c.MassPerMetre * (pair ? 2 : 1), "");
    }

    static JsonObject SectionJson(string id)
    {
        var s = SectionOf(id);
        return new JsonObject
        {
            ["id"] = id, ["series"] = s.Series, ["kind"] = s.Pair ? "double" : "single", ["D"] = s.D, ["tl"] = s.T,
            ["w"] = Math.Round(s.MassPerMetre, 6), ["short"] = s.Short,
        };
    }

    static string F(double x) => x.ToString("0.###", CultureInfo.InvariantCulture);
}
