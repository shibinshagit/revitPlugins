using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Revit.UI;

namespace UQ.Revit.Commands;

/// <summary>The one ribbon button: opens the warehouse window. Each step in it commits its own transaction group,
/// so closing the window part-way keeps every step that finished.</summary>
[Transaction(TransactionMode.Manual)]
public sealed class WarehouseCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var uidoc = data.Application.ActiveUIDocument;
        if (uidoc is null) { TaskDialog.Show("UQ Builder", "Open a project first (a new project from the metric template is fine)."); return Result.Cancelled; }
        if (uidoc.Document.IsFamilyDocument) { TaskDialog.Show("UQ Builder", "UQ Builder works in project documents, not families."); return Result.Cancelled; }

        var win = new WarehouseWindow(new Workflow(uidoc));
        new System.Windows.Interop.WindowInteropHelper(win).Owner = data.Application.MainWindowHandle;
        win.ShowDialog();
        if (win.OpenView is { } id && id != ElementId.InvalidElementId && uidoc.Document.GetElement(id) is View v)
        {
            try { uidoc.ActiveView = v; }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
        }
        return Result.Succeeded;
    }
}
