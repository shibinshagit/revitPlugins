using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using UQ.Core.Analysis;
using UQ.Core.Building;
using UQ.Core.Geometry;
using UQ.Core.Model;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace UQ.Revit.UI;

static class Draw
{
    static readonly NumberFormatInfo Thin = new() { NumberGroupSeparator = " ", NumberDecimalSeparator = "." };
    public static string Mm(double mm) => mm.ToString("#,0", Thin);
    public static string N(double v, string f = "0.0") => v.ToString(f, CultureInfo.InvariantCulture);

    public static Pen P(Brush b, double w, bool dash = false)
    {
        var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (dash) p.DashStyle = new DashStyle([3, 3], 0);
        p.Freeze();
        return p;
    }

    public static FormattedText Text(string s, double size, Brush b, bool bold = false, bool mono = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(mono ? Theme.Mono : Theme.Ui, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, b, 1.25);

    public static void Label(DrawingContext dc, string s, Point at, double size, Brush b, double hAlign = 0, double vAlign = 0, bool bold = false, double angle = 0)
    {
        var t = Text(s, size, b, bold);
        var o = new Point(at.X - t.Width * hAlign, at.Y - t.Height * vAlign);
        if (angle != 0) dc.PushTransform(new RotateTransform(angle, at.X, at.Y));
        dc.DrawText(t, o);
        if (angle != 0) dc.Pop();
    }

    public static void Arrow(DrawingContext dc, Pen pen, Point a, Point b, double head = 5)
    {
        dc.DrawLine(pen, a, b);
        var d = b - a; d.Normalize();
        var n = new Vector(-d.Y, d.X);
        dc.DrawLine(pen, b, b - d * head + n * head * 0.6);
        dc.DrawLine(pen, b, b - d * head - n * head * 0.6);
    }

    public static void Bubble(DrawingContext dc, string s, Point c, double r, Brush ink, Brush? fill = null)
    {
        dc.DrawEllipse(fill, P(ink, 0.9), c, r, r);
        Label(dc, s, c, r * 1.05, ink, 0.5, 0.5);
    }
}

/// <summary>The client drawing of step 1: plan with frame lines and grids, and the cross-section with eave, ridge and pitch, redrawn as the form changes.</summary>
public sealed class ClientDrawing : FrameworkElement
{
    DesignInput _i = new();
    double _knee;
    public void Show(DesignInput i, double knee) { _i = i; _knee = knee; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Theme.Paper, null, new Rect(0, 0, W, H));
        var ink = Theme.PaperInk; var mut = Theme.PaperMuted;
        var heavy = Draw.P(ink, 1.6); var thin = Draw.P(mut, 0.6, true); var dim = Draw.P(mut, 0.8);
        var i = _i;
        if (i.Span <= 0 || i.Length <= 0 || i.Bay <= 0 || i.Eave <= 0) return;
        Draw.Label(dc, $"CLIENT DRAWING  ·  {(string.IsNullOrWhiteSpace(i.Project) ? "WAREHOUSE" : i.Project.ToUpperInvariant())}  ·  PLAN AND SECTION", new Point(16, 14), 10, ink, bold: true);
        Draw.Label(dc, "Rev A  ·  not to scale", new Point(W - 16, 14), 9, mut, 1);

        // plan
        double B = i.B, L = i.Length;
        int bays = Math.Max(1, (int)Math.Round(L / i.Bay)), lines = bays + 1;
        double top = 64, planH = H * 0.34;
        double s = Math.Min((W - 90) / L, (planH - 30) / B);
        double x0 = (W - L * s) / 2, y0 = top + 10;
        Draw.Label(dc, "PLAN", new Point(16, top - 30), 9.5, ink, bold: true);
        for (int k = 0; k < lines; k++)
        {
            double x = x0 + k * (L / bays) * s;
            dc.DrawLine(thin, new Point(x, y0), new Point(x, y0 + B * s));
            for (int c = 0; c <= i.NSpans; c++) dc.DrawEllipse(ink, null, new Point(x, y0 + c * i.Span * s), 1.8, 1.8);
            if (k == 0 || k == lines - 1 || (k + 1) % 5 == 1) Draw.Bubble(dc, (k + 1).ToString(CultureInfo.InvariantCulture), new Point(x, y0 - 12), 6, ink);
        }
        for (int c = 0; c <= i.NSpans; c++)
        {
            double y = y0 + c * i.Span * s;
            dc.DrawLine(c == 0 || c == i.NSpans ? heavy : thin, new Point(x0, y), new Point(x0 + L * s, y));
            Draw.Bubble(dc, Layout.GridLetter(i.NSpans - c), new Point(x0 + L * s + 14, y), 6, ink);
        }
        dc.DrawLine(heavy, new Point(x0, y0), new Point(x0, y0 + B * s));
        dc.DrawLine(heavy, new Point(x0 + L * s, y0), new Point(x0 + L * s, y0 + B * s));
        double yd = y0 + B * s + 14;
        dc.DrawLine(dim, new Point(x0, yd), new Point(x0 + L * s, yd));
        dc.DrawLine(dim, new Point(x0, yd - 4), new Point(x0, yd + 4));
        dc.DrawLine(dim, new Point(x0 + L * s, yd - 4), new Point(x0 + L * s, yd + 4));
        Draw.Label(dc, Draw.Mm(L * 1000), new Point(x0 + L * s / 2, yd - 2), 10.5, ink, 0.5, 1, true);
        Draw.Label(dc, $"{bays} bays at {Draw.Mm(L / bays * 1000)}", new Point(x0 + L * s / 2, yd + 3), 9, mut, 0.5);

        // section
        double secTop = top + planH + 40;
        Draw.Label(dc, "SECTION", new Point(24, secTop), 9.5, ink, bold: true);
        double rise = i.Span / 2 * Math.Tan(i.Theta * Math.PI / 180), ridge = i.Eave + rise;
        double ss = Math.Min((W * 0.62) / B, (H - secTop - 60) / ridge);
        double gx = 70 + (W * 0.62 - B * ss) / 2, gy = H - 42;
        Point Pt(double x, double z) => new(gx + x * ss, gy - z * ss);
        var hatch = Draw.P(mut, 0.6);
        dc.DrawLine(dim, new Point(gx - 30, gy), new Point(gx + B * ss + 30, gy));
        for (double hx = gx - 28; hx < gx + B * ss + 28; hx += 9) dc.DrawLine(hatch, new Point(hx, gy), new Point(hx - 5, gy + 6));
        for (int c = 0; c <= i.NSpans; c++) dc.DrawLine(heavy, Pt(c * i.Span, 0), Pt(c * i.Span, i.Eave));
        for (int c = 0; c < i.NSpans; c++)
        {
            double xa = c * i.Span, xm = xa + i.Span / 2, xb = xa + i.Span;
            dc.DrawLine(heavy, Pt(xa, i.Eave), Pt(xm, ridge));
            dc.DrawLine(heavy, Pt(xm, ridge), Pt(xb, i.Eave));
            double k = Math.Max(0.4, _knee * 0.7);
            double t = Math.Tan(i.Theta * Math.PI / 180);
            dc.DrawLine(Draw.P(ink, 1), Pt(xa, i.Eave - k), Pt(xa + k, i.Eave + k * t));
            dc.DrawLine(Draw.P(ink, 1), Pt(xb, i.Eave - k), Pt(xb - k, i.Eave + k * t));
        }
        Draw.Label(dc, $"{Draw.N(i.Theta, "0")}°", Pt(i.Span / 2, ridge + 0.5), 10, ink, 0.5, 1);
        // dimensions: eave left, ridge right, span below
        var l = Pt(0, 0); var le = Pt(0, i.Eave);
        dc.DrawLine(dim, new Point(l.X - 22, l.Y), new Point(le.X - 22, le.Y));
        Draw.Label(dc, Draw.Mm(i.Eave * 1000), new Point(l.X - 30, (l.Y + le.Y) / 2), 10, ink, 0.5, 1, angle: -90);
        var r = Pt(B, 0); var rr = Pt(B, ridge);
        dc.DrawLine(dim, new Point(r.X + 22, r.Y), new Point(r.X + 22, rr.Y));
        Draw.Label(dc, Draw.Mm(Math.Round(ridge * 1000)), new Point(r.X + 30, (r.Y + rr.Y) / 2), 10, ink, 0.5, 0, angle: -90);
        dc.DrawLine(dim, new Point(l.X, gy + 18), new Point(r.X, gy + 18));
        Draw.Label(dc, Draw.Mm(B * 1000), new Point((l.X + r.X) / 2, gy + 20), 10, ink, 0.5, 0, true);

        // notes
        var notes = new Rect(W - 170, secTop + 20, 150, 92);
        dc.DrawRoundedRectangle(Brushes.White, Draw.P(mut, 0.8), notes, 3, 3);
        Draw.Label(dc, "NOTES", new Point(notes.X + 10, notes.Y + 8), 8.5, ink, bold: true);
        string[] lines2 = [$"Design wind {Draw.N(i.V, "0")} m/s", $"Exposure {i.Exposure}", $"Frame spacing {Draw.N(L / bays, "0.0##")} m", $"{i.NSpans} span(s) of {Draw.N(i.Span, "0.##")} m"];
        for (int k = 0; k < lines2.Length; k++) Draw.Label(dc, lines2[k], new Point(notes.X + 10, notes.Y + 26 + k * 15), 9, ink);
    }
}

/// <summary>The portal frame with its loads and the bending-moment envelope of every strength combination (step 2).</summary>
public sealed class FrameDiagram : FrameworkElement
{
    JsonObject? _d;
    string _loads = "", _wind = "";
    public void Show(JsonObject? diagram, string loads, string wind) { _d = diagram; _loads = loads; _wind = wind; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_d?["nodes"] is not JsonArray nodes || _d["els"] is not JsonArray els || nodes.Count == 0) return;
        var pts = nodes.Select(n => (X: n![0]!.GetValue<double>(), Z: n[1]!.GetValue<double>())).ToList();
        double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X), minZ = pts.Min(p => p.Z), maxZ = pts.Max(p => p.Z);
        double W = ActualWidth, H = ActualHeight, padX = 70, padTop = 80, padBot = 40;
        double s = Math.Min((W - 2 * padX) / Math.Max(1e-6, maxX - minX), (H - padTop - padBot) / Math.Max(1e-6, maxZ - minZ));
        double ox = (W - (maxX - minX) * s) / 2;
        Point P(double x, double z) => new(ox + (x - minX) * s, H - padBot - (z - minZ) * s);

        double mMax = 1e-9;
        foreach (var e in els)
            foreach (var k in new[] { "mMin", "mMax" })
                for (int t = 0; t < 2; t++) mMax = Math.Max(mMax, Math.Abs(e![k]![t]!.GetValue<double>()));
        double ms = (maxX - minX) * s * 0.16 / mMax;
        var env = Draw.P(Theme.Amber, 1);
        (double v, Point at) best = (double.MinValue, default), worst = (double.MaxValue, default);
        foreach (var e in els)
        {
            int a = e!["i"]!.GetValue<int>(), b = e["j"]!.GetValue<int>();
            var pa = P(pts[a].X, pts[a].Z); var pb = P(pts[b].X, pts[b].Z);
            var d = pb - pa; if (d.Length < 1e-6) continue; d.Normalize();
            var n = new Vector(d.Y, -d.X);
            double M(int t) { double lo = e["mMin"]![t]!.GetValue<double>(), hi = e["mMax"]![t]!.GetValue<double>(); return Math.Abs(hi) >= Math.Abs(lo) ? hi : lo; }
            double mi = M(0), mj = M(1);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(pa, true, true);
                c.LineTo(pa + n * mi * ms, true, false);
                c.LineTo(pb + n * mj * ms, true, false);
                c.LineTo(pb, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(Theme.AmberSoft, env, g);
            foreach (var (m, p) in new[] { (mi, pa + n * mi * ms), (mj, pb + n * mj * ms) })
            {
                if (m > best.v) best = (m, p);
                if (m < worst.v) worst = (m, p);
            }
        }
        foreach (var e in els)
        {
            int a = e!["i"]!.GetValue<int>(), b = e["j"]!.GetValue<int>();
            bool knee = (e["tag"]?.GetValue<string>() ?? "").Contains("knee", StringComparison.OrdinalIgnoreCase);
            dc.DrawLine(Draw.P(Theme.SteelLight, knee ? 2.2 : 4), P(pts[a].X, pts[a].Z), P(pts[b].X, pts[b].Z));
        }
        foreach (var p in pts.Where(p => Math.Abs(p.Z - minZ) < 1e-6))
        {
            var q = P(p.X, p.Z);
            var tri = new StreamGeometry();
            using (var c = tri.Open()) { c.BeginFigure(q, false, true); c.LineTo(q + new Vector(-6, 9), true, false); c.LineTo(q + new Vector(6, 9), true, false); }
            tri.Freeze();
            dc.DrawGeometry(null, Draw.P(Theme.SteelLight, 1.2), tri);
        }
        dc.DrawLine(Draw.P(Theme.Dim, 1), new Point(padX - 20, H - padBot + 9), new Point(W - padX + 20, H - padBot + 9));
        if (best.v > 0) Draw.Label(dc, $"+{Draw.N(best.v)} kNm", best.at + new Vector(0, 6), 11, Theme.Amber, 0.5, 0, true);
        if (worst.v < 0) Draw.Label(dc, $"−{Draw.N(-worst.v)} kNm", worst.at + new Vector(0, -6), 11, Theme.Amber, 0.5, 1, true);

        // loads: gravity on the roof, wind on the windward column
        var arrow = Draw.P(Theme.Accent, 1.2);
        var roof = pts.Where(p => p.Z > minZ + (maxZ - minZ) * 0.6).OrderBy(p => p.X).ToList();
        double rx0 = roof.FirstOrDefault().X, rx1 = roof.LastOrDefault().X;
        for (int k = 0; k <= 10; k++)
        {
            double x = rx0 + (rx1 - rx0) * k / 10;
            double z = roof.Count > 1 ? Interp(roof, x) : maxZ;
            var tip = P(x, z) + new Vector(0, -6);
            Draw.Arrow(dc, arrow, tip + new Vector(0, -28), tip);
        }
        Draw.Label(dc, _loads, P((minX + maxX) / 2, maxZ) + new Vector(0, -46), 11, Theme.Accent, 0.5, 1);
        var windPen = Draw.P(Theme.Amber, 1.2);
        for (int k = 1; k <= 6; k++)
        {
            var tip = P(minX, minZ + (maxZ - minZ) * 0.7 * k / 6.5) + new Vector(-8, 0);
            Draw.Arrow(dc, windPen, tip + new Vector(-30, 0), tip);
        }
        Draw.Label(dc, _wind, P(minX, minZ + (maxZ - minZ) * 0.8) + new Vector(-40, 0), 11, Theme.Amber, 0.5, 1);
        Draw.Label(dc, "Moment envelope", new Point(W / 2, H - padBot - 22), 10, Theme.Muted, 0.5);
    }

    static double Interp(List<(double X, double Z)> pts, double x)
    {
        for (int k = 0; k + 1 < pts.Count; k++)
            if (x >= pts[k].X - 1e-9 && x <= pts[k + 1].X + 1e-9)
            {
                double t = pts[k + 1].X - pts[k].X < 1e-9 ? 0 : (x - pts[k].X) / (pts[k + 1].X - pts[k].X);
                return pts[k].Z + t * (pts[k + 1].Z - pts[k].Z);
            }
        return pts.Max(p => p.Z);
    }
}

/// <summary>A wireframe isometric view of the building: frames, gables, purlins and girts, rods and joint plates. Drag to turn it.</summary>
public sealed class IsoView : FrameworkElement
{
    BuildingModel? _b;
    Func<MemberInstance, bool>? _show;
    Func<RodInstance, bool>? _rod;
    double _az = -38, _el = 28;
    Point? _drag;

    public IsoView()
    {
        Cursor = Cursors.SizeAll;
        MouseLeftButtonDown += (_, e) => { _drag = e.GetPosition(this); CaptureMouse(); };
        MouseLeftButtonUp += (_, _) => { _drag = null; ReleaseMouseCapture(); };
        MouseMove += (_, e) =>
        {
            if (_drag is not { } d) return;
            var p = e.GetPosition(this);
            _az += (p.X - d.X) * 0.4;
            _el = Math.Clamp(_el + (p.Y - d.Y) * 0.25, 5, 80);
            _drag = p;
            InvalidateVisual();
        };
    }

    public void Show(BuildingModel? b, Func<MemberInstance, bool>? member = null, Func<RodInstance, bool>? rod = null)
    {
        _b = b; _show = member; _rod = rod;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        if (_b is null || W < 10 || H < 10) return;
        double az = _az * Math.PI / 180, el = _el * Math.PI / 180;
        double ca = Math.Cos(az), sa = Math.Sin(az), ce = Math.Cos(el), se = Math.Sin(el);
        (double x, double y) Raw(Vec3 v)
        {
            double xr = v.X * ca - v.Y * sa, yr = v.X * sa + v.Y * ca;
            return (xr, -(v.Z * ce + yr * se));
        }
        double B = _b.Design.BM * 1000, L = _b.FrameY.Count > 0 ? _b.FrameY[^1] : _b.Design.LengthM * 1000, Hm = _b.Design.RidgeM * 1000;
        var corners = new List<(double x, double y)>();
        foreach (var x in new[] { 0.0, B }) foreach (var y in new[] { 0.0, L }) foreach (var z in new[] { 0.0, Hm }) corners.Add(Raw(new Vec3(x, y, z)));
        double minX = corners.Min(c => c.x), maxX = corners.Max(c => c.x), minY = corners.Min(c => c.y), maxY = corners.Max(c => c.y);
        double s = Math.Min((W - 60) / (maxX - minX), (H - 60) / (maxY - minY));
        double ox = (W - (maxX - minX) * s) / 2 - minX * s, oy = (H - (maxY - minY) * s) / 2 - minY * s;
        Point P(Vec3 v) { var (x, y) = Raw(v); return new Point(ox + x * s, oy + y * s); }

        // ground grid and frame-line bubbles
        var grid = Draw.P(new SolidColorBrush(Color.FromArgb(0x40, 0x4A, 0x58, 0x6A)), 0.7);
        for (int k = 0; k < _b.FrameY.Count; k++)
            dc.DrawLine(grid, P(new Vec3(-1500, _b.FrameY[k], 0)), P(new Vec3(B + 1500, _b.FrameY[k], 0)));
        foreach (var x in _b.ColumnX) dc.DrawLine(grid, P(new Vec3(x, -1500, 0)), P(new Vec3(x, L + 1500, 0)));
        int n = _b.FrameY.Count;
        foreach (int k in new[] { 0, n / 4, n / 2, 3 * n / 4, n - 1 }.Distinct())
            Draw.Bubble(dc, (k + 1).ToString(CultureInfo.InvariantCulture), P(new Vec3(-2600, _b.FrameY[k], 0)), 7, Theme.Accent, Theme.Bg);

        var frame = Draw.P(Theme.Steel, 2.4);
        var gable = Draw.P(Theme.SteelLight, 1.6);
        var sec = Draw.P(new SolidColorBrush(Color.FromRgb(0xC9, 0xD3, 0xDE)), 0.8);
        var rod = Draw.P(Theme.Rod, 0.9);
        var order = _b.Members.Where(m => _show?.Invoke(m) ?? true).OrderByDescending(m => Depth(m.Start + m.Axis * (m.Length / 2), ca, sa));
        foreach (var m in order)
            dc.DrawLine(m.Group == "Frames" ? frame : m.Group == "Gables" ? gable : sec, P(m.Start), P(m.End));
        foreach (var r in _b.Rods.Where(r => _rod?.Invoke(r) ?? true)) dc.DrawLine(rod, P(r.A), P(r.B));
        var plate = Theme.Amber;
        var shown = _show is null ? null : _b.Members.Where(_show).Select(m => m.FrameLine).ToHashSet();
        foreach (var j in _b.Joints.Where(j => j.Kind is "frame" && (shown?.Contains(j.FrameLine) ?? true)))
        {
            var c = P(new Vec3(j.WorkPoint.X, j.Y, j.WorkPoint.Y));
            dc.DrawRectangle(plate, null, new Rect(c.X - 2.2, c.Y - 2.2, 4.4, 4.4));
        }
    }

    static double Depth(Vec3 v, double ca, double sa) => v.X * sa + v.Y * ca;
}

/// <summary>A member's flat strip as the punch sees it: top flange, web and bottom flange with every hole; holes up to the punch position are drawn punched.</summary>
public sealed class HoleStrip : FrameworkElement
{
    IReadOnlyList<Hole>? _holes;
    double _len, _depth, _flange = 65;
    double _punch = double.MaxValue;
    bool _ruler = true;

    public void Show(MemberType? t, double punchAt = double.MaxValue, bool ruler = true) =>
        Show(t?.Length ?? 0, t?.Section.D ?? 0, t?.Holes, punchAt, ruler);

    public void Show(double length, double depth, IReadOnlyList<Hole>? holes, double punchAt = double.MaxValue, bool ruler = true)
    {
        _len = length; _depth = depth; _holes = holes; _punch = punchAt; _ruler = ruler;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, W, H));
        if (_holes is null || _len <= 0) return;
        double L = _len, D = _depth, fl = _flange, total = D + 2 * fl;
        double pad = 14, top = 10, h = H - top - (_ruler ? 34 : 12);
        double sx = (W - 2 * pad) / L, sy = h / total;
        double Y(double v) => top + v * sy;
        var strip = new LinearGradientBrush(Color.FromRgb(0xC6, 0xD2, 0xDF), Color.FromRgb(0x9A, 0xAB, 0xBE), 90);
        strip.Freeze();
        dc.DrawRectangle(strip, null, new Rect(pad, Y(0), L * sx, total * sy));
        var bend = Draw.P(new SolidColorBrush(Color.FromRgb(0x6F, 0x80, 0x94)), 0.8, true);
        dc.DrawLine(bend, new Point(pad, Y(fl)), new Point(pad + L * sx, Y(fl)));
        dc.DrawLine(bend, new Point(pad, Y(fl + D)), new Point(pad + L * sx, Y(fl + D)));
        double r = Math.Clamp(9 * Math.Min(sx, sy), 1.6, 4);
        var done = new SolidColorBrush(Color.FromRgb(0x12, 0x1A, 0x24));
        var todo = new SolidColorBrush(Color.FromArgb(0x55, 0x12, 0x1A, 0x24));
        foreach (var hole in _holes)
        {
            double v = hole.Face switch
            {
                Faces.FlangeTop => fl - Math.Clamp(hole.Y, 0, fl),
                Faces.Web => fl + D / 2 - hole.Y,
                _ => fl + D + Math.Clamp(hole.Y, 0, fl),
            };
            dc.DrawEllipse(hole.X <= _punch ? done : todo, null, new Point(pad + hole.X * sx, Y(v)), r, r);
        }
        if (_punch < double.MaxValue)
        {
            double px = pad + Math.Min(_punch, L) * sx;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0x60, 0x3A, 0xB4, 0xEE)), Draw.P(Theme.Accent, 1), new Rect(px - 7, Y(0) - 6, 14, total * sy + 12), 4, 4);
        }
        if (!_ruler) return;
        var dim = Draw.P(Theme.Muted, 0.8);
        double yr = Y(total) + 10;
        dc.DrawLine(dim, new Point(pad, yr), new Point(pad + L * sx, yr));
        double step = L > 8000 ? 1000 : L > 3000 ? 500 : 200;
        for (double x = 0; x <= L + 1; x += step)
        {
            dc.DrawLine(dim, new Point(pad + x * sx, yr - 3), new Point(pad + x * sx, yr + 3));
            Draw.Label(dc, Draw.Mm(x), new Point(pad + x * sx, yr + 4), 9, Theme.Muted, 0.5);
        }
    }
}
