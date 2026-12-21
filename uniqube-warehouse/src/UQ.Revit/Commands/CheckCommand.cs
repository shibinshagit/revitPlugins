using System.Globalization;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Rules;
using UQ.Revit.UI;
using Level = UQ.Core.Rules.Level;

namespace UQ.Revit.Commands;

/// <summary>Runs every rule of spec section 9 and the plate clash check; lists faults with a button to select each element.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class CheckCommand : CommandBase
{
    protected override string Title => "Check";

    public static (List<Fault> faults, string state) RunAll(Document doc, Settings s)
    {
        var b = Session.Model(doc, s);
        var faults = new List<Fault>();
        faults.AddRange(b.Design.Validate());
        faults.AddRange(BuildingChecks.Run(b, s.ExportJob));
        faults.AddRange(ModelChecks.Run(doc, b));
        return (faults, ModelChecks.State(doc));
    }

    protected override Result Run(UIDocument uidoc, Log log)
    {
        var doc = uidoc.Document;
        if (!Session.HasDesign(doc)) throw new Refusal("No design file imported.", "Run Import design first.");
        var s = Settings.Load();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (faults, state) = RunAll(doc, s);
        int errors = faults.Count(f => f.Level == Level.Error), warnings = faults.Count(f => f.Level == Level.Warning);
        foreach (var f in faults) log.Line("  " + f);
        log.Line($"{errors} errors, {warnings} warnings in {sw.Elapsed.TotalSeconds:0.0} s; state {state}");

        Commit(doc, "UQ check record", () =>
        {
            var pi = Session.ProjectInfo(doc);
            Storage.Set(pi, Storage.Building, new Dictionary<string, string>
            {
                ["LastCheck"] = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss}|{state}|{errors}|{warnings}|{Environment.UserName}"),
            });
        });

        var win = new FaultsWindow($"UQ Builder Check: {errors} errors, {warnings} warnings", faults, f => ModelChecks.Resolve(doc, f));
        new System.Windows.Interop.WindowInteropHelper(win).Owner = uidoc.Application.MainWindowHandle;
        win.ShowDialog();
        if (win.Selected is { Count: > 0 } sel)
        {
            uidoc.Selection.SetElementIds(sel);
            try { uidoc.ShowElements(sel); } catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        }
        return Result.Succeeded;
    }
}
