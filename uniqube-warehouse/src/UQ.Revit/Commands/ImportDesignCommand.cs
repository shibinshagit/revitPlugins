using System.Globalization;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Building;
using UQ.Core.Design;

namespace UQ.Revit.Commands;

/// <summary>Reads and validates the design file; writes project information; creates grids and levels.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class ImportDesignCommand : CommandBase
{
    protected override string Title => "Import design";

    protected override Result Run(UIDocument uidoc, Log log)
    {
        var doc = uidoc.Document;
        var dlg = new FileOpenDialog("UNIQUBE design file (*.json)|*.json") { Title = "UQ Builder: import design file" };
        if (dlg.Show() != ItemSelectionDialogResult.Confirmed) return Result.Cancelled;
        string path = ModelPathUtils.ConvertModelPathToUserVisiblePath(dlg.GetSelectedModelPath());
        log.Line("design file: " + path);

        byte[] bytes = File.ReadAllBytes(path);
        var d = DesignFile.Parse(bytes, path);
        var faults = d.Validate();
        foreach (var f in faults) log.Line("  " + f);
        if (faults.Count > 0)
            throw new Refusal($"{Path.GetFileName(path)} fails the import validation ({faults.Count} faults).",
                string.Join("\n", faults.Select(f => f.ToString())) + "\n\nFix the design in the UNIQUBE design tool and export again.");

        var pi = Session.ProjectInfo(doc);
        string oldJob = Storage.Read(pi, Storage.Building, "Job");
        if (oldJob.Length > 0 && oldJob != d.Job)
        {
            var td = new TaskDialog("UQ Builder")
            {
                MainInstruction = $"This model is job {oldJob}. Replace its design with {d.Job}?",
                MainContent = "Build / Update will then change, add or delete UQ elements to match the new design (deletions are listed first).",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            };
            if (td.Show() != TaskDialogResult.Yes) return Result.Cancelled;
        }

        int bound = 0, grids = 0, levels = 0;
        Commit(doc, "UQ import design", () => (bound, grids, levels) = Apply(doc, d, bytes, path));
        log.Line($"job {d.Job}: {d.NSpans} × {d.SpanM} m, {d.LengthM} m, sha256 {d.Sha256}; {bound} parameters bound, {grids} grids, {levels} levels");
        Show($"Design {d.Job} imported",
            $"{d.NSpans} span(s) of {d.SpanM:0.##} m, {d.LengthM:0.##} m long, eave {d.EaveM:0.##} m, {d.FrameLines} frame lines " +
            $"({d.NEnd} end-zone, {d.NInt} interior).\n\nNext: Build / Update.",
            $"Design file: {path}\nSHA-256: {d.Sha256}\nShared parameters bound: {bound}\nGrids created: {grids}\nLevels created: {levels}");
        return Result.Succeeded;
    }

    /// <summary>The model changes of an import; runs inside an open transaction. Returns parameters bound, grids and levels created.</summary>
    public static (int bound, int grids, int levels) Apply(Document doc, DesignFile d, byte[] bytes, string path)
    {
        var pi = Session.ProjectInfo(doc);
        int bound = SharedParams.Ensure(doc);
        Storage.Set(pi, Storage.Building, new Dictionary<string, string>
        {
            ["DesignFile"] = path, ["DesignSha256"] = d.Sha256, ["DesignJson"] = Convert.ToBase64String(bytes), ["Job"] = d.Job,
            ["ToolVersion"] = d.Root.TryGetProperty("meta", out var meta) ? meta.ToString() : "",
            ["BuilderVersion"] = App.Version,
            ["Releases"] = Storage.Read(pi, Storage.Building, "Releases"),
            ["LastCheck"] = "",
            ["ExportJob"] = Settings.Load().ExportJob ? "1" : "0",
        });
        SharedParams.Set(pi, "UQ_JobNo", d.Job);
        pi.get_Parameter(SharedParams.Id("UQ_WindSpeed"))?.Set(d.WindSpeed);
        SharedParams.Set(pi, "UQ_Exposure", d.Exposure);
        SharedParams.Set(pi, "UQ_DesignRun", $"{Path.GetFileName(path)} sha256 {d.Sha256[..12]} imported {DateTime.Now:yyyy-MM-dd HH:mm}");
        return (bound, Grids(doc, d), Levels(doc, d));
    }

    /// <summary>Numbered frame-line grids and lettered span grids. Grids made by UQ Builder are moved or removed when the
    /// building changes; a grid made by hand with the same name is left alone.</summary>
    static int Grids(Document doc, DesignFile d)
    {
        var all = new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>().ToList();
        var ours = all.Where(g => Storage.Read(g, Storage.Element, "Kind") == "grid").ToDictionary(g => g.Name);
        var names = all.Select(g => g.Name).ToHashSet();
        double B = d.BM * 1000, L = (d.FrameLines - 1) * d.BayM * 1000, ext = 2000;
        var wanted = new List<(string name, XYZ a, XYZ b)>();
        for (int j = 1; j <= d.FrameLines; j++)
        {
            double y = (j - 1) * d.BayM * 1000;
            wanted.Add((j.ToString(CultureInfo.InvariantCulture), Units.Xyz(new(-ext, y, 0)), Units.Xyz(new(B + ext, y, 0))));
        }
        for (int c = 0; c <= d.NSpans; c++)
        {
            double x = c * d.SpanM * 1000;
            wanted.Add((Layout.GridLetter(c), Units.Xyz(new(x, -ext, 0)), Units.Xyz(new(x, L + ext, 0))));
        }
        foreach (var (name, g) in ours)
            if (!wanted.Any(w => w.name == name)) { doc.Delete(g.Id); names.Remove(name); }
        int n = 0;
        foreach (var (name, a, b) in wanted)
        {
            if (ours.TryGetValue(name, out var old))
            {
                var c = old.Curve;
                if (c.GetEndPoint(0).IsAlmostEqualTo(a) && c.GetEndPoint(1).IsAlmostEqualTo(b)) continue;
                doc.Delete(old.Id);
                names.Remove(name);
            }
            if (names.Contains(name)) continue;
            var g = Grid.Create(doc, Line.CreateBound(a, b));
            g.Name = name;
            Storage.Set(g, Storage.Element, new Dictionary<string, string> { ["Kind"] = "grid", ["UqId"] = "GRID-" + name });
            n++;
        }
        return n;
    }

    static int Levels(Document doc, DesignFile d)
    {
        var existing = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().ToList();
        int n = 0;
        foreach (var (name, mm) in new[] { ("UQ Top of base plate", 0.0), ("UQ Eave", d.EaveM * 1000), ("UQ Ridge", d.RidgeM * 1000) })
        {
            double ft = Units.Ft(mm);
            if (existing.FirstOrDefault(l => l.Name == name) is { } mine)
            {
                if (Math.Abs(mine.Elevation - ft) > Units.Ft(0.5)) { mine.Elevation = ft; n++; }
                continue;
            }
            if (existing.Any(l => Math.Abs(l.Elevation - ft) < Units.Ft(1))) continue;
            var lv = Level.Create(doc, ft);
            lv.Name = name;
            n++;
        }
        return n;
    }
}
