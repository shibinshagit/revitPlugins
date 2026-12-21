using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ElementId = Autodesk.Revit.DB.ElementId;
using UQ.Core.Rules;
using Color = System.Windows.Media.Color;
using Level = UQ.Core.Rules.Level;

namespace UQ.Revit.UI;

/// <summary>The Check result: each fault with its rule number, message and a button to select the elements it found.</summary>
public sealed class FaultsWindow : Window
{
    public List<ElementId>? Selected { get; private set; }

    sealed record Row(string Rule, string Level, string Message, Fault Fault, Brush Colour);

    public FaultsWindow(string title, IReadOnlyList<Fault> faults, Func<Fault, List<ElementId>> resolve)
    {
        Title = title;
        Width = 920; Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var root = new DockPanel { Margin = new Thickness(18) };
        var head = new TextBlock
        {
            Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4),
            Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)),
        };
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);
        var sub = new TextBlock
        {
            Text = faults.Any(f => f.Level == Level.Error)
                ? "Errors block Release. Fix them (usually Build / Update, or a new design file) and run Check again."
                : "No errors. Warnings are listed in the release record and must be accepted at Release.",
            Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap,
        };
        DockPanel.SetDock(sub, Dock.Top);
        root.Children.Add(sub);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var select = Btn("Select in model", true);
        var close = Btn("Close", false);
        buttons.Children.Add(select);
        buttons.Children.Add(close);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        var red = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
        var amber = new SolidColorBrush(Color.FromRgb(0xB2, 0x6A, 0x00));
        var grey = new SolidColorBrush(Color.FromRgb(0x60, 0x6B, 0x78));
        var rows = faults.OrderBy(f => f.Level).ThenBy(f => f.Rule, StringComparer.Ordinal)
            .Select(f => new Row(f.Rule, f.Level.ToString(), f.Message, f, f.Level == Level.Error ? red : f.Level == Level.Warning ? amber : grey)).ToList();
        if (rows.Count == 0) rows.Add(new Row("", "", "All rules pass.", new Fault("", Level.Info, "", []), Brushes.SeaGreen));

        var list = new ListView { BorderBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB)), SelectionMode = SelectionMode.Extended };
        var gv = new GridView();
        gv.Columns.Add(Col("Rule", nameof(Row.Rule), 60));
        gv.Columns.Add(Col("Level", nameof(Row.Level), 80, coloured: true));
        gv.Columns.Add(Col("Message", nameof(Row.Message), 720));
        list.View = gv;
        list.ItemsSource = rows;
        root.Children.Add(list);

        select.Click += (_, _) =>
        {
            var ids = list.SelectedItems.Cast<Row>().SelectMany(r => resolve(r.Fault)).Distinct().ToList();
            if (ids.Count == 0) { MessageBox.Show(this, "The selected faults point at no model element.", "UQ Builder"); return; }
            Selected = ids;
            DialogResult = true;
        };
        list.MouseDoubleClick += (_, _) => select.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        close.Click += (_, _) => DialogResult = false;
        Content = root;
    }

    static GridViewColumn Col(string header, string path, double width, bool coloured = false)
    {
        var tb = new FrameworkElementFactory(typeof(TextBlock));
        tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(path));
        tb.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        if (coloured)
        {
            tb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(Row.Colour)));
            tb.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        }
        return new GridViewColumn { Header = header, Width = width, CellTemplate = new DataTemplate { VisualTree = tb } };
    }

    internal static Button Btn(string text, bool primary) => new()
    {
        Content = text, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(8, 0, 0, 0), MinWidth = 110,
        Background = primary ? new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)) : Brushes.White,
        Foreground = primary ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB)),
    };
}
