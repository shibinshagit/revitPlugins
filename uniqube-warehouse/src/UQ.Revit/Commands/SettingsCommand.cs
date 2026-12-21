using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Revit.UI;

namespace UQ.Revit.Commands;

[Transaction(TransactionMode.ReadOnly)]
public sealed class SettingsCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var s = Settings.Load();
        var win = new SettingsWindow(s);
        new System.Windows.Interop.WindowInteropHelper(win).Owner = data.Application.MainWindowHandle;
        if (win.ShowDialog() != true) return Result.Cancelled;
        s.Save();
        return Result.Succeeded;
    }
}
