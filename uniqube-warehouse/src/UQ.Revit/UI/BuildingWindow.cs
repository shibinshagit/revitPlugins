using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UQ.Core.Design;
using Color = System.Windows.Media.Color;

namespace UQ.Revit.UI;

/// <summary>The building dimensions; shows what will be generated while the values are typed.</summary>
public sealed class BuildingWindow : Window
{
    public BuildingInput? Input { get; private set; }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(0x11, 0x18, 0x27));
    static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
    static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0xE5, 0xE7, 0xEB));

    readonly TextBox _job, _span, _length, _bay, _eave, _wind;
    readonly ComboBox _spans, _exposure;
    readonly TextBlock _summary, _sections, _errors;
    readonly Button _ok;

    public BuildingWindow(BuildingInput start, bool replacesDesign)
    {
        Title = "UQ Builder: new building";
        Width = 860; SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock { Text = "New building", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Ink });
        root.Children.Add(new TextBlock
        {
            Text = "Type the building dimensions. UQ Builder generates the frames, gables, purlins, girts, plates and bases.",
            Foreground = Muted, Margin = new Thickness(0, 2, 0, 16), TextWrapping = TextWrapping.Wrap,
        });

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(cols);

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        Grid.SetColumn(form, 0);
        cols.Children.Add(form);

        int row = 0;
        T Field<T>(string label, T control, string unit) where T : Control
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink, Margin = new Thickness(0, 5, 8, 5) };
            Grid.SetRow(l, row); form.Children.Add(l);
            control.Margin = new Thickness(0, 5, 0, 5);
            control.Padding = new Thickness(6, 4, 6, 4);
            Grid.SetRow(control, row); Grid.SetColumn(control, 1); form.Children.Add(control);
            var u = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, Foreground = Muted, Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetRow(u, row); Grid.SetColumn(u, 2); form.Children.Add(u);
            row++;
            return control;
        }
        TextBox Num(double v) => new() { Text = v.ToString("0.###", Inv) };

        _job = Field("Job number", new TextBox { Text = start.Job }, "");
        _spans = Field("Number of spans", new ComboBox { ItemsSource = Enumerable.Range(1, 6).ToList(), SelectedItem = start.NSpans }, "");
        _span = Field("Span width", Num(start.SpanM), "m");
        _length = Field("Building length", Num(start.LengthM), "m");
        _bay = Field("Bay spacing", Num(start.BayM), "m");
        _eave = Field("Eave height", Num(start.EaveM), "m");
        _wind = Field("Wind speed", Num(start.WindSpeed), "m/s");
        _exposure = Field("Exposure", new ComboBox { ItemsSource = new[] { "B", "C", "D" }, SelectedItem = start.Exposure }, "");
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var fixedNote = new TextBlock
        {
            Text = "Roof slope 10°, pinned bases, purlins ≤ 1.6 m, girts ≤ 2.0 m, gable posts ≤ 3.0 m (UNIQUBE standard).",
            Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
        };
        Grid.SetRow(fixedNote, row); Grid.SetColumnSpan(fixedNote, 3); form.Children.Add(fixedNote);

        var card = new Border
        {
            BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xFA, 0xFB)), Padding = new Thickness(16),
        };
        Grid.SetColumn(card, 2);
        cols.Children.Add(card);
        var right = new StackPanel();
        card.Child = right;
        right.Children.Add(new TextBlock { Text = "What will be generated", FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 0, 0, 8) });
        _summary = new TextBlock { Foreground = Ink, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        right.Children.Add(_summary);
        right.Children.Add(new TextBlock { Text = "Sections (preliminary)", FontWeight = FontWeights.SemiBold, Foreground = Ink, Margin = new Thickness(0, 12, 0, 6) });
        _sections = new TextBlock { Foreground = Ink, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        right.Children.Add(_sections);
        _errors = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        right.Children.Add(_errors);

        root.Children.Add(new Border
        {
            Margin = new Thickness(0, 16, 0, 0), Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromRgb(0xFF, 0xF7, 0xE6)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xC2, 0x6B)), BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x7A, 0x4B, 0x00)),
                Text = "Preliminary: the sections come from the closest UNIQUBE reference design; the building is not designed. " +
                       "Model, quantities, bolt and plate lists are available now. Release and CNC files unlock when the design tool's design file " +
                       "for this building is brought in with Import design." + (replacesDesign ? "\n\nThis replaces the building already in this model." : ""),
            },
        });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        _ok = FaultsWindow.Btn("Generate building", true);
        var cancel = FaultsWindow.Btn("Cancel", false);
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;

        foreach (var tb in new[] { _job, _span, _length, _bay, _eave, _wind }) tb.TextChanged += (_, _) => Refresh();
        _spans.SelectionChanged += (_, _) => Refresh();
        _exposure.SelectionChanged += (_, _) => Refresh();
        _ok.Click += (_, _) => { if (Read() is { } i && Preliminary.Validate(i).Count == 0) { Input = i; DialogResult = true; } };
        cancel.Click += (_, _) => DialogResult = false;
        Loaded += (_, _) => { Refresh(); _span.Focus(); _span.SelectAll(); };
    }

    BuildingInput? Read()
    {
        static double? N(TextBox t) => double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, Inv, out var v) ? v : null;
        if (N(_span) is not { } span || N(_length) is not { } length || N(_bay) is not { } bay || N(_eave) is not { } eave || N(_wind) is not { } wind)
            return null;
        return new BuildingInput(_job.Text.Trim().ToUpperInvariant(), (int)(_spans.SelectedItem ?? 1), span, length, bay, eave, wind,
            (string)(_exposure.SelectedItem ?? "C"));
    }

    void Refresh()
    {
        var i = Read();
        if (i is null) { Show("Type numbers in every field (metres)."); return; }
        var faults = Preliminary.Validate(i);
        if (faults.Count > 0) { Show(string.Join("\n", faults.Select(f => "• " + f))); return; }
        try
        {
            var r = Preliminary.Generate(i);
            var d = r.Design;
            string F(double x) => x.ToString("0.##", Inv);
            _summary.Text =
                $"{d.NSpans} × {F(d.SpanM)} m = {F(d.BM)} m wide, {F(d.LengthM)} m long\n" +
                $"Eave {F(d.EaveM)} m, ridge {F(d.RidgeM)} m\n" +
                $"{d.FrameLines} frame lines: 2 gables, {d.NEnd} end-zone frames, {d.NInt} interior frames\n" +
                $"{d.NPurlins} purlins per rafter at {F(d.PurlinSpacingM * 1000)} mm\n" +
                $"{d.GirtsM.Count} girt rows, {d.GablePosts.Count} gable posts per gable\n" +
                $"Knee struts {F(d.KneeColM)} m, {d.BracedBays} braced bay(s) per end";
            string S(string k) => d.Sel.TryGetValue(k, out var s) ? s.Short : "–";
            _sections.Text =
                $"Columns {S("int_colExt")}" + (d.NSpans > 1 ? $", valley columns {S("int_colInt")}" : "") + "\n" +
                $"Rafters {S("int_raf")}\n" +
                $"Gable posts {S("post")}, gable rafters {S("gableRaf")}, corners {S("corner")}\n" +
                $"Purlins {S("purlinI")}, girts {S("girt")}\n" +
                string.Join("\n", r.Notes);
            _errors.Text = "";
            _ok.IsEnabled = true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
        {
            Show(ex.Message);
        }
    }

    void Show(string error)
    {
        _summary.Text = "";
        _sections.Text = "";
        _errors.Text = error;
        _ok.IsEnabled = false;
    }
}
