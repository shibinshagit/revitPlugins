using System.Globalization;
using System.Text.Json;
using UQ.Core.Building;

namespace UQ.Core.Export;

/// <summary>What the building comes to: area, steel, bolts and holes, from the same model as the production files.</summary>
public sealed record BuildingSummary(double B, double L, double Area, double MemberKg, double PlateKg, double RodKg, int Bolts, int Holes, int Pieces)
{
    public double SteelKg => MemberKg + PlateKg + RodKg;
    public double KgPerM2 => Area > 0 ? SteelKg / Area : 0;
}

public sealed record BomRow(string Group, string Item, string Mark, string Spec, int Qty, double Length, double UnitKg)
{
    public double TotalKg => UnitKg * Qty;
}

public sealed record ErectionStep(int Seq, string Title, string Detail, IReadOnlyList<int> FrameLines, IReadOnlyList<string> Bundles);

/// <summary>Site hand-over: bill of materials, erection order (the braced bays first, so the building is stable from the first pair of frames)
/// and the export for UNIQUBE OS, which tracks the project from release to erection.</summary>
public static class Site
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const double RodKgPerMm3 = 7.85e-6;

    public static double RodKg(RodInstance r) => Math.PI * r.Dia * r.Dia / 4 * r.Length * RodKgPerMm3;

    public static BuildingSummary Summary(BuildingModel b)
    {
        var d = b.Design;
        double L = (d.FrameLines - 1) * d.BayM;
        double members = b.Members.Sum(m => m.Section.MassPerMetre * m.Length / 1000);
        double plates = Production.PlateOrder(b).Sum(p => p.Qty * p.Mass);
        double rods = b.Rods.Sum(RodKg);
        int bolts = Production.ConnectionQuantities(b).Sum(r => r.Bolts);
        int holes = 0, pieces = 0;
        foreach (var kind in Production.FrameKinds(b))
        {
            var batch = Production.FrameBatch(b, kind, "");
            foreach (var p in batch.Parts) { holes += p.Holes.Count * batch.Qty[p.Mark]; pieces += batch.Qty[p.Mark]; }
        }
        return new BuildingSummary(d.BM, L, d.BM * L, members, plates, rods, bolts, holes, pieces);
    }

    public static List<BomRow> Bom(BuildingModel b)
    {
        var rows = new List<BomRow>();
        foreach (var g in b.Members.GroupBy(m => (m.Group, m.Mark, m.Section.Id, Math.Round(m.Length))).OrderBy(g => g.Key.Group).ThenBy(g => g.Key.Mark, StringComparer.Ordinal))
        {
            var m = g.First();
            int hands = m.Type is not null && m.Section.Pair ? 2 : 1;
            rows.Add(new(g.Key.Group, m.Role, g.Key.Mark, m.Section.Short, g.Count() * hands, m.Length, m.Section.MassPerMetre * m.Length / 1000 / hands));
        }
        foreach (var (mark, qty, mass) in Production.PlateOrder(b))
            rows.Add(new("Plates", "plate", mark, b.Catalogue.Find(mark)?.Grade ?? "S355JR", qty, 0, mass));
        int bolts = Production.ConnectionQuantities(b).Sum(r => r.Bolts);
        if (bolts > 0) rows.Add(new("Fixings", "bolt set", "M16x45", "8.8 HDG + 2 washers", bolts + (int)Math.Ceiling(bolts * 0.03), 45, 0.11));
        foreach (var g in b.Rods.GroupBy(r => (r.Kind, r.Dia, Math.Round(r.Length / 10) * 10)))
        {
            var r = g.First();
            rows.Add(new("Bracing", r.Kind == "ROOF" ? "roof rod" : "wall rod", $"{r.Mark}{r.Dia:0}", $"M{r.Dia:0} rod + 2 brackets", g.Count(), g.Key.Item3, RodKg(r)));
        }
        return rows;
    }

    /// <summary>Erection order: bases, the braced bays (frames, purlins, girts and rods plumbed and tensioned), then frame by frame outwards, gables last.</summary>
    public static List<ErectionStep> Erection(BuildingModel b)
    {
        var d = b.Design;
        int n = d.FrameLines;
        var steps = new List<ErectionStep>();
        int seq = 0;
        steps.Add(new(++seq, "Bases and anchors", $"Check anchor positions on all {n} frame lines against grid 1–{n}; set and level base plates.",
            Enumerable.Range(1, n).ToList(), []));
        var braced = b.BracedBays.Count > 0 ? b.BracedBays : [0];
        var done = new SortedSet<int>();
        foreach (int bay in braced)
        {
            int a = bay + 1, c = bay + 2;
            var lines = new[] { a, c }.Where(l => !done.Contains(l)).ToList();
            foreach (var l in lines) done.Add(l);
            var bundles = lines.Select(l => Batch(d.FrameKindOfLine(l))).Distinct().Append("B04").Append("B05").Append("RODS").ToList();
            steps.Add(new(++seq, $"Braced bay {a}–{c}",
                $"Erect frames {string.Join(" and ", lines)}, fix purlins and girts in the bay, fit the X-bracing rods and plumb and tension before moving on.",
                lines, bundles));
        }
        // outwards from the braced bays towards each gable
        var rest = Enumerable.Range(2, Math.Max(0, n - 2)).Where(l => !done.Contains(l)).ToList();
        foreach (var l in rest.OrderBy(l => Math.Abs(l - NearestBraced(l, braced))).ThenBy(l => l))
            steps.Add(new(++seq, $"Frame {l}", $"{Kind(d.FrameKindOfLine(l))} frame; bolt to the previous frame with purlins and girts.", [l], [Batch(d.FrameKindOfLine(l)), "B04", "B05"]));
        steps.Add(new(++seq, "Gables", $"Gable frames on lines 1 and {n}: corner columns, posts and gable rafters, end-wall girts.", [1, n], ["B03", "B05"]));
        steps.Add(new(++seq, "Final tightening", "Tighten every M16 8.8 bolt to the snug-tight condition, check plumb, record UQ_Status = ERECTED.", [], []));
        return steps;
    }

    static int NearestBraced(int line, IReadOnlyList<int> bays) => bays.Select(b => line <= b + 1 ? b + 1 : b + 2).MinBy(x => Math.Abs(x - line));
    static string Batch(string kind) => kind switch { "int" => "B01", "end" => "B02", _ => "B03" };
    static string Kind(string kind) => kind switch { "int" => "Interior", "end" => "End-zone", _ => "Gable" };

    /// <summary>The UNIQUBE OS hand-off: job, summary, members with status, BOM and erection order (one JSON file per release).</summary>
    public static byte[] OsExport(BuildingModel b, string release, DateTime now)
    {
        var d = b.Design;
        var s = Summary(b);
        string Str(string key) => d.Root.TryGetProperty("inp", out var i) && i.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var o = new Dictionary<string, object?>
        {
            ["format"] = "uniqube-os/warehouse-1",
            ["job"] = d.Job, ["release"] = release, ["date"] = now.ToString("yyyy-MM-dd'T'HH:mm:ss", Inv),
            ["project"] = Str("project"), ["client"] = Str("client"), ["site"] = Str("site"),
            ["design"] = new { file = Path.GetFileName(d.Path), sha256 = d.Sha256, engine = d.IsEngine },
            ["summary"] = new
            {
                widthM = s.B, lengthM = s.L, areaM2 = Math.Round(s.Area, 1), steelKg = Math.Round(s.SteelKg, 1), kgPerM2 = Math.Round(s.KgPerM2, 2),
                bolts = s.Bolts, holes = s.Holes, holesByHand = 0, pieces = s.Pieces, frameLines = d.FrameLines, spans = d.NSpans, spanM = d.SpanM, eaveM = d.EaveM,
            },
            ["members"] = b.Members.Select(m => new
            {
                uqId = m.UqId, mark = m.Mark, role = m.Role, section = m.Section.Id, frameLine = m.FrameLine, lengthMm = m.Length, batch = m.Batch,
                status = "RELEASED",
            }),
            ["rods"] = b.Rods.Select(r => new { uqId = r.UqId, kind = r.Kind, dia = r.Dia, lengthMm = Math.Round(r.Length, 1), bay = r.Bay + 1, status = "RELEASED" }),
            ["bom"] = Bom(b).Select(r => new { group = r.Group, item = r.Item, mark = r.Mark, spec = r.Spec, qty = r.Qty, lengthMm = r.Length, unitKg = Math.Round(r.UnitKg, 3), totalKg = Math.Round(r.TotalKg, 1) }),
            ["erection"] = Erection(b).Select(e => new { seq = e.Seq, title = e.Title, detail = e.Detail, frameLines = e.FrameLines, bundles = e.Bundles }),
        };
        return JsonSerializer.SerializeToUtf8Bytes(o, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BomCsv(BuildingModel b)
    {
        var sb = new System.Text.StringBuilder("group,item,mark,spec,qty,length_mm,unit_kg,total_kg\r\n");
        foreach (var r in Bom(b))
            sb.Append(Inv, $"{r.Group},{r.Item},{r.Mark},\"{r.Spec}\",{r.Qty},{r.Length:0.0},{r.UnitKg:0.000},{r.TotalKg:0.0}\r\n");
        return sb.ToString();
    }

    public static string ErectionCsv(BuildingModel b)
    {
        var sb = new System.Text.StringBuilder("seq,step,frame_lines,bundles,detail\r\n");
        foreach (var e in Erection(b))
            sb.Append(Inv, $"{e.Seq},\"{e.Title}\",\"{string.Join(" ", e.FrameLines)}\",\"{string.Join(" ", e.Bundles)}\",\"{e.Detail.Replace("\"", "'")}\"\r\n");
        return sb.ToString();
    }
}
