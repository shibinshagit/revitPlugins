using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace UQ.Revit.Commands;

/// <summary>Shows every hole as a coloured cross (red G1, orange G2, blue flange). Nothing is added to the model.</summary>
[Transaction(TransactionMode.ReadOnly)]
public sealed class HolePreviewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var uidoc = data.Application.ActiveUIDocument;
        if (uidoc is null) return Result.Cancelled;
        if (!Session.HasDesign(uidoc.Document))
        {
            TaskDialog.Show("UQ Builder", "No design file imported. Run Import design first.");
            return Result.Cancelled;
        }
        try
        {
            int n = HolePreview.Show(uidoc.Document, Session.Model(uidoc.Document, Settings.Load()));
            uidoc.RefreshActiveView();
            TaskDialog.Show("UQ Builder", $"Hole preview on: {n:N0} holes.\nRed G1, orange G2, blue flange holes (both channels of each pair).\nUse Clear preview to hide them.");
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return Result.Failed;
        }
    }
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class ClearPreviewCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        HolePreview.Clear();
        data.Application.ActiveUIDocument?.RefreshActiveView();
        return Result.Succeeded;
    }
}
