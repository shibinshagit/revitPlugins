using System.Text.Json;
using UQ.Core.Export;
using UQ.Core.Rules;
using Xunit;

namespace UQ.Tests;

public class GoldenTests
{
    [Fact]
    public void QW12InteriorBatchEqualsGoldenExceptTimeStamp()
    {
        var b = DevPack.Building("QW-12");
        var golden = File.ReadAllText(DevPack.Golden("QW12_B01_interior_frames.csv")).Split("\r\n");
        var mine = CncFile.Write(Production.FrameBatch(b, "int", "2000-01-01T00:00")).Split("\r\n");
        Assert.Equal(golden.Length, mine.Length);
        Assert.StartsWith("JOB,QW12,B01,UQ-SIG-1.0,", mine[0]);
        for (int i = 1; i < golden.Length; i++) Assert.Equal(golden[i], mine[i]);
    }

    [Fact]
    public void QW12CliCompareIsIdentical()
    {
        var w = new StringWriter();
        int code = UQ.Cli.Program.Run(["compare", DevPack.DesignPath("QW-12"), DevPack.Golden("QW12_B01_interior_frames.csv")], w);
        Assert.True(code == 0, w.ToString());
        Assert.Contains("identical: 221 lines", w.ToString());
    }

    public static IEnumerable<object[]> Jobs => DevPack.Jobs.Select(j => new object[] { j });

    [Theory, MemberData(nameof(Jobs))]
    public void ConnectionQuantitiesEqualGolden(string job)
    {
        var b = DevPack.Building(job);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(DevPack.Golden("expected_connection_quantities.json")));
        var (ok, lines) = Golden.CompareQuantities(b, doc.RootElement.GetProperty(job));
        Assert.True(ok, string.Join("\n", lines.Where(l => !l.StartsWith("ok") && !l.StartsWith("pending"))));
    }

    [Theory, MemberData(nameof(Jobs))]
    public void GoldenStitchPackersAreTheDesignToolEstimate(string job)
    {
        var b = DevPack.Building(job);
        using var doc = JsonDocument.Parse(File.ReadAllBytes(DevPack.Golden("expected_connection_quantities.json")));
        foreach (var row in doc.RootElement.GetProperty(job).GetProperty("rows").EnumerateArray())
        {
            string item = row.GetProperty("item").GetString()!;
            if (!item.EndsWith("stitch packers")) continue;
            Assert.Equal(row.GetProperty("n").GetInt32(), Production.StitchEstimate(b, item.Split(' ')[0]));
        }
    }

    [Theory, MemberData(nameof(Jobs))]
    public void AllDesignsValidateAndPassCheck(string job)
    {
        var d = DevPack.Design(job);
        Assert.Empty(d.Validate());
        var faults = BuildingChecks.Run(DevPack.Building(job, export: true), export: true);
        Assert.DoesNotContain(faults, f => f.Level == Level.Error);
    }

    [Fact]
    public void QW12TopGirtMovesClearOfTheEaveGroup()
    {
        var fs = DevPack.Building("QW-12").Frames["int"];
        Assert.Equal(5596.2, fs.GirtZ[^1], 1);
    }

    [Fact]
    public void ReleaseWritesFolderWithHashesAndNeverOverwrites()
    {
        var b = DevPack.Building("QW-12");
        string root = Path.Combine(Path.GetTempPath(), $"uq_release_{Guid.NewGuid():N}");
        try
        {
            var r1 = Release.Write(b, root, new ReleaseOptions("test", "test"));
            var r2 = Release.Write(b, root, new ReleaseOptions("test", "test"));
            Assert.EndsWith("QW12_R01", r1.Folder);
            Assert.EndsWith("QW12_R02", r2.Folder);
            Assert.True(File.Exists(Path.Combine(r1.Folder, "cnc", "QW12_B01.csv")));
            Assert.True(File.Exists(Path.Combine(r1.Folder, "cnc", "QW12_B02.csv")));
            Assert.True(File.Exists(Path.Combine(r1.Folder, "plates", "PE-300-300.dxf")));
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(r1.Folder, "release.json")));
            var files = doc.RootElement.GetProperty("files").EnumerateArray().ToList();
            Assert.NotEmpty(files);
            foreach (var f in files)
                Assert.Equal(f.GetProperty("sha256").GetString(), Release.Sha(Path.Combine(r1.Folder, f.GetProperty("path").GetString()!)));
            Assert.Equal(b.Design.Sha256, doc.RootElement.GetProperty("designSha256").GetString());
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void LayoutIsRepeatable()
    {
        var a = DevPack.Building("QW-42");
        var b = DevPack.Building("QW-42");
        Assert.Equal(a.Members.Select(m => m.UqId), b.Members.Select(m => m.UqId));
        Assert.Equal(a.Members.Count, a.Members.Select(m => m.UqId).Distinct().Count());
        Assert.Equal(a.Joints.Count, a.Joints.Select(j => j.UqId).Distinct().Count());
    }
}
