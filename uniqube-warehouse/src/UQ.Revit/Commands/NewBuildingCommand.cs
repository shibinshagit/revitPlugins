using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Building;
using UQ.Core.Design;
using UQ.Revit.UI;

namespace UQ.Revit.Commands;

/// <summary>Generates a preliminary building from typed dimensions and builds it in one step (no design file needed).
/// Run again to change the dimensions; the model is updated in place.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class NewBuildingCommand : CommandBase
{
    protected override string Title => "New building";

    protected override Result Run(UIDocument uidoc, Log log)
    {
        var doc = uidoc.Document;
        var current = Session.HasDesign(doc) ? Session.StoredDesign(doc) : null;
        if (current is { IsPreliminary: false })
        {
            var td = new TaskDialog("UQ Builder")
            {
                MainInstruction = $"This model has the checked design of job {current.Job}",
                MainContent = "A new building from dimensions replaces it with a preliminary design, and Release is locked until a design file is imported again. Continue?",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            };
            if (td.Show() != TaskDialogResult.Yes) return Result.Cancelled;
        }

        var start = current is null
            ? new BuildingInput(DefaultJob(doc), 1, 12, 60, 3.0, 6, 45, "C")
            : new BuildingInput(current.Job, current.NSpans, current.SpanM, current.LengthM, current.BayM, current.EaveM,
                current.WindSpeed > 0 ? current.WindSpeed : 45, current.Exposure.Length > 0 ? current.Exposure : "C");
        var win = new BuildingWindow(start, current is not null);
        new System.Windows.Interop.WindowInteropHelper(win).Owner = uidoc.Application.MainWindowHandle;
        if (win.ShowDialog() != true || win.Input is not { } input) return Result.Cancelled;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var gen = Preliminary.Generate(input);
        var d = gen.Design;
        log.Line($"generated {input} from reference {gen.Reference.Name} (covers: {gen.Covers})");
        foreach (var n in gen.Notes) log.Line("  " + n);

        var s = Settings.Load();
        var b = Layout.Build(d, Session.Catalogue(s), new LayoutOptions(s.ExportJob, s.PlaceSecondary));
        var sync = new ModelSync(doc, b);
        var delete = BuildCommand.AskDeletions(doc, sync, log);
        if (delete is null) return Result.Cancelled;

        Commit(doc, "UQ new building", () =>
        {
            ImportDesignCommand.Apply(doc, d, gen.Json, $"generated:{input.Job}");
            sync.Run(delete);
        });
        foreach (var p in sync.Problems) log.Line("  problem: " + p);
        log.Line($"created {sync.Created}, updated {sync.Updated}, unchanged {sync.Unchanged}, deleted {sync.Deleted} in {sw.Elapsed.TotalSeconds:0.0} s");

        Show($"{input.Job}: building generated",
            $"{d.NSpans} × {d.SpanM:0.##} m, {d.LengthM:0.##} m long, eave {d.EaveM:0.##} m: {d.FrameLines} frame lines.\n" +
            $"Created {sync.Created}, updated {sync.Updated}, unchanged {sync.Unchanged}, deleted {sync.Deleted} ({sw.Elapsed.TotalSeconds:0.0} s).\n\n" +
            "Preliminary: " + string.Join(" ", gen.Notes) +
            "\n\nCheck, Hole preview and the lists work now. Release and CNC files need the design tool's design file (Import design).",
            sync.Problems.Count > 0 ? "Problems:\n" + string.Join("\n", sync.Problems.Take(30)) : null);
        return Result.Succeeded;
    }

    static string DefaultJob(Document doc)
    {
        string job = SharedParams.Get(doc.ProjectInformation, "UQ_JobNo");
        if (job.Length > 0) return job;
        string n = new(doc.Title.Where(char.IsLetterOrDigit).ToArray());
        return n.Length is > 0 and <= 12 ? n.ToUpperInvariant() : "JOB1";
    }
}
