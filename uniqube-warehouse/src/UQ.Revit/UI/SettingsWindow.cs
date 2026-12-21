using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UQ.Revit.UI;

/// <summary>Paths and production options.</summary>
public sealed class SettingsWindow : Window
{
    public SettingsWindow(Settings s)
    {
        Title = "UQ Builder settings";
        Width = 640; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var p = new StackPanel { Margin = new Thickness(20) };
        p.Children.Add(new TextBlock { Text = "UQ Builder settings", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) });

        TextBox Path(string label, string hint, string value, bool folder)
        {
            p.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2) });
            var row = new DockPanel();
            var browse = FaultsWindow.Btn("Browse…", false);
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            var tb = new TextBox { Text = value, Padding = new Thickness(6, 4, 6, 4) };
            row.Children.Add(tb);
            browse.Click += (_, _) =>
            {
                if (folder)
                {
                    var d = new Microsoft.Win32.OpenFolderDialog { Title = label };
                    if (d.ShowDialog(this) == true) tb.Text = d.FolderName;
                }
                else
                {
                    var d = new Microsoft.Win32.OpenFileDialog { Title = label, Filter = "catalogue.json|*.json" };
                    if (d.ShowDialog(this) == true) tb.Text = d.FileName;
                }
            };
            p.Children.Add(row);
            p.Children.Add(new TextBlock { Text = hint, Foreground = Brushes.DimGray, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return tb;
        }

        var release = Path("Release folder", "Blank: \"UQ Releases\" next to the project file. Each release goes to <Job>_R<nn>; earlier releases are never overwritten.", s.ReleaseRoot, true);
        var line = Path("Line network folder", "Optional. After a release the production files in cnc/ are copied here for the Hener line.", s.LineFolder, true);
        var cat = Path("Plate catalogue", "Blank: the catalogue installed with UQ Builder.", s.CataloguePath, false);

        CheckBox Box(string text, bool value)
        {
            var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 10, 0, 0) };
            p.Children.Add(c);
            return c;
        }
        var export = Box("Export job: longest piece 11.9 m (local jobs 13.0 m)", s.ExportJob);
        var secondary = Box("Place gable members, purlins and girts (provisional until the M1 rules)", s.PlaceSecondary);
        var ifc = Box("Write the IFC 4 coordination model into model/ at release", s.ReleaseIfc);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var ok = FaultsWindow.Btn("Save", true);
        var cancel = FaultsWindow.Btn("Cancel", false);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        p.Children.Add(buttons);
        ok.Click += (_, _) =>
        {
            s.ReleaseRoot = release.Text.Trim();
            s.LineFolder = line.Text.Trim();
            s.CataloguePath = cat.Text.Trim();
            s.ExportJob = export.IsChecked == true;
            s.PlaceSecondary = secondary.IsChecked == true;
            s.ReleaseIfc = ifc.IsChecked == true;
            DialogResult = true;
        };
        cancel.Click += (_, _) => DialogResult = false;
        Content = p;
    }
}
