using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Export;

namespace UQ.Revit.Commands;

/// <summary>Every command runs in one transaction group: if it fails nothing is left half-done and the log says why.</summary>
[Transaction(TransactionMode.Manual)]
public abstract class CommandBase : IExternalCommand
{
    protected abstract string Title { get; }
    protected abstract Result Run(UIDocument uidoc, Log log);

    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var uidoc = data.Application.ActiveUIDocument;
        if (uidoc is null) { TaskDialog.Show("UQ Builder", "Open a project first."); return Result.Cancelled; }
        var doc = uidoc.Document;
        if (doc.IsFamilyDocument) { TaskDialog.Show("UQ Builder", "UQ Builder works in project documents, not families."); return Result.Cancelled; }
        using var log = new Log(doc, Title);
        using var tg = new TransactionGroup(doc, "UQ " + Title);
        tg.Start();
        try
        {
            var r = Run(uidoc, log);
            if (r == Result.Succeeded) { tg.Assimilate(); log.Result = "ok"; }
            else { tg.RollBack(); log.Result = r == Result.Cancelled ? "cancelled" : "failed"; }
            return r;
        }
        catch (Refusal ex)
        {
            if (tg.HasStarted()) tg.RollBack();
            log.Line(ex.Message);
            log.Result = "refused";
            Show(Title + ": refused", ex.Message, ex.Detail);
            return Result.Cancelled;
        }
        catch (RuleViolationException ex)
        {
            if (tg.HasStarted()) tg.RollBack();
            foreach (var f in ex.Faults) log.Line("  " + f);
            log.Result = "refused";
            Show(Title + ": refused", ex.Message.Split('\n')[0], string.Join("\n", ex.Faults.Take(40).Select(f => f.ToString())));
            return Result.Cancelled;
        }
        catch (Exception ex) when (ex is not Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            if (tg.HasStarted()) tg.RollBack();
            log.Line(ex.ToString());
            log.Result = "failed";
            Show(Title + ": failed", ex.Message, $"Nothing was changed. Details are in the log:\n{log.FilePath}");
            return Result.Failed;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            if (tg.HasStarted()) tg.RollBack();
            return Result.Cancelled;
        }
    }

    public static void Show(string title, string main, string? detail = null)
    {
        var td = new TaskDialog("UQ Builder") { MainInstruction = title, MainContent = main };
        if (!string.IsNullOrEmpty(detail)) td.ExpandedContent = detail;
        td.Show();
    }

    protected static void Commit(Document doc, string name, Action action)
    {
        using var t = new Transaction(doc, name);
        var opts = t.GetFailureHandlingOptions();
        opts.SetFailuresPreprocessor(new QuietWarnings());
        t.SetFailureHandlingOptions(opts);
        t.Start();
        action();
        if (t.Commit() != TransactionStatus.Committed) throw new InvalidOperationException($"'{name}' did not commit");
    }

    sealed class QuietWarnings : IFailuresPreprocessor
    {
        public FailureProcessingResult PreprocessFailures(FailuresAccessor a)
        {
            foreach (var f in a.GetFailureMessages())
                if (f.GetSeverity() == FailureSeverity.Warning) a.DeleteWarning(f);
            return FailureProcessingResult.Continue;
        }
    }
}

/// <summary>A refusal names the rule, the element and how to fix it.</summary>
public sealed class Refusal(string message, string? detail = null) : Exception(message)
{
    public string? Detail { get; } = detail;
}
