using System.Text.Json;
using UQ.Core.Model;

namespace UQ.Core.Analysis;

/// <summary>Everything the design engine needs: the project form (spec section 3) with the UNIQUBE defaults, and optional section locks.
/// Lengths in m, loads in kN/m², wind speed in m/s.</summary>
public sealed record DesignInput
{
    public string Job { get; init; } = "";
    public string Client { get; init; } = "";
    public string Site { get; init; } = "";
    public string Project { get; init; } = "";
    public int NSpans { get; init; } = 1;
    public double Span { get; init; } = 12;
    public double Length { get; init; } = 60;
    public double Bay { get; init; } = 3;
    public double Eave { get; init; } = 6;
    public double Theta { get; init; } = 10;
    /// <summary>Knee length K along column and rafter; 0 lets the engine choose (the 1.0 m UNIQUBE standard or the depth minimum).</summary>
    public double Knee { get; init; }
    public double PurlinMax { get; init; } = 1.6;
    public double GirtMax { get; init; } = 2.0;
    public double GirtFirst { get; init; } = 0.85;
    public double PostMax { get; init; } = 3.0;
    public int BracedBays { get; init; } = 0;
    public int RoofBracePanels { get; init; } = 2;
    public int WallTiers { get; init; } = 2;
    public double RoofDead { get; init; } = 0.23;
    public double Collateral { get; init; } = 0.15;
    public double RoofLive { get; init; } = 0.96;
    public bool LiveReduce { get; init; } = true;
    public double WallDead { get; init; } = 0.10;
    public double V { get; init; } = 45;
    public string Exposure { get; init; } = "C";
    public string Enclosure { get; init; } = "enclosed";
    public double Kzt { get; init; } = 1;
    public double Ke { get; init; } = 1;
    public double SDS { get; init; } = 0.25;
    public double R { get; init; } = 3;
    public double Ie { get; init; } = 1;
    public double Fy { get; init; } = 400;
    public double Fu { get; init; } = 540;
    public double Notional { get; init; } = 1.0 / 240;
    public double ServiceWind { get; init; } = 0.42;
    public double VertLim { get; init; } = 180;
    public double DriftLim { get; init; } = 100;
    public double SecDeflLim { get; init; } = 150;
    public double DT { get; init; } = 25;
    public double DTg { get; init; } = 10;
    public double PMinWall { get; init; } = 1;
    public double PMinRoof { get; init; } = 1;
    public double PMinCC { get; init; } = 1;
    public double ConnAllow { get; init; } = 8;
    /// <summary>Strength combinations are solved second-order on the reduced stiffness of the design tool (0.8 × 0.8 on EA and EI).</summary>
    public bool SecondOrder { get; init; } = true;
    public double StiffnessReduction { get; init; } = 0.64;
    public string Corrosivity { get; init; } = "C3";
    public string CoilCoating { get; init; } = "Z275";
    public string Anchor { get; init; } = "cast-in";

    /// <summary>Section locks per group (int_colExt, int_colInt, int_raf, end_…, purlinI, purlinE, girt, post, gableRaf, corner); missing = the engine sizes it.</summary>
    public IReadOnlyDictionary<string, string> Locks { get; init; } = new Dictionary<string, string>();

    public double B => NSpans * Span;

    /// <summary>The engine input of a design tool file (inp and sel); used to reproduce the developer pack designs.</summary>
    public static DesignInput FromDesignFile(JsonElement r, string job, bool lockSections)
    {
        var i = r.GetProperty("inp");
        double N(string k, double d) => i.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : d;
        string S(string k, string d) => i.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : d;
        var locks = new Dictionary<string, string>();
        if (lockSections)
            foreach (var p in r.GetProperty("sel").EnumerateObject()) locks[p.Name] = p.Value.GetProperty("id").GetString()!;
        return new DesignInput
        {
            Job = job, NSpans = (int)N("nSpans", 1), Span = N("span", 12), Length = N("length", 60), Bay = N("bay", 3), Eave = N("eave", 6),
            Theta = N("theta", 10), Knee = N("kneeCol", 0), PurlinMax = N("purlinMax", 1.6), GirtMax = N("girtMax", 2), GirtFirst = N("girtFirst", 0.85),
            PostMax = N("postMax", 3), BracedBays = (int)N("bracedBays", 0), RoofBracePanels = (int)N("roofBracePanels", 2), WallTiers = (int)N("wallTiers", 2),
            RoofDead = N("roofDead", 0.23), Collateral = N("collateral", 0.15), RoofLive = N("roofLive", 0.96),
            LiveReduce = !i.TryGetProperty("liveReduce", out var lr) || lr.ValueKind != JsonValueKind.False,
            WallDead = N("wallDead", 0.1), V = N("V", 45), Exposure = S("exposure", "C"), Enclosure = S("enclosure", "enclosed"),
            Kzt = N("Kzt", 1), Ke = N("Ke", 1), SDS = N("SDS", 0.25), R = N("R", 3), Ie = N("Ie", 1), Fy = N("Fy", 400), Fu = N("Fu", 540),
            Notional = N("notional", 1.0 / 240), ServiceWind = N("serviceWind", 0.42), VertLim = N("vertLim", 180), DriftLim = N("driftLim", 100),
            SecDeflLim = N("secDeflLim", 150), DT = N("dT", 25), DTg = N("dTg", 10), PMinWall = N("pMinWall", 1), PMinRoof = N("pMinRoof", 1),
            PMinCC = N("pMinCC", 1), ConnAllow = N("connAllow", 8), Locks = locks,
        };
    }

    public static Section SectionOf(string id)
    {
        if (!Section.TryParseId(id, out bool pair, out string series, out int d, out double t)) throw new InvalidDataException("bad section id " + id);
        var c = Catalogue.SectionCatalogue.Find(series, d, t) ?? throw new InvalidDataException(id + " is not in the section catalogue");
        return new Section(id, series, pair, d, t, c.MassPerMetre * (pair ? 2 : 1), "");
    }
}
