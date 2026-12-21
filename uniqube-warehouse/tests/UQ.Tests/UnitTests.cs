using UQ.Core;
using UQ.Core.Catalogue;
using UQ.Core.Export;
using UQ.Core.Frames;
using UQ.Core.Geometry;
using UQ.Core.Model;
using UQ.Core.Rules;
using Xunit;

namespace UQ.Tests;

public class NumberTests
{
    [Theory]
    [InlineData(0.25, 1, "0.2")]
    [InlineData(0.75, 1, "0.8")]
    [InlineData(0.35, 1, "0.3")]
    [InlineData(2.675, 2, "2.67")]
    [InlineData(6186.94, 0, "6187")]
    [InlineData(676.65, 1, "676.6")]
    [InlineData(-123.0, 1, "-123.0")]
    [InlineData(-0.0, 1, "-0.0")]
    [InlineData(5801.2, 1, "5801.2")]
    public void FormatMatchesPython(double x, int digits, string expected) => Assert.Equal(expected, Py.Fmt(x, digits));
}

public class JointCutTests
{
    static readonly (double th, double phi) A = JointCuts.Angles(10);

    [Fact]
    public void EaveCuts300()
    {
        var (col, raf) = JointCuts.Eave(300, 300, A.th);
        Assert.Equal(188.8, col, 1);
        Assert.Equal(-125.9, raf, 1);
    }

    [Fact]
    public void ApexAndValley()
    {
        Assert.Equal(31.5, JointCuts.Apex(300, A.th), 1);
        Assert.Equal(35.9, JointCuts.Apex(350, A.th), 1);
        Assert.Equal(31.5, JointCuts.ValleyRafter(300, A.th), 1);
        Assert.Equal(152.2, JointCuts.ValleyColumn(300, A.th), 1);
    }

    [Fact]
    public void KneeGeometry()
    {
        Assert.Equal(50.0, A.phi * 180 / Math.PI, 1);
        double ka = JointCuts.Knee(300, 300, Math.PI / 2 - A.phi), kb = JointCuts.Knee(300, 300, A.phi - A.th);
        Assert.Equal(427.7, ka, 1);
        Assert.Equal(427.7, kb, 1);
        Assert.Equal(677, 2 * 1000 * Math.Sin((Math.PI / 2 + A.th) / 2) - ka - kb, 0);
    }
}

public class RuleTests
{
    static Part P(double length, params Hole[] holes) => new()
    {
        Mark = "T-1L", Role = "RAF", Series = "S", D = 300, T = 2.5, Length = length, Holes = holes.ToList(),
    };

    static Hole W(double x, string g) => new(x, Faces.Web, SigmaRules.Gauge[g], "R18", g);

    [Fact]
    public void CleanPartPasses() => Assert.Empty(SigmaRules.CheckPart(P(3000, W(35, "G1+"), W(100, "G1+"), W(1500, "G0"))));

    [Fact]
    public void R02WebHoleOffGauge() =>
        Assert.Contains(SigmaRules.CheckPart(P(3000, new Hole(500, Faces.Web, 74.5, "R18", "G1+"))), f => f.Rule == "R02");

    [Fact]
    public void R02G2OnShallowSection()
    {
        var p = P(3000, W(500, "G2+"));
        p = new Part { Mark = p.Mark, Role = p.Role, Series = "S", D = 220, T = 1.5, Length = 3000, Holes = p.Holes };
        Assert.Contains(SigmaRules.CheckPart(p), f => f.Rule == "R02");
    }

    [Fact]
    public void R03FlangeHoleOffGF() =>
        Assert.Contains(SigmaRules.CheckPart(P(3000, new Hole(500, Faces.FlangeTop, 30, "S18X30", "GF"))), f => f.Rule == "R03");

    [Fact]
    public void R04Spacing() => Assert.Contains(SigmaRules.CheckPart(P(3000, W(500, "G1+"), W(540, "G1+"))), f => f.Rule == "R04");

    [Fact]
    public void R04DiagonalIsMeasuredCentreToCentre() =>
        Assert.Empty(SigmaRules.CheckPart(P(3000, W(500, "G1+"), W(540, "G2+"))));

    [Fact]
    public void R05EndDistance() => Assert.Contains(SigmaRules.CheckPart(P(3000, W(30, "G1+"))), f => f.Rule == "R05");

    [Fact]
    public void R06HoleCount()
    {
        var hs = Enumerable.Range(0, 201).Select(i => W(35 + i * 13, i % 2 == 0 ? "G1+" : "G1-")).ToArray();
        Assert.Contains(SigmaRules.CheckPart(P(3000, hs)), f => f.Rule == "R06");
    }

    [Fact]
    public void R07Lengths()
    {
        Assert.Contains(SigmaRules.CheckPart(P(500)), f => f.Rule == "R07");
        Assert.Contains(SigmaRules.CheckPart(P(13100)), f => f.Rule == "R07");
        Assert.Empty(SigmaRules.CheckPart(P(12500)));
        Assert.Contains(SigmaRules.CheckPart(P(12500), export: true), f => f.Rule == "R07");
    }

    [Fact]
    public void R19FlangeNearG2() =>
        Assert.Contains(SigmaRules.CheckPart(P(3000, W(500, "G2+"), new Hole(540, Faces.FlangeTop, 32.5, "S18X30", "GF"))), f => f.Rule == "R19");

    [Fact]
    public void MirrorHandSwapsGaugesAndFlanges()
    {
        var r = SigmaRules.MirrorHand([W(35, "G1+"), W(35, "G2-"), new Hole(800, Faces.FlangeTop, 32.5, "S18X30", "GF")]);
        Assert.Equal(new Hole(35, Faces.Web, -75, "R18", "G1-"), r[0]);
        Assert.Equal(new Hole(35, Faces.Web, 123, "R18", "G2+"), r[1]);
        Assert.Equal(Faces.FlangeBottom, r[2].Face);
        Assert.Equal(800, r[2].X);
    }
}

public class BoltGroupTests
{
    [Fact]
    public void E12AtBothEnds()
    {
        var lead = BoltGroups.E12(0, 1).ToList();
        var trail = BoltGroups.E12(5000, -1).ToList();
        Assert.Equal(12, lead.Count);
        Assert.Equal([35.0, 100.0, 165.0], lead.Select(h => h.X).Distinct().ToArray());
        Assert.Equal([4965.0, 4900.0, 4835.0], trail.Select(h => h.X).Distinct().ToArray());
        Assert.Equal([-123.0, -75.0, 75.0, 123.0], lead.Select(h => h.Y).Distinct().ToArray());
    }

    [Fact]
    public void StitchesAtMost600Apart()
    {
        var holes = BoltGroups.E12(0, 1).Concat(BoltGroups.E12(5000, -1)).ToList();
        var st = BoltGroups.Stitches(holes);
        var xs = holes.Concat(st).Select(h => h.X).Distinct().OrderBy(x => x).ToList();
        Assert.All(xs.Zip(xs.Skip(1)), p => Assert.True(p.Second - p.First <= 600));
        Assert.Equal((int)Math.Ceiling((4835.0 - 165.0) / 600) - 1, st.Count / 2);
        Assert.All(st, h => Assert.StartsWith("G1", h.Gauge));
    }

    [Fact]
    public void ClearXMovesAwayFromG2()
    {
        var h = BoltGroups.E12(0, 1).Concat(BoltGroups.E12(5801.2, -1)).ToList();
        Assert.Equal(5586.2, BoltGroups.ClearX(5690, h, 5801.2, "girt"));
        Assert.Equal(215.0, BoltGroups.ClearX(0, h, 5801.2, "purlin"));
        Assert.Equal(2000, BoltGroups.ClearX(2000, h, 5801.2, "mid"));
    }
}

public class PlateTests
{
    [Fact]
    public void CatalogueHas31Plates() => Assert.Equal(31, DevPack.Catalogue.All.Count());

    [Fact]
    public void PlacementIsDatumPlusOutlineAndMirrors()
    {
        var pe = DevPack.Catalogue["PE-300-300"];
        var wp = new Vec2(0, 6000);
        var left = pe.Placed(wp, false);
        Assert.Equal(pe.Outline[0].X + pe.Datum!.Value.X, left[0].X, 6);
        Assert.Equal(pe.Outline[0].Y + pe.Datum!.Value.Y + 6000, left[0].Y, 6);
        var right = pe.Placed(new Vec2(12000, 6000), true);
        Assert.Equal(Polygon.Area(left), Polygon.Area(right), 6);
        Assert.All(right, p => Assert.True(p.X >= 12000 - pe.Outline.Max(q => q.X) - pe.Datum!.Value.X - 1e-6));
    }

    [Fact]
    public void SectionCatalogueHas36Sections()
    {
        Assert.Equal(36, SectionCatalogue.All.Count());
        Assert.Equal(466.8, SectionCatalogue.Find("S", 300, 3.0)!.StripWidth);
    }

    [Fact]
    public void SigmaOutlineIsClosedAndThin()
    {
        var s = new Section("DS300x2.5", "S", true, 300, 2.5, 0, "");
        var o = SigmaProfile.Outline(s);
        double area = Polygon.Area(o);
        Assert.InRange(area, 472.7 * 2.5 * 0.9, 472.7 * 2.5 * 1.1);
    }
}

public class CsvTests
{
    [Fact]
    public void WriteThenReadBack()
    {
        var part = new Part
        {
            Mark = "X-1", Role = "RAF", Series = "S", D = 300, T = 2.5, Length = 2000,
            Holes = [.. BoltGroups.E12(0, 1), .. BoltGroups.E12(2000, -1)],
        };
        var parts = SigmaRules.Hands([part]);
        var batch = new CncFile.Batch("J1", "B01", "2026-12-18T12:00", parts, parts.ToDictionary(p => p.Mark, _ => 4));
        string path = Path.Combine(Path.GetTempPath(), $"uq_test_{Guid.NewGuid():N}.csv");
        try
        {
            CncFile.WriteFile(path, batch);
            Assert.Empty(CncFile.Verify(path, batch));
            var r = CncFile.Read(path);
            Assert.Equal("UQ-SIG-1.0", r.Format);
            Assert.Equal(2, r.Parts.Count);
            Assert.Equal(24, r.Parts[1].Holes.Count);
            Assert.StartsWith("JOB,J1,B01,UQ-SIG-1.0,2026-12-18T12:00\r\nPART,X-1L,S,300,2.5,2000.0,4,1,B01,J1 X-1L L2000\r\n", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RefusesFailingPart()
    {
        var bad = new Part { Mark = "X-1L", Role = "RAF", Series = "S", D = 300, T = 2.5, Length = 400, Holes = [] };
        var good = bad.With(mark: "X-1R");
        var batch = new CncFile.Batch("J1", "B01", "t", [bad, good], new Dictionary<string, int> { ["X-1L"] = 1, ["X-1R"] = 1 });
        Assert.Throws<RuleViolationException>(() => CncFile.Write(batch));
    }

    [Fact]
    public void RefusesMissingHand()
    {
        var p = new Part { Mark = "X-1L", Role = "RAF", Series = "S", D = 300, T = 2.5, Length = 1000, Holes = [] };
        var batch = new CncFile.Batch("J1", "B01", "t", [p], new Dictionary<string, int> { ["X-1L"] = 1 });
        var ex = Assert.Throws<RuleViolationException>(() => CncFile.Write(batch));
        Assert.Contains(ex.Faults, f => f.Rule == "R13");
    }
}
