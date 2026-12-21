using UQ.Core.Building;
using UQ.Core.Frames;
using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Export;

/// <summary>Batches, quantities and the connection list of a building.</summary>
public static class Production
{
    public sealed record QuantityRow(string Item, string Mark, int N, double Unit, double Kg, int Bolts);

    public static string BatchName(string kind) => kind == "int" ? "B01" : "B02";
    public static string BatchTitle(string kind) => kind == "int" ? "interior_frames" : "end_frames";

    /// <summary>The production batch of one frame kind: every member type in both hands, qty per channel for the whole job.</summary>
    public static CncFile.Batch FrameBatch(BuildingModel b, string kind, string created)
    {
        var fs = b.Frames[kind];
        int frames = b.FrameCount(kind);
        var parts = SigmaRules.Hands(fs.Members.Select(m => m.ToPart()).Select(p => p.With()));
        var qty = new Dictionary<string, int>();
        foreach (var m in fs.Members)
        {
            int q = FrameBuilder.CountPerFrame(FrameBuilder.Suffix(m), b.Design.NSpans) * frames;
            qty[m.Mark + "L"] = q;
            qty[m.Mark + "R"] = q;
        }
        return new CncFile.Batch(b.Design.Job, BatchName(kind), created, parts, qty);
    }

    public static IEnumerable<string> FrameKinds(BuildingModel b) =>
        new[] { "int", "end" }.Where(k => b.FrameCount(k) > 0);

    static string KindOf(BuildingModel b, int line) => b.Design.FrameKindOfLine(line);

    /// <summary>Connection parts by item, in the form of golden/expected_connection_quantities.json (frame and gable items).</summary>
    public static List<QuantityRow> ConnectionQuantities(BuildingModel b)
    {
        var rows = new List<QuantityRow>();
        var pk1 = b.Catalogue.Find("PK-1");
        foreach (var kind in FrameKinds(b))
        {
            var js = b.Joints.Where(j => KindOf(b, j.FrameLine) == kind).ToList();
            void Item(string item, Func<JointInstance, bool> pick)
            {
                foreach (var g in js.Where(pick).GroupBy(j => j.Mark))
                {
                    var f = g.First();
                    double unit = f.Mass > 0 ? f.Mass : f.Plates.Sum(p => b.Catalogue.Find(p)?.Mass ?? 0);
                    rows.Add(new QuantityRow($"{kind} {item}", g.Key, g.Count(), unit, unit * g.Count(), f.Bolts * g.Count()));
                }
            }
            Item("eave plates", j => j.Code == "C-03");
            Item("knee plates at columns", j => j.Code == "C-06");
            Item("knee plates at rafters", j => j.Code == "C-07");
            Item("apex plates", j => j.Code == "C-04");
            Item("valley plates", j => j.Code == "C-05");
            Item("valley knee plates", j => j.Code == "C-08");
            var colRole = b.Members.ToDictionary(m => m.UqId, m => m.Role);
            Item("bases, exterior columns", j => j.Kind == "base" && colRole[j.Members[0]] == "COL_EXT");
            Item("bases, valley columns", j => j.Kind == "base" && colRole[j.Members[0]] == "COL_INT");
            int st = b.Members.Where(m => m.Type is not null && KindOf(b, m.FrameLine) == kind).Sum(m => m.Type!.Stitches.Count);
            if (st > 0 && pk1 is not null) rows.Add(new QuantityRow($"{kind} stitch packers", "PK-1", st, pk1.Mass, pk1.Mass * st, pk1.Holes.Count * st));
        }
        var gj = b.Joints.Where(j => KindOf(b, j.FrameLine) == "gable").ToList();
        foreach (var (item, code) in new[] { ("gable corner column bases", "C-19"), ("gable post bases GB-1", "C-17"), ("gable post top cleats GT-1", "C-18") })
            foreach (var g in gj.Where(j => j.Code == code).GroupBy(j => j.Mark))
            {
                double unit = g.First().Mass > 0 ? g.First().Mass : g.First().Plates.Sum(p => b.Catalogue.Find(p)?.Mass ?? 0);
                rows.Add(new QuantityRow(item, g.Key, g.Count(), unit, unit * g.Count(), g.First().Bolts * g.Count()));
            }
        return rows;
    }

    /// <summary>The design tool's stitch-packer estimate: round(total work-point length of the frame members / 600) per frame.
    /// The golden quantities use it; the stitches actually punched (toolkit rule, golden CSV) are fewer.</summary>
    public static int StitchEstimate(BuildingModel b, string kind)
    {
        var d = b.Design;
        var fs = b.Frames[kind];
        double he = d.EaveM * 1000.0, lraf = d.LrafM * 1000.0;
        double knee = 2 * fs.K * Math.Sin((Math.PI / 2 + fs.Theta) / 2);
        double total = (d.NSpans + 1) * he + 2 * d.NSpans * lraf + 2 * d.NSpans * knee;
        return (int)Math.Round(total / SigmaRules.StitchMax, MidpointRounding.ToEven) * b.FrameCount(kind);
    }

    /// <summary>Plates to order: catalogue plate mark and count over all joints.</summary>
    public static List<(string Mark, int Qty, double Mass)> PlateOrder(BuildingModel b)
    {
        var count = new Dictionary<string, int>();
        foreach (var j in b.Joints)
            foreach (var p in j.Plates) count[p] = count.GetValueOrDefault(p) + 1;
        var pk1 = b.Members.Where(m => m.Type is not null).Sum(m => m.Type!.Stitches.Count);
        if (pk1 > 0) count["PK-1"] = count.GetValueOrDefault("PK-1") + pk1;
        return count.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (kv.Key, kv.Value, b.Catalogue.Find(kv.Key)?.Mass ?? 0)).ToList();
    }
}
