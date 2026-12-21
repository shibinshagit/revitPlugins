using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace UQ.Revit.Commands;

/// <summary>Calls UQ.Core and creates, updates or deletes elements by UQ id; fills holes, joints and stitches data.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class BuildCommand : CommandBase
{
    protected override string Title => "Build / Update";

    protected override Result Run(UIDocument uidoc, Log log)
    {
        var doc = uidoc.Document;
        if (!Session.HasDesign(doc)) throw new Refusal("No design file imported.", "Run Import design first.");
        var s = Settings.Load();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var b = Session.Model(doc, s);
        log.Line($"design {b.Design.Job} sha256 {b.Design.Sha256}; core: {b.Members.Count} members, {b.Joints.Count} joints in {sw.ElapsedMilliseconds} ms");

        var sync = new ModelSync(doc, b);
        var delete = AskDeletions(doc, sync, log);
        if (delete is null) return Result.Cancelled;

        Commit(doc, "UQ build", () =>
        {
            SharedParams.Ensure(doc);
            sync.Run(delete);
        });
        foreach (var p in sync.Problems) log.Line("  problem: " + p);
        log.Line($"created {sync.Created}, updated {sync.Updated}, unchanged {sync.Unchanged}, deleted {sync.Deleted} in {sw.Elapsed.TotalSeconds:0.0} s");

        int frames = b.Members.Count(m => m.Group == "Frames");
        int prov = b.Members.Count(m => m.Provisional);
        Show($"{b.Design.Job}: model built",
            $"Created {sync.Created}, updated {sync.Updated}, unchanged {sync.Unchanged}, deleted {sync.Deleted}  ({sw.Elapsed.TotalSeconds:0.0} s).\n\n" +
            $"{frames} frame members, {b.Joints.Count(j => j.Kind == "frame")} frame plates, {b.Joints.Count(j => j.Kind == "base")} bases.\n" +
            $"{prov} gable and secondary members placed as provisional (light blue): their holes and production files follow the M1 rules.\n\nNext: Check.",
            sync.Problems.Count > 0 ? "Problems:\n" + string.Join("\n", sync.Problems.Take(30)) : null);
        return Result.Succeeded;
    }

    /// <summary>Lists the UQ elements no longer in the design and asks whether to delete them (never silently).
    /// Returns the ids to delete, or null when the user cancels.</summary>
    public static List<string>? AskDeletions(Document doc, ModelSync sync, Log log)
    {
        var wanted = sync.Wanted();
        var gone = ModelSync.Existing(doc).Keys.Where(k => !wanted.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (gone.Count == 0) return [];
        var td = new TaskDialog("UQ Builder")
        {
            MainInstruction = $"{gone.Count} UQ elements are no longer in the design",
            MainContent = string.Join(", ", gone.Take(40)) + (gone.Count > 40 ? $" … and {gone.Count - 40} more" : "") +
                          "\n\nDelete them? (No keeps them in the model; Check will list them.)",
            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No | TaskDialogCommonButtons.Cancel,
        };
        var r = td.Show();
        if (r == TaskDialogResult.Cancel) return null;
        foreach (var g in gone) log.Line($"  {(r == TaskDialogResult.Yes ? "delete" : "keep")} {g}");
        return r == TaskDialogResult.Yes ? gone : [];
    }
}
