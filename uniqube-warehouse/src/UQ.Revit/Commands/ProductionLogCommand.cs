using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Export;

namespace UQ.Revit.Commands;

/// <summary>Reads the line's production log; sets UQ_Status and UQ_CoilNo of each piece; lists pieces made but not in the model.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class ProductionLogCommand : CommandBase
{
    protected override string Title => "Production log";

    public sealed record Summary(string Job, int Records, int Made, int Part, int Open, int Scrapped, IReadOnlyList<string> NotInModel, IReadOnlyList<string> Skipped);

    protected override Result Run(UIDocument uidoc, Log log)
    {
        var dlg = new FileOpenDialog("Production log (*.csv;*.txt;*.log)|*.csv;*.txt;*.log") { Title = "UQ Builder: production log" };
        if (dlg.Show() != ItemSelectionDialogResult.Confirmed) return Result.Cancelled;
        var a = Apply(uidoc.Document, ModelPathUtils.ConvertModelPathToUserVisiblePath(dlg.GetSelectedModelPath()), log);
        var td = new TaskDialog("UQ Builder")
        {
            MainInstruction = $"Production log read: {a.Made} members made",
            MainContent = $"{a.Records} records for {a.Job}\n{a.Made} members made (both channels)\n{a.Part} part made (one channel)\n{a.Open} not made yet\n{a.Scrapped} pieces scrapped"
                + (a.NotInModel.Count > 0 ? "\n\nMade but not in the model:\n" + string.Join("\n", a.NotInModel.Take(30)) : "")
                + (a.Skipped.Count > 0 ? "\n\nSkipped:\n" + string.Join("\n", a.Skipped.Take(15)) : ""),
            FooterText = "Filter the Members schedule by UQ_Status to see what is made and missing.",
            CommonButtons = TaskDialogCommonButtons.Close,
        };
        td.Show();
        return Result.Succeeded;
    }

    /// <summary>Reads a production log into the model (UQ_Status, UQ_CoilNo); runs in the caller's transaction group.</summary>
    public static Summary Apply(Document doc, string path, Log log)
    {
        if (!Session.HasDesign(doc)) throw new Refusal("No design in this model.", "Run the design and build the model first.");
        log.Line("log file " + path);
        var (records, skipped) = ProductionLog.Parse(File.ReadAllText(path));
        if (records.Count == 0) throw new Refusal("The file has no LOG records.", "Expected columns: job, batch, mark, hand, qty, coil, time, operator, status.");
        var job = Session.StoredDesign(doc)!.Job;
        var members = ModelSync.Existing(doc).Values.Where(ds => Storage.Read(ds, Storage.Element, "Kind") == "member"
            && SharedParams.Get(ds, "UQ_Hand") == "L+R").ToList();
        var byId = members.ToDictionary(ds => Storage.UqId(ds)!);
        var a = ProductionLog.Allocate(
            members.Select(ds => new ProductionLog.Element(Storage.UqId(ds)!, SharedParams.Get(ds, "UQ_Mark"), ["L", "R"])).ToList(),
            records, job, skipped);

        int made = 0, part = 0;
        Commit(doc, "UQ production log", () =>
        {
            foreach (var r in a.Elements)
            {
                if (r.Status.Length == 0) continue;
                var ds = byId[r.UqId];
                SharedParams.Set(ds, "UQ_Status", r.Status);
                if (r.Coil.Length > 0) SharedParams.Set(ds, "UQ_CoilNo", r.Coil);
                Storage.Set(ds, Storage.Element, new Dictionary<string, string>
                {
                    ["Production"] = $"{r.Status}|{r.Made}|{r.Coil}|{r.Time}|{r.Operator}|{Path.GetFileName(path)}",
                });
                if (r.Status == "MADE") made++; else part++;
            }
        });
        int open = a.Elements.Count(r => r.Status.Length == 0);
        log.Line($"{a.Records} records: {made} made, {part} part made, {open} not made, {a.Scrapped} scrapped, {a.NotInModel.Count} marks not in the model");
        foreach (var x in a.NotInModel) log.Line("  not in model: " + x);
        foreach (var x in a.Skipped) log.Line("  skipped: " + x);
        return new Summary(job, a.Records, made, part, open, a.Scrapped, a.NotInModel, a.Skipped);
    }
}
