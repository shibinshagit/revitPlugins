using UQ.Core.Building;
using UQ.Core.Design;
using UQ.Core.Export;
using UQ.Core.Rules;
using Xunit;

namespace UQ.Tests;

public class PreliminaryTests
{
    public static TheoryData<string> Jobs => new(DevPack.Jobs);

    static BuildingInput Input(DesignFile d) =>
        new(d.Job, d.NSpans, d.SpanM, d.LengthM, d.BayM, d.EaveM, d.WindSpeed, d.Exposure);

    /// <summary>Given only a reference design's dimensions, the generator must reproduce the design tool's geometry,
    /// end zones, gable posts and sections, so the built model and quantities are the same.</summary>
    [Theory, MemberData(nameof(Jobs))]
    public void ReproducesEveryReferenceDesign(string job)
    {
        var real = DevPack.Design(job);
        var g = Preliminary.Generate(Input(real)).Design;
        Assert.Equal(real.FrameLines, g.FrameLines);
        Assert.Equal((real.EndFramesPerEnd, real.NEnd, real.NInt), (g.EndFramesPerEnd, g.NEnd, g.NInt));
        Assert.Equal(real.BM, g.BM, 9);
        Assert.Equal(real.RidgeM, g.RidgeM, 9);
        Assert.Equal(real.LrafM, g.LrafM, 9);
        Assert.Equal(real.NPurlins, g.NPurlins);
        Assert.Equal(real.PurlinSpacingM, g.PurlinSpacingM, 9);
        Assert.Equal(real.GirtsM.Select(x => Math.Round(x, 9)), g.GirtsM.Select(x => Math.Round(x, 9)));
        Assert.Equal(real.GablePosts.Select(p => (Math.Round(p.X, 9), Math.Round(p.H, 9))), g.GablePosts.Select(p => (Math.Round(p.X, 9), Math.Round(p.H, 9))));
        Assert.Equal((real.KneeColM, real.BracedBays, real.CornerDouble), (g.KneeColM, g.BracedBays, g.CornerDouble));
        foreach (var (key, s) in real.Sel) Assert.Equal(s.Id, g.Sel[key].Id);

        var qa = Production.ConnectionQuantities(Layout.Build(real, DevPack.Catalogue, new LayoutOptions(false)));
        var qb = Production.ConnectionQuantities(Layout.Build(g, DevPack.Catalogue, new LayoutOptions(false)));
        Assert.Equal(qa.Select(q => (q.Item, q.Mark, q.N, q.Bolts)), qb.Select(q => (q.Item, q.Mark, q.N, q.Bolts)));
    }

    [Fact]
    public void NewBuildingBuildsAndPassesEveryRuleButRelease()
    {
        var r = Preliminary.Generate(new BuildingInput("QW99", 3, 18, 72, 2.4, 7.5, 45, "C"));
        Assert.Equal("QW-42", r.Reference.Name);
        Assert.False(r.Covers);
        var b = Layout.Build(r.Design, DevPack.Catalogue, new LayoutOptions(false));
        Assert.Equal(31, r.Design.FrameLines);
        var errors = BuildingChecks.Run(b, false).Where(f => f.Level == Level.Error).ToList();
        var only = Assert.Single(errors);
        Assert.Equal("R15", only.Rule);
        Assert.Contains("preliminary", only.Message);

        string root = Path.Combine(Path.GetTempPath(), "uq-prelim-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Throws<RuleViolationException>(() => Release.Write(b, root, new ReleaseOptions("test", "test")));
            Assert.False(Directory.Exists(Path.Combine(root, "QW99_R01")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void CoveringReferenceIsPreferred()
    {
        var (r, covers) = Preliminary.Pick(new BuildingInput("A1", 1, 12, 48, 2.5, 6, 45, "C"));
        Assert.True(covers);
        Assert.Equal("QW-12", r.Name);
    }

    [Theory]
    [InlineData(1, 12, 61, 3.0, 6, "whole number")]
    [InlineData(7, 12, 60, 3.0, 6, "Spans")]
    [InlineData(1, 30, 60, 3.0, 6, "Span width")]
    [InlineData(1, 12, 60, 3.0, 12, "Eave")]
    [InlineData(1, 12, 60, 3.5, 6, "Bay")]
    public void BadInputIsRefusedWithTheField(int n, double span, double length, double bay, double eave, string field)
    {
        var e = Preliminary.Validate(new BuildingInput("QW1", n, span, length, bay, eave));
        Assert.Contains(e, x => x.Contains(field));
    }
}
