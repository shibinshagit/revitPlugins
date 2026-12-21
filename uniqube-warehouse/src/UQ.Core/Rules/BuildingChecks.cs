using UQ.Core.Building;
using UQ.Core.Design;
using UQ.Core.Export;
using UQ.Core.Geometry;
using UQ.Core.Model;

namespace UQ.Core.Rules;

/// <summary>The rule checks of spec section 9 that need no Revit (R01 to R13, R15, R17, R19).
/// R14, R16 and R18 are model checks done by the add-in.</summary>
public static class BuildingChecks
{
    public const double PlateClear = 10.0;

    public static List<Fault> Run(BuildingModel b, bool export = false)
    {
        var e = new List<Fault>();
        var d = b.Design;

        // R01: every frame member end is closed by a catalogue joint
        var refs = b.Joints.SelectMany(j => j.Members).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        foreach (var m in b.Members.Where(m => m.Group == "Frames"))
            if (refs.GetValueOrDefault(m.UqId) < 2) e.Add(Fault.Error("R01", $"{m.UqId}: member end without a joint", m.UqId));

        // R02-R07, R19 per piece, R08 stitches, R13 hands
        foreach (var kind in Production.FrameKinds(b))
        {
            var batch = Production.FrameBatch(b, kind, "");
            foreach (var p in batch.Parts)
            {
                e.AddRange(SigmaRules.CheckPart(p, export));
                if (p.Mark.EndsWith('L')) e.AddRange(SigmaRules.CheckStitchSpacing(p));
                if (p.Length < SigmaRules.ShortWarn && p.Mark.EndsWith('L'))
                    e.Add(Fault.Warning("R17", $"{p.Mark[..^1]}: member {Py.Fmt(p.Length, 1)} mm is shorter than 900 mm (handling)", p.Mark[..^1]));
            }
            e.AddRange(CncFile.CheckHands(batch.Parts));
        }

        // R09: knee length K for the knee depth
        foreach (var fs in b.Frames.Values)
            if (fs.K / 1000.0 + 1e-9 < DesignFile.MinKnee(fs.Rafter.D))
                e.Add(Fault.Error("R09", $"{fs.Kind} frames: K {fs.K / 1000.0:0.0#} m under {DesignFile.MinKnee(fs.Rafter.D):0.0} m for {fs.Rafter.D} deep knees"));

        // R10: holes through a member at a knee point are G1 only
        foreach (var fs in b.Frames.Values)
            foreach (var m in fs.Members)
                foreach (var h in m.Holes.Where(h => h.Source is "KNEE-A" or "KNEE-B" && !h.Gauge.StartsWith("G1")))
                    e.Add(Fault.Error("R10", $"{m.Mark}: knee-point hole on {h.Gauge}", m.Mark));

        // R12: plate marks from the catalogue only
        foreach (var j in b.Joints)
            foreach (var p in j.Plates)
                if (!b.Catalogue.Contains(p)) e.Add(Fault.Error("R12", $"{j.UqId}: plate {p} is not in the catalogue", j.UqId));

        e.AddRange(PlateClash(b));
        e.AddRange(d.CheckUtilisation());

        // R19 lines moved to clear G2 holes are listed (info)
        foreach (var fs in b.Frames.Values)
        {
            var c1 = fs["C1"];
            for (int i = 0; i < Math.Min(fs.GirtZ.Count, d.GirtsM.Count); i++)
                if (Math.Abs(fs.GirtZ[i] - d.GirtsM[i] * 1000.0) > 0.05)
                    e.Add(new Fault("R19", Level.Info, $"{fs.Kind} girt line {i + 1} moved from {d.GirtsM[i] * 1000.0:0} to {fs.GirtZ[i]:0.0} mm to clear G2 holes", [c1.Mark]));
        }
        return e;
    }

    /// <summary>R11: joint plates, base fins and PK-1 stitch packers sharing one gap stay 10 mm clear.
    /// Frames of one kind are identical, so the first frame line of each kind is checked.</summary>
    public static List<Fault> PlateClash(BuildingModel b)
    {
        var e = new List<Fault>();
        foreach (var kind in Production.FrameKinds(b))
        {
            int line = Enumerable.Range(1, b.FrameY.Count).First(l => b.Design.FrameKindOfLine(l) == kind);
            var parts = new List<(string id, List<Vec2> poly, HashSet<string> members)>();
            foreach (var j in b.Joints.Where(j => j.FrameLine == line))
            {
                if (j.Kind == "frame")
                    parts.Add((j.UqId, b.Catalogue[j.Mark].Placed(j.WorkPoint, j.RightHand), j.Members.ToHashSet()));
                else if (j.Kind == "base" && j.Plates.Count > 1)
                {
                    var fin = b.Catalogue[j.Plates[1]];
                    double w = fin.Outline.Max(p => p.X), h = fin.Outline.Max(p => p.Y), x0 = j.WorkPoint.X - w / 2;
                    parts.Add((j.UqId + " fin", [new(x0, 0), new(x0 + w, 0), new(x0 + w, h), new(x0, h)], j.Members.ToHashSet()));
                }
            }
            foreach (var m in b.Members.Where(m => m.FrameLine == line && m.Type is not null))
            {
                var a = new Vec2(m.Axis.X, m.Axis.Z);
                var n = a.Perp;
                var s0 = new Vec2(m.Start.X, m.Start.Z);
                foreach (var x in m.Type!.Stitches)
                {
                    var c = s0 + a * x;
                    var poly = new List<Vec2> { c - a * 30 - n * 95, c + a * 30 - n * 95, c + a * 30 + n * 95, c - a * 30 + n * 95 };
                    parts.Add(($"{m.UqId} PK-1 at X {x:0.0}", poly, [m.UqId]));
                }
            }
            for (int i = 0; i < parts.Count; i++)
                for (int k = i + 1; k < parts.Count; k++)
                {
                    double g = Polygon.Gap(parts[i].poly, parts[k].poly);
                    if (g < PlateClear - 1e-6)
                        e.Add(Fault.Error("R11", $"{kind} frames: {parts[i].id} and {parts[k].id} are {g:0.0} mm apart (10 mm clear)", parts[i].id, parts[k].id));
                }
        }
        return e;
    }
}
