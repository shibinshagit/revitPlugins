using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using UQ.Core.Analysis;
using UQ.Core.Design;
using UQ.Core.Export;
using UQ.Core.Model;
using UQ.Core.Rules;
using UQ.Revit.Commands;
using Level = UQ.Core.Rules.Level;
using RevitId = Autodesk.Revit.DB.ElementId;

namespace UQ.Revit.UI;

/// <summary>The warehouse plug-in in one window, step by step: client data → design → Revit model → rule check → drawings →
/// CNC file → production → site. Every step works on the open model; nothing is uploaded or imported.</summary>
public sealed class WarehouseWindow : Window
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string[] Steps = ["Client data", "Design", "Revit model", "Rule check", "Drawings", "CNC file", "Production", "Site"];
    static readonly (string Title, string Text)[] Captions =
    [
        ("Client data", "Plan and elevation become one project form: span, length, eave, pitch, bay and wind."),
        ("Design", "The design tool sizes every member and joint to the codes and writes one design file."),
        ("Revit model", "UQ Builder reads the design file and places every frame, purlin, girt, plate and bolt. No manual modelling."),
        ("Rule check", "19 rules run on the model. Release stays locked until every one passes."),
        ("Drawings and schedules", "Assembly sheets, shop drawings and schedules come from the same model, so they always match."),
        ("CNC file", "One release folder: the line files, plate DXFs, lists and the UNIQUBE OS hand-off, read back and checked."),
        ("Production", "The line feeds, punches, roll-forms and cuts every piece straight from the file, then labels and stacks it."),
        ("Site", "Marked bundles arrive in erection order and bolt together. Every piece traces back to the model."),
    ];

    static readonly (string Rule, string Text)[] Rules =
    [
        ("R01", "Every member end closed by a catalogue joint"), ("R02", "Web holes on gauge lines G0, G1, G2"),
        ("R03", "Flange holes on GF, slot S18×30"), ("R04", "Hole spacing 48 mm minimum"), ("R05", "Hole to a cut end 35 mm minimum"),
        ("R06", "200 holes per piece maximum"), ("R07", "Piece length 600 to 13,000 mm"), ("R08", "Stitches at 600 mm or less"),
        ("R09", "Knee length K to the minimum"), ("R10", "G1 only at knee points"), ("R11", "Plates and packers 10 mm clear"),
        ("R12", "Plate marks from the catalogue"), ("R13", "L and R channels for every pair"), ("R14", "Model matches the design file"),
        ("R15", "Joint utilisation 1.00 maximum"), ("R16", "Every element has a UQ id"), ("R17", "Short members listed"),
        ("R18", "No edits since the last check"), ("R19", "Flange slots 50 mm clear of G2 bolts"),
    ];

    readonly Workflow _wf;
    int _step, _reached;
    readonly Grid _rail = new();
    readonly Border _body = new();
    readonly Border _overlay;
    readonly TextBlock _overlayText = Theme.T("", 15, Theme.Ink, FontWeights.SemiBold);
    readonly TextBlock _capStep = Theme.Caps("", Theme.Accent), _capTitle = Theme.T("", 24, Theme.Ink, FontWeights.SemiBold), _capText = Theme.T("", 13.5, Theme.Muted);
    readonly TextBlock _jobChip = Theme.T("", 12, Theme.Muted);
    readonly Button _back = Theme.Btn("← Back"), _next = Theme.Btn("Next →", true);

    EngineResult? _er;
    Dictionary<string, JsonObject> _diagrams = [];
    Workflow.BuildReport? _build;
    List<string> _buildLines = [];
    Workflow.CheckReport? _check;
    Drawings.Result? _drawings;
    ReleaseCommand.Outcome? _release;
    ProductionLogCommand.Summary? _prodLog;
    DispatcherTimer? _timer;
    readonly HashSet<int> _autoRan = [];

    /// <summary>The 3D view to open when the window closes.</summary>
    public RevitId? OpenView { get; private set; }

    public WarehouseWindow(Workflow wf)
    {
        _wf = wf;
        Title = "UNIQUBE · Sigma warehouse system";
        Width = 1360; Height = 860; MinWidth = 1180; MinHeight = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Theme.Bg;
        FontFamily = Theme.Ui;
        FontSize = 13;
        Foreground = Theme.Ink;
        Resources.MergedDictionaries.Add(Theme.Resources);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var root = new Grid { Margin = new Thickness(28, 18, 28, 18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // header: brand left, step rail right
        var head = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var settings = new Button { Content = "Settings", Style = (Style)Theme.Resources["Tab"], Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            ToolTip = $"Release folder, line folder, catalogue and production options  ·  UQ Builder {App.Version}" };
        settings.Click += (_, _) =>
        {
            var s = Settings.Load();
            var w = new SettingsWindow(s) { Owner = this };
            if (w.ShowDialog() == true) { s.Save(); _wf.ReloadSettings(); }
        };
        head.Children.Add(At(settings, 2));
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new TextBlock { Text = "U N I Q U B E", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Theme.Ink, VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(Theme.Caps("   Sigma warehouse system", Theme.Dim));
        var brandCol = new StackPanel();
        brandCol.Children.Add(brand);
        brandCol.Children.Add(_jobChip);
        head.Children.Add(brandCol);
        _rail.Margin = new Thickness(60, 0, 0, 0);
        Grid.SetColumn(_rail, 1);
        head.Children.Add(_rail);
        root.Children.Add(head);

        _overlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC8, 0x0E, 0x16, 0x20)), Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(8),
            Child = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Children = { _overlayText, new ProgressBar { IsIndeterminate = true, Height = 4, Width = 320, Margin = new Thickness(0, 14, 0, 0), Foreground = Theme.Accent, Background = Theme.Field, BorderThickness = new Thickness(0) } },
            },
        };
        var bodyHost = new Grid();
        bodyHost.Children.Add(_body);
        bodyHost.Children.Add(_overlay);
        Grid.SetRow(bodyHost, 1);
        root.Children.Add(bodyHost);

        // caption + navigation
        var foot = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cap = new StackPanel();
        cap.Children.Add(new Border { Height = 1, Background = Theme.CardBorder, Margin = new Thickness(0, 0, 0, 12) });
        cap.Children.Add(_capStep);
        var capLine = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        capLine.Children.Add(_capTitle);
        _capText.Margin = new Thickness(16, 6, 0, 0);
        capLine.Children.Add(_capText);
        cap.Children.Add(capLine);
        foot.Children.Add(cap);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16, 0, 0, 2) };
        _back.Margin = new Thickness(0, 0, 10, 0);
        _back.Click += (_, _) => Go(_step - 1);
        _next.Click += (_, _) => { if (_step == 7) Finish(); else Go(_step + 1); };
        nav.Children.Add(_back);
        nav.Children.Add(_next);
        Grid.SetColumn(nav, 1);
        foot.Children.Add(nav);
        Grid.SetRow(foot, 2);
        root.Children.Add(foot);
        Content = root;

        Closed += (_, _) => _timer?.Stop();
        Prefill();
        Go(0);
    }

    // ───────────────────────── navigation ─────────────────────────

    void Go(int k)
    {
        if (k < 0 || k > 7 || k > _reached) return;
        _timer?.Stop();
        _step = k;
        Rail();
        _capStep.Text = $"STEP {k + 1} OF 8";
        _capTitle.Text = Captions[k].Title;
        _capText.Text = Captions[k].Text;
        _jobChip.Text = _er is null ? "" : $"{_er.Input.Job}  ·  {(_er.Passes ? "design passes" : "design fails")}{(_build is null ? "" : "  ·  model built")}{(_release is null ? "" : $"  ·  {_release.Rev} released")}";
        _back.IsEnabled = k > 0;
        _next.Content = k == 7 ? "Finish · open 3D view" : "Next →";
        _next.IsEnabled = k == 7 || k + 1 <= _reached;
        _body.Child = k switch
        {
            0 => ClientPage(),
            1 => DesignPage(),
            2 => ModelPage(),
            3 => CheckPage(),
            4 => DrawingsPage(),
            5 => CncPage(),
            6 => ProductionPage(),
            _ => SitePage(),
        };
        // each model step runs by itself once when it opens; after a failure it waits for its button
        if (k == 2 && _build is null && _autoRan.Add(2)) Later(DoBuild);
        if (k == 3 && _check is null && _autoRan.Add(3)) Later(DoCheck);
        if (k == 4 && _drawings is null && _autoRan.Add(4)) Later(DoDrawings);
    }

    void Rail()
    {
        _rail.Children.Clear();
        _rail.ColumnDefinitions.Clear();
        for (int k = 0; k < 8; k++) _rail.ColumnDefinitions.Add(new ColumnDefinition());
        var line = new Border { Height = 1.5, Background = Theme.CardBorder, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(40, 7, 40, 0) };
        Grid.SetColumnSpan(line, 8);
        _rail.Children.Add(line);
        for (int k = 0; k < 8; k++)
        {
            int idx = k;
            bool current = k == _step, open = k <= _reached;
            var dot = new Border
            {
                Width = current ? 15 : 11, Height = current ? 15 : 11, CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Center,
                Background = current ? Theme.Accent : open ? new SolidColorBrush(Color.FromRgb(0x26, 0x7F, 0xAE)) : Theme.Bg,
                BorderBrush = open ? Theme.Accent : Theme.Dim, BorderThickness = new Thickness(1.5), Margin = new Thickness(0, current ? 0 : 2, 0, current ? 0 : 2),
            };
            var label = Theme.T(Steps[k], 11.5, current ? Theme.Ink : open ? Theme.Muted : Theme.Dim, current ? FontWeights.SemiBold : FontWeights.Normal, new Thickness(0, 6, 0, 0));
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var cell = new StackPanel { Background = Brushes.Transparent, Cursor = open ? System.Windows.Input.Cursors.Hand : null };
            cell.Children.Add(dot);
            cell.Children.Add(label);
            cell.MouseLeftButtonUp += (_, _) => Go(idx);
            Grid.SetColumn(cell, k);
            _rail.Children.Add(cell);
        }
    }

    void Later(Action a) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, a);

    void Busy(string? text)
    {
        _overlayText.Text = text ?? "";
        _overlay.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _back.IsEnabled = text is null && _step > 0;
        _next.IsEnabled = text is null && (_step == 7 || _step + 1 <= _reached);
        // paint the overlay before a long model step blocks the UI thread
        if (text is not null) Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    void Fail(string title, Exception ex)
    {
        switch (ex)
        {
            case Refusal r: CommandBase.Show($"{title}: refused", r.Message, r.Detail); break;
            case RuleViolationException v: CommandBase.Show($"{title}: refused", v.Message.Split('\n')[0], string.Join("\n", v.Faults.Take(40).Select(f => f.ToString()))); break;
            default: CommandBase.Show($"{title}: failed", ex.Message, "Nothing was changed by this step.\n\n" + ex); break;
        }
    }

    void Finish()
    {
        OpenView = _build?.View3D;
        DialogResult = true;
    }

    // ───────────────────────── layout helpers ─────────────────────────

    static Grid Columns(params double[] stars)
    {
        var g = new Grid();
        foreach (var s in stars)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = s > 0 ? new GridLength(s, GridUnitType.Star) : s == 0 ? GridLength.Auto : new GridLength(-s) });
        return g;
    }

    static T At<T>(T e, int col, int row = 0) where T : UIElement
    {
        Grid.SetColumn(e, col);
        Grid.SetRow(e, row);
        return e;
    }

    static FrameworkElement Header(string title, string sub, UIElement? right = null)
    {
        var g = Columns(1, 0);
        var s = new StackPanel();
        s.Children.Add(Theme.T(title, 17, Theme.Ink, FontWeights.SemiBold));
        if (sub.Length > 0) s.Children.Add(Theme.T(sub, 12, Theme.Muted, margin: new Thickness(0, 3, 0, 0)));
        g.Children.Add(s);
        if (right is not null) g.Children.Add(At(right, 1));
        g.Margin = new Thickness(0, 0, 0, 14);
        return g;
    }

    static Grid KeyValue(string k, string v, Brush? vb = null, bool mono = true)
    {
        var g = Columns(1, 0);
        g.Margin = new Thickness(0, 4, 0, 4);
        g.Children.Add(Theme.T(k, 12.5, Theme.Ink));
        var t = Theme.T(v, 12.5, vb ?? Theme.Ink, FontWeights.SemiBold);
        if (mono) t.FontFamily = Theme.Mono;
        t.TextWrapping = TextWrapping.NoWrap;
        g.Children.Add(At(t, 1));
        return g;
    }

    static Border Banner(bool ok, string text) => new()
    {
        Background = new SolidColorBrush(ok ? Color.FromArgb(0x22, 0x3D, 0xD6, 0x8C) : Color.FromArgb(0x22, 0xF0, 0x5A, 0x5A)),
        BorderBrush = ok ? Theme.Green : Theme.Red, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
        Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12),
        Child = Theme.T((ok ? "✓  " : "✕  ") + text, 13, ok ? Theme.Green : Theme.Red, FontWeights.SemiBold),
    };

    static Border Chip(string text) => new()
    {
        Background = Theme.Field, BorderBrush = Theme.CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
        Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 8, 0),
        Child = new TextBlock { Text = text, FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Accent },
    };

    static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    static string Short(string id)
    {
        try { return id.Length > 0 && Section.TryParseId(id, out _, out _, out _, out _) ? DesignInput.SectionOf(id).Short : id; }
        catch (InvalidDataException) { return id; }
    }

    // ───────────────────────── step 1: client data ─────────────────────────

    FrameworkElement? _clientPage;
    readonly ClientDrawing _drawing = new();
    readonly TextBox _project = new(), _client = new(), _site = new(), _job = new(), _span = new(), _length = new(), _bay = new(), _eave = new(), _wind = new();
    readonly TextBox _roofDead = new(), _collateral = new(), _roofLive = new(), _wallDead = new(), _sds = new(), _fy = new();
    readonly ComboBox _spans = new(), _knee = new(), _exposure = new(), _enclosure = new(), _braced = new();
    readonly Dictionary<string, ComboBox> _locks = [];
    readonly TextBlock _formErrors = Theme.T("", 12, Theme.Red);
    readonly TextBlock _designLog = new() { FontFamily = Theme.Mono, FontSize = 11, Foreground = Theme.Muted, TextWrapping = TextWrapping.Wrap };
    readonly Button _run = Theme.Btn("Run design →", true);

    static readonly (string Label, string[] Keys, string Group)[] LockGroups =
    [
        ("Columns", ["int_colExt", "end_colExt", "int_colInt", "end_colInt"], "colExt"),
        ("Rafters", ["int_raf", "end_raf"], "raf"),
        ("Purlins", ["purlinI", "purlinE"], "purlinI"),
        ("Girts", ["girt"], "girt"),
    ];

    void Prefill()
    {
        foreach (var n in Enumerable.Range(1, 6)) _spans.Items.Add(n.ToString(Inv));
        foreach (var k in new[] { "Auto (UNIQUBE standard)", "1.0 m", "1.5 m", "2.0 m", "2.5 m" }) _knee.Items.Add(k);
        foreach (var x in new[] { "B", "C", "D" }) _exposure.Items.Add(x);
        foreach (var x in new[] { "enclosed", "partially enclosed", "open" }) _enclosure.Items.Add(x);
        foreach (var x in new[] { "Auto", "1", "2", "3", "4" }) _braced.Items.Add(x);
        foreach (var (label, _, group) in LockGroups)
        {
            var cb = new ComboBox();
            cb.Items.Add(new ComboBoxItem { Content = "Auto (lightest passing)", Tag = "" });
            foreach (var s in Engine.Candidates(group)) cb.Items.Add(new ComboBoxItem { Content = $"{s.Short}   ·   {s.MassPerMetre:0.00} kg/m", Tag = s.Id });
            cb.SelectedIndex = 0;
            _locks[label] = cb;
        }

        var i = new DesignInput { Job = DefaultJob() };
        string project = "Storage warehouse", client = "", site = "";
        var stored = Session.HasDesign(_wf.Doc) ? Session.StoredDesign(_wf.Doc) : null;
        if (stored is { IsEngine: true })
        {
            i = DesignInput.FromDesignFile(stored.Root, stored.Job, false);
            var inp = stored.Root.GetProperty("inp");
            string S(string k) => inp.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : "";
            project = S("project"); client = S("client"); site = S("site");
        }
        _project.Text = project; _client.Text = client; _site.Text = site; _job.Text = i.Job;
        _spans.SelectedIndex = Math.Clamp(i.NSpans, 1, 6) - 1;
        _span.Text = F(i.Span); _length.Text = F(i.Length); _bay.Text = F(i.Bay); _eave.Text = F(i.Eave); _wind.Text = F(i.V);
        _knee.SelectedIndex = i.Knee switch { <= 0 => 0, < 1.25 => 1, < 1.75 => 2, < 2.25 => 3, _ => 4 };
        _exposure.SelectedItem = i.Exposure;
        _enclosure.SelectedItem = i.Enclosure is "partially enclosed" or "open" ? i.Enclosure : "enclosed";
        _braced.SelectedIndex = Math.Clamp(i.BracedBays, 0, 4);
        _roofDead.Text = F(i.RoofDead); _collateral.Text = F(i.Collateral); _roofLive.Text = F(i.RoofLive); _wallDead.Text = F(i.WallDead);
        _sds.Text = F(i.SDS); _fy.Text = F(i.Fy);
    }

    static string F(double v) => v.ToString("0.###", Inv);

    string DefaultJob()
    {
        string job = SharedParams.Get(_wf.Doc.ProjectInformation, "UQ_JobNo");
        if (job.Length > 0) return job;
        string n = new(_wf.Doc.Title.Where(char.IsLetterOrDigit).ToArray());
        return n.Length is > 0 and <= 12 ? n.ToUpperInvariant() : "QW1";
    }

    DesignInput? ReadInput(List<string> errors)
    {
        double Num(TextBox t, string name)
        {
            if (double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, Inv, out var v)) { t.BorderBrush = null; t.ClearValue(Control.BorderBrushProperty); return v; }
            errors.Add($"{name}: enter a number");
            t.BorderBrush = Theme.Red;
            return double.NaN;
        }
        var locks = new Dictionary<string, string>();
        foreach (var (label, keys, _) in LockGroups)
            if (_locks[label].SelectedItem is ComboBoxItem { Tag: string id } && id.Length > 0)
                foreach (var k in keys) locks[k] = id;
        var i = new DesignInput
        {
            Job = _job.Text.Trim(), Project = _project.Text.Trim(), Client = _client.Text.Trim(), Site = _site.Text.Trim(),
            NSpans = _spans.SelectedIndex + 1, Span = Num(_span, "Span"), Length = Num(_length, "Length"), Bay = Num(_bay, "Frame spacing"),
            Eave = Num(_eave, "Eave height"), V = Num(_wind, "Wind speed"),
            Knee = _knee.SelectedIndex switch { 1 => 1.0, 2 => 1.5, 3 => 2.0, 4 => 2.5, _ => 0 },
            Exposure = (string)_exposure.SelectedItem, Enclosure = (string)_enclosure.SelectedItem, BracedBays = Math.Max(0, _braced.SelectedIndex),
            RoofDead = Num(_roofDead, "Roof dead"), Collateral = Num(_collateral, "Collateral"), RoofLive = Num(_roofLive, "Roof live"),
            WallDead = Num(_wallDead, "Wall dead"), SDS = Num(_sds, "SDS"), Fy = Num(_fy, "Fy"),
            Locks = locks,
        };
        if (errors.Count > 0) return null;
        errors.AddRange(Engine.Validate(i));
        return errors.Count > 0 ? null : i;
    }

    void Redraw()
    {
        var errs = new List<string>();
        var i = ReadInput(errs);
        _formErrors.Text = string.Join("\n", errs);
        _run.IsEnabled = i is not null;
        if (i is not null) _drawing.Show(i, Engine.KneeFor(i, 300));
    }

    FrameworkElement ClientPage()
    {
        if (_clientPage is not null) { Redraw(); return _clientPage; }
        var g = Columns(1.25, -20, 1);
        var paper = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = _drawing, Background = Theme.Paper };
        g.Children.Add(paper);

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        form.ColumnDefinitions.Add(new ColumnDefinition());
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        int row = 0;
        void Field(string label, FrameworkElement c, string unit = "", string tip = "")
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            form.Children.Add(At(Theme.T(label, 13, Theme.Ink, margin: new Thickness(0, 5, 10, 5)), 0, row));
            c.Margin = new Thickness(0, 4, 0, 4);
            if (tip.Length > 0) c.ToolTip = tip;
            form.Children.Add(At(c, 1, row));
            if (unit.Length > 0) form.Children.Add(At(Theme.T(unit, 12, Theme.Muted, margin: new Thickness(8, 0, 0, 0)), 2, row));
            row++;
        }
        void Section(string caption)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var c = Theme.Caps(caption, Theme.Accent, new Thickness(0, 14, 0, 4));
            Grid.SetColumnSpan(c, 3);
            form.Children.Add(At(c, 0, row++));
        }
        TextBox Ro(string text) => new() { Text = text, IsReadOnly = true, Focusable = false };

        Section("Project");
        Field("Project", _project);
        Field("Client", _client);
        Field("Site", _site);
        Field("Job number", _job, "", "Letters and digits; used in every mark, file and sheet number");
        Section("Building");
        Field("Spans", _spans, "", "Spans side by side (valley columns between)");
        Field("Span", _span, "m", "12 to 24 m per span");
        Field("Length", _length, "m");
        Field("Frame spacing", _bay, "m", "1.5 to 3.0 m; the length is split into equal bays");
        Field("Eave height", _eave, "m", "6 to 10 m");
        Field("Roof pitch", Ro("10°"), "", "UNIQUBE standard pitch (v1)");
        Field("Knee length", _knee, "", "Auto: 1.0 m to 12 m spans, 1.5 m to 18 m, 2.5 m beyond, never under the depth minimum");
        Section("Wind and codes");
        Field("Wind", _wind, "m/s", "Basic wind speed, ASCE 7-16");
        Field("Exposure", _exposure);
        Field("Enclosure", _enclosure);
        Field("Codes", Ro(Engine.Basis));
        Section("Loads and material");
        Field("Roof dead", _roofDead, "kN/m²");
        Field("Collateral", _collateral, "kN/m²");
        Field("Roof live", _roofLive, "kN/m²");
        Field("Wall dead", _wallDead, "kN/m²");
        Field("Seismic SDS", _sds, "g");
        Field("Steel Fy", _fy, "MPa");
        Field("Braced bays", _braced, "", "Per side; Auto adds bays until the rods stay at M30 or less");
        Section("Sections (optional locks)");
        foreach (var (label, _, _) in LockGroups) Field(label, _locks[label], "", "Auto lets the engine choose the lightest section that passes");

        foreach (var t in new[] { _project, _span, _length, _bay, _eave, _wind, _roofDead, _collateral, _roofLive, _wallDead, _sds, _fy, _job }) t.TextChanged += (_, _) => Redraw();
        foreach (var c in new[] { _spans, _knee, _exposure, _enclosure, _braced }) c.SelectionChanged += (_, _) => Redraw();

        _run.Click += async (_, _) => await RunDesign();
        _run.HorizontalAlignment = HorizontalAlignment.Stretch;
        _run.Margin = new Thickness(0, 12, 0, 0);

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.Children.Add(Header("Project form", "UQ design tool  ·  every input the engineer needs, nothing to upload"));
        right.Children.Add(At(Scroll(new Border { Padding = new Thickness(0, 0, 10, 0), Child = form }), 0, 1));
        var bottom = new StackPanel();
        bottom.Children.Add(_formErrors);
        bottom.Children.Add(_run);
        bottom.Children.Add(new Border { MaxHeight = 70, Margin = new Thickness(0, 8, 0, 0), Child = _designLog });
        right.Children.Add(At(bottom, 0, 2));
        g.Children.Add(At(Theme.CardOf(right, 20), 2));
        _clientPage = g;
        Redraw();
        return g;
    }

    async Task RunDesign()
    {
        var errs = new List<string>();
        var input = ReadInput(errs);
        if (input is null) { _formErrors.Text = string.Join("\n", errs); return; }
        var lines = new List<string>();
        void Progress(string s) => Dispatcher.BeginInvoke(() =>
        {
            lines.Add(s);
            _designLog.Text = string.Join("\n", lines.TakeLast(4));
            _overlayText.Text = "Designing  ·  " + (s.Length > 90 ? s[..90] + "…" : s);
        });
        Busy("Designing to ASCE 7-16, AISI S100-16 and AISC 360-16 …");
        try
        {
            var er = await Task.Run(() => Engine.Run(input, Progress));
            var diagrams = await Task.Run(() => er.Frames.ToDictionary(kv => kv.Key, kv => Engine.Diagram(kv.Value)));
            _er = er;
            _diagrams = diagrams;
            _build = null; _check = null; _drawings = null; _release = null; _prodLog = null;
            _autoRan.Clear();
            _reached = 1;
            Busy(null);
            Go(1);
        }
        catch (Exception ex)
        {
            Busy(null);
            Fail("Design", ex);
        }
    }

    // ───────────────────────── step 2: design ─────────────────────────

    string _frameKind = "int";

    FrameworkElement DesignPage()
    {
        var er = _er!;
        var g = Columns(1.1, -20, 1);

        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var toggle = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (k, name) in new[] { ("int", "Interior"), ("end", "End-zone") })
        {
            var b = new Button { Content = name, Style = (Style)Theme.Resources["Tab"], Margin = new Thickness(6, 0, 0, 0) };
            if (k == _frameKind) { b.BorderBrush = Theme.Accent; b.Foreground = Theme.Accent; }
            b.Click += (_, _) => { _frameKind = k; Go(1); };
            toggle.Children.Add(b);
        }
        var geo = er.Geo;
        left.Children.Add(Header($"{(_frameKind == "int" ? "Interior" : "End-zone")} portal frame  ·  {er.Input.Job}",
            $"{F(geo.Span)} m span  ·  {F(geo.He)} m eave  ·  10° roof  ·  K = {F(geo.K)} m knee struts  ·  {(er.Input.SecondOrder ? "second-order" : "first-order")} analysis", toggle));
        var diagram = new FrameDiagram();
        diagram.Show(_diagrams.GetValueOrDefault(_frameKind), "Dead + collateral + roof live", $"Wind {F(er.Input.V)} m/s");
        left.Children.Add(At(diagram, 0, 1));
        g.Children.Add(Theme.CardOf(left, 20));

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.Children.Add(Header("Member and joint checks", "utilisation, worst load case  ·  " + Engine.Basis));
        var top = new StackPanel();
        top.Children.Add(Banner(er.Passes, er.Passes ? "All utilisations ≤ 1.00  ·  design passes" : $"{er.Fails.Count} check(s) over 1.00  ·  change the inputs or unlock the sections"));
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        chips.Children.Add(Chip($"fd_{er.Input.Job}.json"));
        chips.Children.Add(Chip($"steel {er.KgPerM2:0.0} kg/m² members"));
        chips.Children.Add(Chip($"{er.SteelKg / 1000:0.0} t"));
        top.Children.Add(chips);
        right.Children.Add(At(top, 0, 1));

        var list = new StackPanel();
        foreach (var grp in er.Rows.GroupBy(r => r.Group))
        {
            list.Children.Add(Theme.Caps(grp.Key, Theme.Accent, new Thickness(0, 10, 0, 4)));
            foreach (var r in grp)
            {
                var row = Columns(-190, -150, 1, -56);
                row.Margin = new Thickness(0, 3, 0, 3);
                row.ToolTip = $"{r.Combo}  ·  {r.Check}";
                row.Children.Add(Theme.T(JointName(r.Name), 12.5, Theme.Ink, FontWeights.SemiBold));
                var sec = Theme.T(Short(r.Section), 11.5, Theme.Muted);
                sec.TextWrapping = TextWrapping.NoWrap;
                row.Children.Add(At(sec, 1));
                row.Children.Add(At(Theme.Bar(r.U, 150), 2));
                var u = Theme.T(r.U.ToString("0.000", Inv), 12.5, Theme.U(r.U), FontWeights.Bold);
                u.FontFamily = Theme.Mono; u.HorizontalAlignment = HorizontalAlignment.Right;
                row.Children.Add(At(u, 3));
                list.Children.Add(row);
            }
        }
        right.Children.Add(At(Scroll(new Border { Padding = new Thickness(0, 0, 10, 0), Child = list }), 0, 2));
        var act = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var log = Theme.Btn("Design log");
        log.Margin = new Thickness(0, 0, 10, 0);
        log.Click += (_, _) => CommandBase.Show($"{er.Input.Job}: design log", $"{er.Log.Count} lines", string.Join("\n", er.Log));
        act.Children.Add(log);
        var build = Theme.Btn(er.Passes ? "Build in Revit →" : "Edit the inputs", true);
        build.Click += (_, _) =>
        {
            if (!er.Passes) { Go(0); return; }
            _reached = Math.Max(_reached, 2);
            Go(2);
        };
        act.Children.Add(build);
        right.Children.Add(At(act, 0, 3));
        g.Children.Add(At(Theme.CardOf(right, 20), 2));
        if (er.Passes) _reached = Math.Max(_reached, 2);
        _next.IsEnabled = _reached >= 2;
        return g;
    }

    static string JointName(string n) => n switch
    {
        "Joint eaveRafter" => "Eave C-03 · rafter bolts",
        "Joint eaveColumn" => "Eave C-03 · column bolts",
        "Joint ridge" => "Apex C-04 bolts",
        "Joint valley" => "Valley C-05 bolts",
        "Joint kneeEnd" => "Knee C-06/07 bolts",
        _ => n,
    };

    // ───────────────────────── step 3: Revit model ─────────────────────────

    bool _showHoles;
    string _holeMark = "";

    void DoBuild()
    {
        if (_er is null) return;
        _buildLines = [];
        Busy("Building the model in Revit: frames, purlins, girts, plates, bases and rods …");
        try
        {
            var r = _wf.Build(_er, _buildLines.Add);
            if (r is null) { Busy(null); Go(1); return; }
            _build = r;
            _check = null; _drawings = null; _release = null; _prodLog = null;
            _autoRan.Remove(3); _autoRan.Remove(4);
            _reached = Math.Max(_reached, 3);
        }
        catch (Exception ex) { Fail("Build", ex); }
        finally { Busy(null); }
        Go(2);
    }

    FrameworkElement ModelPage()
    {
        var g = Columns(-330, -20, 1);
        var b = _build?.Model;
        var left = new StackPanel();
        left.Children.Add(Theme.Caps("Build log", margin: new Thickness(0, 0, 0, 8)));
        if (_build is null || b is null)
            left.Children.Add(Theme.T("The model is built when this step opens.", 12.5, Theme.Muted));
        else
        {
            left.Children.Add(KeyValue($"Reading {Path.GetFileName(_build.DesignPath)}", "✓", Theme.Green));
            left.Children.Add(KeyValue("Frame lines", b.FrameY.Count.ToString(Inv)));
            left.Children.Add(KeyValue("Frame members (pairs)", b.Members.Count(m => m.Group == "Frames").ToString(Inv)));
            left.Children.Add(KeyValue("Purlins", b.Members.Count(m => m.Role == "PURLIN").ToString(Inv)));
            left.Children.Add(KeyValue("Girts", b.Members.Count(m => m.Role == "GIRT").ToString(Inv)));
            left.Children.Add(KeyValue("Gable members", b.Members.Count(m => m.Group == "Gables").ToString(Inv)));
            left.Children.Add(KeyValue("Braced bays", b.BracedBays.Count.ToString(Inv)));
            left.Children.Add(KeyValue("Bracing rods", b.Rods.Count.ToString(Inv), Theme.Rod));
            left.Children.Add(KeyValue("Joint and base plates", b.Joints.Count(j => j.Kind is "frame" or "base").ToString(Inv), Theme.Accent));
            left.Children.Add(KeyValue("Joint bolts M16 8.8", b.Joints.Where(j => j.Kind is "frame" or "base").Sum(j => j.Bolts).ToString("#,0", Inv), Theme.Accent));
            left.Children.Add(new Border { Height = 1, Background = Theme.CardBorder, Margin = new Thickness(0, 8, 0, 8) });
            left.Children.Add(KeyValue("Created / updated", $"{_build.Created} / {_build.Updated}"));
            left.Children.Add(KeyValue("Unchanged / deleted", $"{_build.Unchanged} / {_build.Deleted}"));
            left.Children.Add(KeyValue("Time", $"{_build.Seconds:0.0} s"));
            if (_build.Problems.Count > 0)
                left.Children.Add(Theme.T($"{_build.Problems.Count} problem(s): {string.Join("; ", _build.Problems.Take(3))}", 11.5, Theme.Amber, margin: new Thickness(0, 6, 0, 0)));
        }
        var tabs = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        foreach (var (holes, name) in new[] { (false, "3D model"), (true, "Joints and holes") })
        {
            var t = new Button { Content = name, Style = (Style)Theme.Resources["Tab"], Margin = new Thickness(0, 0, 6, 6) };
            if (holes == _showHoles) { t.BorderBrush = Theme.Accent; t.Foreground = Theme.Accent; }
            t.Click += (_, _) => { _showHoles = holes; Go(2); };
            tabs.Children.Add(t);
        }
        var rebuild = new Button { Content = "Build / Update again", Style = (Style)Theme.Resources["Tab"], Margin = new Thickness(0, 0, 6, 6) };
        rebuild.Click += (_, _) => Later(DoBuild);
        tabs.Children.Add(rebuild);
        left.Children.Add(tabs);
        left.Children.Add(Theme.T("The model is in the open Revit project now: Finish opens its 3D view.", 11.5, Theme.Muted, margin: new Thickness(0, 8, 0, 0)));
        g.Children.Add(Theme.CardOf(Scroll(left)));

        UIElement right;
        if (b is not null && _showHoles) right = HolesPanel(b);
        else
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var legend = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (brush, name) in new[] { (Theme.Steel, "Portal frames (pairs)"), (Theme.SteelLight, "Gable framing"), ((Brush)new SolidColorBrush(Color.FromRgb(0xC9, 0xD3, 0xDE)), "Purlins and girts"), (Theme.Rod, "Rod bracing"), (Theme.Amber, "Joint plates") })
            {
                var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
                item.Children.Add(new Border { Width = 9, Height = 9, Background = brush, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0) });
                item.Children.Add(Theme.T(name, 11.5, Theme.Muted));
                legend.Children.Add(item);
            }
            grid.Children.Add(legend);
            var iso = new IsoView { ToolTip = "Drag to turn the model" };
            iso.Show(b);
            grid.Children.Add(At(iso, 0, 1));
            right = grid;
        }
        g.Children.Add(At(Theme.CardOf(right), 2));
        return g;
    }

    UIElement HolesPanel(Core.Building.BuildingModel b)
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(150) });
        var cols = Columns(1, -24, 1);

        var joints = new StackPanel();
        joints.Children.Add(Theme.Caps("Joints  ·  every one a catalogue plate", Theme.Accent, new Thickness(0, 0, 0, 6)));
        foreach (var grp in b.Joints.Where(j => j.Kind is "frame" or "base").GroupBy(j => (j.Code, j.Mark)).OrderBy(x => x.Key.Code).ThenBy(x => x.Key.Mark))
            joints.Children.Add(KeyValue($"{grp.Key.Code}  {grp.Key.Mark}", $"{grp.Count(),4} × {grp.First().Bolts} bolts"));
        cols.Children.Add(Scroll(joints));

        var rules = new StackPanel();
        rules.Children.Add(Theme.Caps("Hole rules  ·  from the UNIQUBE toolkit", Theme.Accent, new Thickness(0, 0, 0, 6)));
        var types = b.Frames.Values.SelectMany(f => f.Members).ToList();
        foreach (var grp in types.SelectMany(t => t.Holes).GroupBy(h => h.Source.Length > 0 ? h.Source : h.Type).OrderByDescending(x => x.Count()))
            rules.Children.Add(KeyValue($"{grp.Key,-6} {HoleRule(grp.Key)}", $"{grp.Count(),5}"));
        cols.Children.Add(At(Scroll(rules), 2));
        grid.Children.Add(cols);

        var pick = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var t in types) pick.Items.Add(t.Mark);
        if (_holeMark.Length == 0 || !types.Any(t => t.Mark == _holeMark)) _holeMark = types.FirstOrDefault(t => t.Role == "RAF")?.Mark ?? types.FirstOrDefault()?.Mark ?? "";
        pick.SelectedItem = _holeMark;
        var type = types.FirstOrDefault(t => t.Mark == _holeMark);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 6) };
        bar.Children.Add(Theme.Caps("Member hole strip   ", Theme.Accent));
        bar.Children.Add(pick);
        if (type is not null)
            bar.Children.Add(Theme.T($"   {type.Mark}L  ·  {type.Section.Short}  ·  L {Draw.Mm(type.Length)} mm  ·  {type.Holes.Count} holes  ·  {type.Stitches.Count} stitches", 12, Theme.Muted));
        pick.SelectionChanged += (_, _) => { _holeMark = (string)pick.SelectedItem; Go(2); };
        grid.Children.Add(At(bar, 0, 1));
        var strip = new HoleStrip();
        strip.Show(type);
        grid.Children.Add(At(strip, 0, 2));
        return grid;
    }

    static string HoleRule(string source) => source switch
    {
        "E12" => "eave and apex: 4 × 3 group",
        "K4" => "knee strut ends: 4 bolts",
        "C4" => "column base: 4 bolts",
        "ST" => "stitch bolts of the pair",
        "GF" or "PURLIN" or "GIRT" => "flange slots for cleats",
        _ => "",
    };

    // ───────────────────────── step 4: rule check ─────────────────────────

    void DoCheck()
    {
        Busy("Checking every member, hole, plate and pair …");
        try
        {
            _check = _wf.Check();
            if (_check.Errors == 0) _reached = Math.Max(_reached, 4);
            _release = null;
        }
        catch (Exception ex) { Fail("Check", ex); }
        finally { Busy(null); }
        Go(3);
    }

    FrameworkElement CheckPage()
    {
        var c = _check;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var again = Theme.Btn("Run check again");
        again.Click += (_, _) => Later(DoCheck);
        root.Children.Add(Header($"Check  ·  {_er?.Input.Job} model", $"{Rules.Length} rules  ·  every member, hole, plate and pair", again));
        if (c is not null)
            root.Children.Add(At(Banner(c.Errors == 0, c.Errors == 0
                ? $"0 errors  ·  {c.Warnings} warning(s)  ·  Release unlocked"
                : $"{c.Errors} error(s)  ·  {c.Warnings} warning(s)  ·  Release stays locked until every error is fixed"), 0, 1));

        var grid = Columns(1, -40, 1);
        var colA = new StackPanel(); var colB = new StackPanel();
        for (int k = 0; k < Rules.Length; k++)
        {
            var (rule, text) = Rules[k];
            var faults = c?.Faults.Where(f => f.Rule == rule).ToList() ?? [];
            int e = faults.Count(f => f.Level == Level.Error), w = faults.Count(f => f.Level == Level.Warning);
            var row = Columns(-46, 1, -70);
            row.Margin = new Thickness(0, 5, 0, 5);
            var code = Theme.T(rule, 12.5, Theme.Accent, FontWeights.Bold);
            code.FontFamily = Theme.Mono;
            row.Children.Add(code);
            row.Children.Add(At(Theme.T(text, 13, c is null ? Theme.Dim : Theme.Ink), 1));
            var mark = c is null ? Theme.T("…", 13, Theme.Dim)
                : e > 0 ? Theme.T($"✕ {e}", 13, Theme.Red, FontWeights.Bold)
                : w > 0 ? Theme.T($"! {w}", 13, Theme.Amber, FontWeights.Bold)
                : Theme.T("✓", 14, Theme.Green, FontWeights.Bold);
            mark.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(At(mark, 2));
            if (faults.Count > 0) row.ToolTip = string.Join("\n", faults.Take(12).Select(f => f.Message));
            (k < 10 ? colA : colB).Children.Add(row);
        }
        grid.Children.Add(colA);
        grid.Children.Add(At(colB, 2));
        root.Children.Add(At(grid, 0, 2));

        var details = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (c is not null && c.Faults.Count > 0)
        {
            details.Children.Add(Theme.Caps("Findings", Theme.Accent, new Thickness(0, 0, 0, 6)));
            foreach (var f in c.Faults.OrderBy(f => f.Level).Take(200))
                details.Children.Add(Theme.T($"{f.Rule}  {f.Message}", 12, f.Level == Level.Error ? Theme.Red : f.Level == Level.Warning ? Theme.Amber : Theme.Muted, margin: new Thickness(0, 2, 0, 2)));
        }
        root.Children.Add(At(Scroll(details), 0, 3));
        return new Border { HorizontalAlignment = HorizontalAlignment.Center, Width = 980, Child = Theme.CardOf(root, 24) };
    }

    // ───────────────────────── step 5: drawings ─────────────────────────

    void DoDrawings()
    {
        if (_build is null) return;
        Busy("Creating sheets, shop drawings and schedules …");
        try
        {
            _drawings = _wf.MakeDrawings(_build.Model);
            _reached = Math.Max(_reached, 5);
        }
        catch (Exception ex) { Fail("Drawings", ex); }
        finally { Busy(null); }
        Go(4);
    }

    FrameworkElement DrawingsPage()
    {
        var b = _build!.Model;
        var g = Columns(1.5, -20, 1);
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var again = Theme.Btn("Create again");
        again.Click += (_, _) => Later(DoDrawings);
        left.Children.Add(Header("Sheets", _drawings is null ? "created when this step opens"
            : $"{_drawings.Sheets} sheets  ·  {_drawings.Views} drafting views  ·  {_drawings.Schedules} schedules  ·  in the Project Browser under Sheets", again));
        var tiles = new WrapPanel();
        var types = b.Frames.Where(kv => b.FrameCount(kv.Key) > 0).SelectMany(kv => kv.Value.Members).ToList();
        var names = _drawings?.Names ?? [];
        for (int k = 0; k < names.Count; k++)
        {
            string name = names[k];
            var paper = new Grid { Width = 250, Height = 150, Background = Theme.Paper };
            var t = types.FirstOrDefault(x => name.Contains(x.Mark + "L ", StringComparison.Ordinal));
            if (t is not null)
            {
                var strip = new HoleStrip { Margin = new Thickness(6, 26, 6, 34) };
                strip.Show(t, ruler: false);
                paper.Children.Add(strip);
            }
            else
                paper.Children.Add(new TextBlock { Text = name.Contains("Schedules") ? "▤" : "⌂", FontSize = 48, Foreground = Theme.PaperMuted, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var chip = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x27, 0x33)), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 3, 7, 3),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6),
                Child = Theme.T(name, 10.5, Theme.Ink),
            };
            paper.Children.Add(chip);
            tiles.Children.Add(new Border { Margin = new Thickness(0, 0, 12, 12), CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = paper });
        }
        left.Children.Add(At(Scroll(tiles), 0, 1));
        g.Children.Add(Theme.CardOf(left, 20));

        var right = new StackPanel();
        right.Children.Add(Header("Schedules", "from the same model"));
        foreach (var kind in Production.FrameKinds(b))
        {
            var batch = Production.FrameBatch(b, kind, "");
            right.Children.Add(Theme.Caps($"Members  ·  batch {batch.Name}", Theme.Accent, new Thickness(0, 6, 0, 4)));
            foreach (var t in b.Frames[kind].Members)
            {
                int q = batch.Qty.GetValueOrDefault(t.Mark + "L");
                right.Children.Add(KeyValue($"{t.Mark}L / {t.Mark[(t.Mark.IndexOf('-') + 1)..]}R    {Draw.Mm(t.Length)}", $"{q} + {q}"));
            }
        }
        right.Children.Add(Theme.Caps("Plates", Theme.Accent, new Thickness(0, 12, 0, 4)));
        foreach (var (mark, qty, _) in Production.PlateOrder(b)) right.Children.Add(KeyValue(mark, qty.ToString("#,0", Inv)));
        right.Children.Add(Theme.Caps("Fixings and bracing", Theme.Accent, new Thickness(0, 12, 0, 4)));
        foreach (var r in Site.Bom(b).Where(r => r.Group is "Fixings" or "Bracing"))
            right.Children.Add(KeyValue($"{r.Item}  {r.Mark}  {r.Spec}", r.Qty.ToString("#,0", Inv)));
        g.Children.Add(At(Theme.CardOf(Scroll(right), 20), 2));
        return g;
    }

    // ───────────────────────── step 6: CNC file ─────────────────────────

    string _previewFile = "";

    void DoRelease()
    {
        Busy("Writing and reading back the production files …");
        try
        {
            var o = _wf.Release(warnings =>
            {
                var td = new Autodesk.Revit.UI.TaskDialog("UQ Builder")
                {
                    MainInstruction = $"Accept {warnings.Count} warnings for this release?",
                    MainContent = string.Join("\n", warnings.Take(25).Select(f => f.ToString())),
                    FooterText = "Accepted warnings are written into release.json with your user name.",
                    CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Yes | Autodesk.Revit.UI.TaskDialogCommonButtons.No,
                };
                return td.Show() == Autodesk.Revit.UI.TaskDialogResult.Yes;
            });
            if (o is not null)
            {
                _release = o;
                _reached = 7;
                _previewFile = "";
            }
        }
        catch (Exception ex) { Fail("Release", ex); }
        finally { Busy(null); }
        Go(5);
    }

    FrameworkElement CncPage()
    {
        if (_previewFile.Length == 0 && _release is not null)
            _previewFile = _release.Release.Files.FirstOrDefault(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(Path.GetDirectoryName(f)) == "cnc") ?? "";
        var g = Columns(-440, -20, 1);
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var rel = Theme.Btn(_release is null ? "Release production files" : "Release a new revision", true);
        rel.Click += (_, _) => Later(DoRelease);
        left.Children.Add(Header("Release", _release is null ? "Check passes  ·  the line files are written, read back and checked" : $"{_release.Rev}  ·  {_release.Release.Files.Count} files  ·  {_release.Warnings} accepted warning(s)"));
        var info = new StackPanel();
        info.Children.Add(rel);
        if (_release is { } r)
        {
            info.Children.Add(Theme.T(r.Release.Folder, 11.5, Theme.Muted, margin: new Thickness(0, 10, 0, 0)));
            info.Children.Add(Banner(true, "Read back from disk: line rules R02 to R07 and R19 pass"));
            if (r.Copied.Length > 0) info.Children.Add(Theme.T(r.Copied.Trim(), 11.5, Theme.Accent));
            var open = Theme.Btn("Open the release folder");
            open.Margin = new Thickness(0, 8, 0, 8);
            open.Click += (_, _) => ReleaseCommand.OpenFolder(r.Release.Folder);
            info.Children.Add(open);
        }
        else info.Children.Add(Theme.T("Nothing is sent anywhere: the files are written to the release folder of this project" +
            (string.IsNullOrWhiteSpace(_wf.Settings.LineFolder) ? "." : $" and copied to the line folder {_wf.Settings.LineFolder}."), 12, Theme.Muted, margin: new Thickness(0, 10, 0, 0)));
        left.Children.Add(At(info, 0, 1));
        var files = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Theme.Ink, FontFamily = Theme.Mono, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0) };
        if (_release is { } rr)
        {
            foreach (var f in rr.Release.Files) files.Items.Add(new ListBoxItem { Content = Path.GetRelativePath(rr.Release.Folder, f), Tag = f, Foreground = Theme.Ink });
            foreach (ListBoxItem it in files.Items) if ((string)it.Tag == _previewFile) files.SelectedItem = it;
            files.SelectionChanged += (_, _) => { if (files.SelectedItem is ListBoxItem { Tag: string p }) { _previewFile = p; Go(5); } };
        }
        left.Children.Add(At(files, 0, 2));
        g.Children.Add(Theme.CardOf(left, 20));

        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.Children.Add(Header(_previewFile.Length > 0 ? Path.GetFileName(_previewFile) : "CNC file", _previewFile.Length > 0 ? "first 400 lines" : "the punch-and-cut file of each batch: one PART line per piece, one HOLE line per hole"));
        var text = new TextBlock { FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Ink, Text = Preview(_previewFile), Margin = new Thickness(10) };
        var view = new ScrollViewer { Content = text, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        right.Children.Add(At(new Border { CornerRadius = new CornerRadius(5), Background = Theme.Field, Child = view }, 0, 1));
        g.Children.Add(At(Theme.CardOf(right, 20), 2));
        return g;
    }

    static string Preview(string path)
    {
        if (path.Length == 0 || !File.Exists(path)) return "";
        if (Path.GetExtension(path).ToLowerInvariant() is ".dxf" or ".ifc" or ".png") return $"{Path.GetFileName(path)}  ·  {new FileInfo(path).Length:#,0} bytes";
        var sb = new StringBuilder();
        foreach (var l in File.ReadLines(path).Take(400)) sb.AppendLine(l);
        return sb.ToString();
    }

    // ───────────────────────── step 7: production ─────────────────────────

    sealed record Piece(string Mark, string Section, double Length, int Depth, IReadOnlyList<Hole> Holes, string Batch);

    FrameworkElement ProductionPage()
    {
        var b = _build!.Model;
        var pieces = new List<Piece>();
        foreach (var kind in Production.FrameKinds(b))
        {
            var batch = Production.FrameBatch(b, kind, "");
            foreach (var p in batch.Parts)
                for (int q = 0; q < batch.Qty.GetValueOrDefault(p.Mark); q++)
                    pieces.Add(new Piece(p.Mark, $"UQ{p.Series} {p.D} × {p.T.ToString("0.0#", Inv)}", p.Length, p.D, p.Holes, batch.Name));
        }
        string job = b.Design.Job;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // the line, as stations
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (st, sub) in new[] { ("Decoiler", "coil"), ("Leveller", "flat"), ("Servo feed", "± 0.1 mm"), ("Punch press", "holes from the file"), ("Roll former", "UQ sigma"), ("Flying shear", "cut to length"), ("Run-out and stacker", "label and stack") })
        {
            var s = new Border
            {
                Background = Theme.Field, BorderBrush = Theme.CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 8, 0),
                Child = new StackPanel { Children = { Theme.T(st, 12.5, Theme.Ink, FontWeights.SemiBold), Theme.T(sub, 11, Theme.Muted) } },
            };
            line.Children.Add(s);
        }
        var head = new StackPanel();
        head.Children.Add(Theme.Caps("The line  ·  side view", margin: new Thickness(0, 0, 0, 8)));
        head.Children.Add(line);
        root.Children.Add(Theme.CardOf(head, 16));

        var strip = new HoleStrip();
        var stripCard = new Grid();
        stripCard.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stripCard.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        stripCard.Children.Add(Theme.Caps("Punching  ·  flat strip seen from above, holes placed from the file"));
        stripCard.Children.Add(At(strip, 0, 1));
        root.Children.Add(At(new Border { Margin = new Thickness(0, 12, 0, 12), Child = Theme.CardOf(stripCard, 16) }, 0, 1));

        var bottom = Columns(1.2, -14, 1, -14, 1);
        var stream = new TextBlock { FontFamily = Theme.Mono, FontSize = 11.5, Foreground = Theme.Muted };
        var streamHead = Columns(1, 0);
        streamHead.Children.Add(Theme.T($"{job}_B01.csv", 12, Theme.Ink));
        var state = Theme.T("streaming", 11.5, Theme.Green, FontWeights.SemiBold);
        streamHead.Children.Add(At(state, 1));
        bottom.Children.Add(Theme.CardOf(new StackPanel { Children = { streamHead, new Border { Height = 8 }, stream } }, 14));

        var mark = Theme.T("", 20, Theme.Ink, FontWeights.Bold);
        mark.FontFamily = Theme.Mono;
        var sub2 = Theme.T("", 12, Theme.Muted);
        var count = Theme.T("", 16, Theme.Ink, FontWeights.Bold);
        var progress = new ProgressBar { Height = 5, Minimum = 0, Maximum = Math.Max(1, pieces.Count), Foreground = Theme.Accent, Background = Theme.Field, BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 6) };
        var punched = Theme.T("", 11.5, Theme.Muted);
        var speedBtn = new Button { Content = "Time-lapse", Style = (Style)Theme.Resources["Tab"] };
        var pieceCard = new StackPanel();
        pieceCard.Children.Add(mark);
        pieceCard.Children.Add(sub2);
        var cnt = Columns(1, 0);
        cnt.Margin = new Thickness(0, 10, 0, 0);
        cnt.Children.Add(Theme.T("pieces", 12, Theme.Muted));
        cnt.Children.Add(At(count, 1));
        pieceCard.Children.Add(cnt);
        pieceCard.Children.Add(progress);
        var pl = Columns(1, 0);
        pl.Children.Add(speedBtn);
        pl.Children.Add(At(punched, 1));
        pieceCard.Children.Add(pl);
        bottom.Children.Add(At(Theme.CardOf(pieceCard, 14), 2));

        var logCard = new StackPanel();
        logCard.Children.Add(Theme.Caps("Production log returned", margin: new Thickness(0, 0, 0, 8)));
        if (_prodLog is { } pg)
        {
            logCard.Children.Add(KeyValue("Records", pg.Records.ToString(Inv)));
            logCard.Children.Add(KeyValue("Members made", pg.Made.ToString(Inv), Theme.Green));
            logCard.Children.Add(KeyValue("Part made", pg.Part.ToString(Inv), Theme.Amber));
            logCard.Children.Add(KeyValue("Not made yet", pg.Open.ToString(Inv)));
            logCard.Children.Add(KeyValue("Scrapped", pg.Scrapped.ToString(Inv), pg.Scrapped > 0 ? Theme.Red : null));
            if (pg.NotInModel.Count > 0) logCard.Children.Add(Theme.T($"Made but not in the model: {string.Join(", ", pg.NotInModel.Take(6))}", 11.5, Theme.Amber));
        }
        else logCard.Children.Add(Theme.T("When the line has run, read its log: every member's UQ_Status and coil number is set in the model.", 12, Theme.Muted));
        var import = Theme.Btn("Read production log …");
        import.Margin = new Thickness(0, 10, 0, 0);
        import.HorizontalAlignment = HorizontalAlignment.Left;
        import.Click += (_, _) => ReadProductionLog();
        logCard.Children.Add(import);
        bottom.Children.Add(At(Theme.CardOf(logCard, 14), 4));
        root.Children.Add(At(bottom, 0, 2));

        // the simulation: piece by piece, the punch head runs along the strip
        int index = 0, holes = 0;
        double x = 0, speed = 900;
        var recent = new List<string>();
        void ShowPiece()
        {
            if (pieces.Count == 0) return;
            var p = pieces[index];
            mark.Text = p.Mark;
            sub2.Text = $"{p.Section}  ·  L {Draw.Mm(p.Length)} mm  ·  {p.Holes.Count} holes  ·  batch {p.Batch}";
            count.Text = $"{index} / {pieces.Count}";
            progress.Value = index;
            strip.Show(p.Length, p.Depth, p.Holes, x);
        }
        speedBtn.Click += (_, _) => { speed = speed < 2000 ? 6000 : 900; speedBtn.Content = speed > 2000 ? "Real pace" : "Time-lapse"; };
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _timer.Tick += (_, _) =>
        {
            if (pieces.Count == 0) return;
            var p = pieces[index];
            double nx = x + speed * 0.04 * 4;
            foreach (var h in p.Holes.Where(h => h.X > x && h.X <= nx))
            {
                holes++;
                recent.Add(string.Create(Inv, $"HOLE,{p.Mark},{h.X:0.0},{h.Face},{h.Y:0.0},{h.Type},{h.Gauge}"));
            }
            x = nx;
            if (x > p.Length)
            {
                recent.Add(string.Create(Inv, $"PART,{p.Mark},{p.Length:0.0},cut · labelled · stacked"));
                index++;
                x = 0;
                if (index >= pieces.Count) { index = pieces.Count - 1; _timer!.Stop(); state.Text = "batch complete"; state.Foreground = Theme.Accent; count.Text = $"{pieces.Count} / {pieces.Count}"; progress.Value = pieces.Count; }
            }
            if (recent.Count > 6) recent.RemoveRange(0, recent.Count - 6);
            stream.Text = string.Join("\n", recent);
            punched.Text = $"{holes:#,0} holes punched";
            ShowPiece();
        };
        ShowPiece();
        _timer.Start();
        return root;
    }

    void ReadProductionLog()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "UQ Builder: production log", Filter = "Production log (*.csv;*.txt;*.log)|*.csv;*.txt;*.log" };
        if (_release is not null) dlg.InitialDirectory = _release.Release.Folder;
        if (dlg.ShowDialog(this) != true) return;
        Busy("Reading the production log into the model …");
        try { _prodLog = _wf.ProductionLog(dlg.FileName); }
        catch (Exception ex) { Fail("Production log", ex); }
        finally { Busy(null); }
        Go(6);
    }

    // ───────────────────────── step 8: site ─────────────────────────

    int _erected = -1;

    FrameworkElement SitePage()
    {
        var b = _build!.Model;
        var sum = Site.Summary(b);
        var steps = Site.Erection(b);
        if (_erected < 0 || _erected >= steps.Count) _erected = steps.Count - 1;
        var g = Columns(-380, -20, 1, -20, -260);

        var order = new StackPanel();
        order.Children.Add(Theme.Caps("Erection order", margin: new Thickness(0, 0, 0, 4)));
        order.Children.Add(Theme.T("Braced bay first, then frame by frame", 15, Theme.Ink, FontWeights.SemiBold));
        order.Children.Add(Theme.T("bundles arrive by mark; labels match the model", 11.5, Theme.Muted, margin: new Thickness(0, 2, 0, 10)));
        var list = new StackPanel();
        for (int k = 0; k < steps.Count; k++)
        {
            var s = steps[k];
            int idx = k;
            var row = new Border
            {
                Padding = new Thickness(8, 5, 8, 5), CornerRadius = new CornerRadius(4), Cursor = System.Windows.Input.Cursors.Hand,
                Background = k == _erected ? Theme.AccentSoft : Brushes.Transparent,
                Child = new StackPanel
                {
                    Children =
                    {
                        Theme.T($"{s.Seq,2}.  {s.Title}", 12.5, k <= _erected ? Theme.Ink : Theme.Dim, FontWeights.SemiBold),
                        Theme.T(s.Detail + (s.Bundles.Count > 0 ? $"  ·  {string.Join(" ", s.Bundles)}" : ""), 11, Theme.Muted),
                    },
                },
            };
            row.MouseLeftButtonUp += (_, _) => { _erected = idx; Go(7); };
            list.Children.Add(row);
        }
        var orderGrid = new Grid();
        orderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        orderGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        orderGrid.Children.Add(order);
        orderGrid.Children.Add(At(Scroll(list), 0, 1));
        g.Children.Add(Theme.CardOf(orderGrid, 16));

        double bay = b.Design.BayM * 1000;
        int LineOf(double y) => (int)Math.Round(y / bay) + 1;
        HashSet<int> up = [];
        bool Up(double y0, double y1)
        {
            int a = LineOf(Math.Min(y0, y1)), c = LineOf(Math.Max(y0, y1));
            for (int l = a; l <= c; l++) if (!up.Contains(l)) return false;
            return true;
        }
        var iso = new IsoView { ToolTip = "Drag to turn  ·  click a step to see the building at that point" };
        void Erect()
        {
            up = steps.Take(_erected + 1).SelectMany(s => s.FrameLines).ToHashSet();
            iso.Show(b, m => Up(m.Start.Y, m.End.Y), r => Up(r.A.Y, r.B.Y));
        }
        Erect();
        var isoGrid = new Grid();
        isoGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        isoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        isoGrid.Children.Add(iso);
        var slider = new Slider { Minimum = 0, Maximum = Math.Max(0, steps.Count - 1), Value = _erected, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(0, 8, 0, 0) };
        slider.ValueChanged += (_, e) => { _erected = (int)e.NewValue; Erect(); };
        isoGrid.Children.Add(At(slider, 0, 1));
        g.Children.Add(At(Theme.CardOf(isoGrid, 12), 2));

        var tiles = new StackPanel();
        void Tile(string label, string value, Brush? vb = null)
        {
            var t = new StackPanel();
            t.Children.Add(Theme.Caps(label));
            t.Children.Add(Theme.T(value, 22, vb ?? Theme.Ink, FontWeights.Bold, new Thickness(0, 2, 0, 0)));
            tiles.Children.Add(new Border { Margin = new Thickness(0, 0, 0, 10), Child = Theme.CardOf(t, 14) });
        }
        Tile("Building", $"{F(sum.B)} × {F(sum.L)} m");
        Tile("Area", $"{sum.Area:#,0} m²");
        Tile("Steel all-in", $"{sum.KgPerM2:0.0} kg/m²");
        Tile("Bolts, all joints and stitches", sum.Bolts.ToString("#,0", Inv));
        Tile("Pieces  ·  holes", $"{sum.Pieces:#,0}  ·  {sum.Holes:#,0}");
        Tile("Holes drawn by hand", "0", Theme.Green);
        if (_release is { } r)
        {
            var open = Theme.Btn("Open the release folder");
            open.HorizontalAlignment = HorizontalAlignment.Stretch;
            open.Click += (_, _) => ReleaseCommand.OpenFolder(r.Release.Folder);
            tiles.Children.Add(open);
            var os = r.Release.Files.FirstOrDefault(f => f.EndsWith("_uniqube_os.json", StringComparison.OrdinalIgnoreCase));
            if (os is not null)
                tiles.Children.Add(Theme.T($"UNIQUBE OS hand-off:\n{Path.GetFileName(os)}", 11.5, Theme.Muted, margin: new Thickness(0, 8, 0, 0)));
        }
        g.Children.Add(At(Scroll(tiles), 4));
        return g;
    }
}
