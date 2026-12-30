using System.Globalization;
using System.Text;
using Autodesk.Revit.DB;
using UQ.Core;
using UQ.Core.Building;
using UQ.Core.Export;
using UQ.Core.Frames;
using UQ.Core.Model;

namespace UQ.Revit;

/// <summary>Sheets and schedules from the model: a frame assembly sheet per frame kind, one shop drawing per member mark
/// (every hole with its position, gauge, spacing and diameter), and the member, plate and fixing schedules.
/// Everything is regenerated on each run, so the drawings always match the model.</summary>
public static class Drawings
{
    public const string Prefix = "UQ-";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed record Result(int Sheets, int Views, int Schedules, List<string> Names);

    static double F(double mm) => Units.Ft(mm);
    static XYZ P(double x, double y) => new(F(x), F(y), 0);

    /// <summary>Runs inside an open transaction.</summary>
    public static Result Create(Document doc, BuildingModel b)
    {
        Remove(doc);
        var names = new List<string>();
        int sheets = 0, views = 0, schedules = 0;
        string job = b.Design.Job;
        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(x => x.ViewFamily == ViewFamily.Drafting);
        var title = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType().FirstElementId();
        var text = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
        int n = 0;

        ViewSheet Sheet(string number, string name)
        {
            var s = ViewSheet.Create(doc, title ?? ElementId.InvalidElementId);
            s.SheetNumber = number;
            s.Name = name;
            sheets++;
            names.Add($"{number} {name}");
            return s;
        }
        ViewDrafting Drafting(string name, int scale)
        {
            var v = ViewDrafting.Create(doc, vft.Id);
            v.Name = name;
            v.Scale = scale;
            views++;
            return v;
        }
        void Place(ViewSheet s, View v, double xMm, double yMm)
        {
            // a view drawn in this transaction has no extents until the document regenerates
            doc.Regenerate();
            if (Viewport.CanAddViewToSheet(doc, s.Id, v.Id)) Viewport.Create(doc, s.Id, v.Id, P(xMm, yMm));
        }

        // frame assembly, one sheet per frame kind
        foreach (var kind in Production.FrameKinds(b))
        {
            var fs = b.Frames[kind];
            int line = Enumerable.Range(1, b.Design.FrameLines).First(l => b.Design.FrameKindOfLine(l) == kind);
            var members = b.Members.Where(m => m.FrameLine == line && m.Type is not null).ToList();
            var joints = b.Joints.Where(j => j.FrameLine == line).ToList();
            double width = b.Design.BM * 1000, height = b.Design.RidgeM * 1000;
            int scale = Scale(Math.Max(width, height * 1.6), 700);
            var v = Drafting($"{Prefix}{job} frame assembly {kind}", scale);
            var w = new Writer(doc, v, text, scale);
            foreach (var m in members)
            {
                var a = new Vec2D(m.Start.X, m.Start.Z);
                var e = new Vec2D(m.End.X, m.End.Z);
                var d = (e - a).Unit();
                var nrm = new Vec2D(-d.Y, d.X) * (m.Section.D / 2.0);
                w.Line(a + nrm, e + nrm); w.Line(a - nrm, e - nrm); w.Line(a + nrm, a - nrm); w.Line(e + nrm, e - nrm);
                var mid = (a + e) * 0.5;
                w.Text(mid + nrm * 1.6, $"{m.Mark}L/R  {m.Section.Short}  L {m.Length:0.0}", 2.5);
            }
            foreach (var j in joints.Where(j => j.Kind is "frame" or "base"))
            {
                w.Circle(new Vec2D(j.WorkPoint.X, j.WorkPoint.Y), 3 * scale);
                w.Text(new Vec2D(j.WorkPoint.X + 4 * scale, j.WorkPoint.Y - 6 * scale), $"{j.Mark} ({j.Code}, {j.Bolts} bolts)", 2.0);
            }
            w.Line(new Vec2D(0, -12 * scale), new Vec2D(width, -12 * scale));
            w.Text(new Vec2D(width / 2 - 10 * scale, -14 * scale), $"{width:0}", 2.5);
            w.Text(new Vec2D(0, height + 25 * scale),
                $"{job}  FRAME ASSEMBLY · {(kind == "int" ? "INTERIOR" : "END-ZONE")} FRAMES ({b.FrameCount(kind)} OFF)  ·  K = {fs.K:0} mm knee struts  ·  roof 10°", 3.5);
            var sheet = Sheet($"{job}-S-{++n:000}", $"Frame assembly {(kind == "int" ? "interior" : "end-zone")} frames");
            Place(sheet, v, 420, 300);
        }

        // shop drawings, one per member mark
        foreach (var kind in Production.FrameKinds(b))
        {
            var batch = Production.FrameBatch(b, kind, "");
            foreach (var t in b.Frames[kind].Members)
            {
                int qty = batch.Qty.GetValueOrDefault(t.Mark + "L");
                int scale = Scale(t.Length, 720);
                var v = Drafting($"{Prefix}{job} {t.Mark}", scale);
                ShopDrawing(new Writer(doc, v, text, scale), job, t, qty);
                var sheet = Sheet($"{job}-S-{++n:000}", $"{t.Mark}L / {t.Mark}R  {t.Section.Short}");
                Place(sheet, v, 420, 320);
            }
        }

        // schedules: frame members by mark, secondary members by size, plates and joints, fixings and bracing
        var sch = Sheet($"{job}-S-{++n:000}", "Schedules");
        var frameList = MemberSchedule(doc, $"{Prefix}{job} frame member schedule", frames: true);
        var secondaryList = MemberSchedule(doc, $"{Prefix}{job} secondary member schedule", frames: false);
        var plates = PlateSchedule(doc, $"{Prefix}{job} plate schedule");
        schedules += new[] { frameList, secondaryList, plates }.Count(x => x is not null);
        if (frameList is not null) ScheduleSheetInstance.Create(doc, sch.Id, frameList.Id, P(20, 580));
        if (secondaryList is not null) ScheduleSheetInstance.Create(doc, sch.Id, secondaryList.Id, P(20, 400));
        if (plates is not null) ScheduleSheetInstance.Create(doc, sch.Id, plates.Id, P(330, 580));
        var fx = Drafting($"{Prefix}{job} fixing schedule", 1);
        Fixings(new Writer(doc, fx, text, 1), b);
        Place(sch, fx, 640, 420);
        return new Result(sheets, views, schedules, names);
    }

    static void ShopDrawing(Writer w, string job, MemberType t, int qty)
    {
        double L = t.Length, D = t.Section.D, fl = t.Section.Flange, gap = 40;
        int s = w.Scale;
        // web elevation, mid-depth at y = 0
        w.Rect(0, -D / 2, L, D / 2);
        w.Line(new Vec2D(0, 0), new Vec2D(L, 0));
        // flanges laid out above (FLT) and below (FLB)
        double ft0 = D / 2 + gap, fb0 = -D / 2 - gap - fl;
        w.Rect(0, ft0, L, ft0 + fl);
        w.Rect(0, fb0, L, fb0 + fl);
        w.Text(new Vec2D(-12 * s, ft0 + fl / 2), "FLT", 2.0);
        w.Text(new Vec2D(-12 * s, fb0 + fl / 2), "FLB", 2.0);
        w.Text(new Vec2D(-12 * s, 0), "WEB", 2.0);

        foreach (var h in t.Holes)
        {
            double dia = Dia(h.Type);
            double y = h.Face switch
            {
                Faces.Web => h.Y,
                Faces.FlangeTop => ft0 + Math.Clamp(h.Y, 0, fl),
                _ => fb0 + fl - Math.Clamp(h.Y, 0, fl),
            };
            w.Circle(new Vec2D(h.X, y), Math.Max(dia / 2, 0.6 * s));
        }
        foreach (var x in t.Stitches) w.Line(new Vec2D(x, -D / 2 - 8 * s), new Vec2D(x, -D / 2 - 3 * s));

        // running dimensions: every hole position from the leading end, and the spacing to the previous one
        var xs = t.Holes.Select(h => Math.Round(h.X, 1)).Distinct().OrderBy(x => x).ToList();
        double yDim = fb0 - 14 * s;
        w.Line(new Vec2D(0, yDim), new Vec2D(L, yDim));
        double last = 0;
        foreach (var x in xs.Append(L))
        {
            w.Line(new Vec2D(x, yDim - 2 * s), new Vec2D(x, yDim + 2 * s));
            w.Text(new Vec2D(x - 1.0 * s, yDim - 3 * s), Py.Fmt(x, 1), 1.8, Math.PI / 2, right: true);
            if (x - last > 6 * s) w.Text(new Vec2D((x + last) / 2 - 3 * s, yDim + 5 * s), Py.Fmt(x - last, 1), 1.6);
            last = x;
        }
        w.Line(new Vec2D(0, yDim - 2 * s), new Vec2D(0, yDim + 2 * s));

        // title and hole table
        var groups = t.Holes.GroupBy(h => (h.Face, h.Type, h.Gauge)).OrderBy(g => g.Key.Face).ThenBy(g => g.Key.Gauge).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"{job}  {t.Mark}L / {t.Mark}R   {t.Section.Short}   {t.Role}");
        sb.AppendLine($"Cut length {L:0.0} mm   ·   {t.Holes.Count} holes per channel   ·   qty {qty} + {qty}   ·   stitches {t.Stitches.Count} at ≤ 600");
        sb.AppendLine($"Start cut {t.StartCut:0.0}   end cut {t.EndCut:0.0}   ·   X from the leading end, Y from mid-depth (web) or the back of the web (flanges)");
        sb.AppendLine("HOLES   face  gauge  type   Ø mm   qty   Y mm");
        foreach (var g in groups)
            sb.AppendLine(string.Create(Inv, $"        {g.Key.Face,-5} {g.Key.Gauge,-5}  {g.Key.Type,-5}  {Dia(g.Key.Type),4:0}   {g.Count(),3}   {string.Join(" ", g.Select(h => Py.Fmt(h.Y, 1)).Distinct())}"));
        sb.Append("Every position from the UNIQUBE hole rules on fixed gauge lines; none drawn by hand. Punched on the line from the CNC file.");
        // a note hangs down from its insertion point: start it high enough to clear the top flange
        int lines = sb.ToString().Count(c => c == '\n') + 1;
        w.Text(new Vec2D(0, ft0 + fl + 12 * s + lines * 2.2 * 1.75 * s), sb.ToString(), 2.2, width: Math.Max(L, 160 * s));
    }

    static void Fixings(Writer w, BuildingModel b)
    {
        var sb = new StringBuilder("FIXINGS AND BRACING\n");
        foreach (var r in Site.Bom(b).Where(r => r.Group is "Fixings" or "Bracing"))
            sb.AppendLine(string.Create(Inv, $"{r.Item,-10} {r.Mark,-8} {r.Spec,-26} {r.Qty,6}{(r.Length > 0 ? $"   L {r.Length:0}" : "")}"));
        var q = Production.ConnectionQuantities(b);
        sb.AppendLine();
        sb.AppendLine("CONNECTIONS");
        foreach (var r in q) sb.AppendLine(string.Create(Inv, $"{r.Item,-34} {r.Mark,-12} {r.N,5}   bolts {r.Bolts,5}"));
        sb.AppendLine(string.Create(Inv, $"Bolts M16x45 8.8 HDG total {q.Sum(r => r.Bolts)} + 3 % spares"));
        w.Text(new Vec2D(0, 0), sb.ToString(), 2.2, width: 190);
    }

    /// <summary>Frame members (batches B01, B02) one row per mark; purlins, girts, gable members and rods one row per role, section and length.</summary>
    static ViewSchedule? MemberSchedule(Document doc, string name, bool frames)
    {
        var vs = ViewSchedule.CreateSchedule(doc, ElementId.InvalidElementId);
        vs.Name = name;
        var def = vs.Definition;
        var mark = frames ? Field(doc, def, "UQ_Mark", "Mark") : null;
        var role = Field(doc, def, "UQ_Role", "Role");
        var series = Field(doc, def, "UQ_Series", "Series");
        var depth = Field(doc, def, "UQ_Depth", "D");
        var thick = Field(doc, def, "UQ_Thickness", "t");
        var length = Field(doc, def, "UQ_CutLength", "Length");
        var batch = Field(doc, def, "UQ_Batch", "Batch");
        if (role is null || batch is null || length is null) { doc.Delete(vs.Id); return null; }
        def.AddField(ScheduleFieldType.Count).ColumnHeading = frames ? "Qty (pairs)" : "Qty";
        if (thick is not null) Mm(thick, 0.1);
        Mm(length, 0.1);
        def.AddFilter(new ScheduleFilter(batch.FieldId, ScheduleFilterType.HasValue));
        def.AddFilter(new ScheduleFilter(batch.FieldId, frames ? ScheduleFilterType.LessThanOrEqual : ScheduleFilterType.GreaterThan, "B02"));
        // Revit allows four sort/group fields; secondary members are all S series and the role implies the batch
        foreach (var f in frames ? new[] { mark } : new[] { role, depth, thick, length })
            if (f is not null) def.AddSortGroupField(new ScheduleSortGroupField(f.FieldId));
        def.IsItemized = false;
        def.ShowGrandTotal = true;
        def.ShowGrandTotalCount = true;
        return vs;
    }

    static void Mm(ScheduleField f, double accuracy)
    {
        try { f.SetFormatOptions(new FormatOptions(UnitTypeId.Millimeters) { Accuracy = accuracy }); }
        catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
    }

    static ViewSchedule? PlateSchedule(Document doc, string name)
    {
        var cat = new ElementId(BuiltInCategory.OST_StructConnections);
        var vs = ViewSchedule.CreateSchedule(doc, cat);
        vs.Name = name;
        var def = vs.Definition;
        var mark = Field(doc, def, "UQ_PlateMark", "Plate");
        if (mark is null) { doc.Delete(vs.Id); return null; }
        Field(doc, def, "UQ_ConnCode", "Joint");
        var bolts = Field(doc, def, "UQ_BoltCount", "Bolts");
        def.AddField(ScheduleFieldType.Count).ColumnHeading = "Qty";
        if (bolts is not null) bolts.DisplayType = ScheduleFieldDisplayType.Totals;
        def.AddFilter(new ScheduleFilter(mark.FieldId, ScheduleFilterType.HasValue));
        def.AddSortGroupField(new ScheduleSortGroupField(mark.FieldId));
        def.IsItemized = false;
        def.ShowGrandTotal = true;
        def.ShowGrandTotalCount = true;
        return vs;
    }

    static ScheduleField? Field(Document doc, ScheduleDefinition def, string param, string heading)
    {
        var sp = SharedParameterElement.Lookup(doc, SharedParams.Id(param));
        if (sp is null) return null;
        var sf = def.GetSchedulableFields().FirstOrDefault(f => f.ParameterId == sp.Id);
        if (sf is null) return null;
        var field = def.AddField(sf);
        field.ColumnHeading = heading;
        return field;
    }

    /// <summary>Deletes the sheets, drafting views and schedules of an earlier run (by name prefix).</summary>
    public static int Remove(Document doc)
    {
        var ids = new List<ElementId>();
        foreach (var v in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
            if (IsOurs(doc, v)) ids.Add(v.Id);
        foreach (var v in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
            if (!v.IsTemplate && v is ViewDrafting or ViewSchedule && v.Name.StartsWith(Prefix, StringComparison.Ordinal)) ids.Add(v.Id);
        int n = 0;
        foreach (var id in ids)
            try { if (doc.GetElement(id) is not null) { doc.Delete(id); n++; } }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        return n;
    }

    static bool IsOurs(Document doc, ViewSheet s)
    {
        string job = Storage.Read(Session.ProjectInfo(doc), Storage.Building, "Job");
        return job.Length > 0 && s.SheetNumber.StartsWith(job + "-S-", StringComparison.Ordinal);
    }

    static int Scale(double sizeMm, double paperMm)
    {
        foreach (int s in new[] { 5, 10, 20, 25, 50, 100, 200 })
            if (sizeMm / s <= paperMm) return s;
        return 200;
    }

    static double Dia(string type)
    {
        var digits = new string(type.SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return double.TryParse(digits, NumberStyles.Float, Inv, out var d) ? d : 18;
    }

    readonly record struct Vec2D(double X, double Y)
    {
        public static Vec2D operator +(Vec2D a, Vec2D b) => new(a.X + b.X, a.Y + b.Y);
        public static Vec2D operator -(Vec2D a, Vec2D b) => new(a.X - b.X, a.Y - b.Y);
        public static Vec2D operator *(Vec2D a, double k) => new(a.X * k, a.Y * k);
        public Vec2D Unit() { double l = Math.Sqrt(X * X + Y * Y); return l > 0 ? new(X / l, Y / l) : new(1, 0); }
    }

    /// <summary>Detail lines, circles and notes in a drafting view, in model millimetres; text sizes in paper millimetres.</summary>
    sealed class Writer(Document doc, View view, ElementId textType, int scale)
    {
        public int Scale => scale;
        readonly Dictionary<double, ElementId> _types = [];

        public void Line(Vec2D a, Vec2D b)
        {
            if (Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) < 0.5) return;
            doc.Create.NewDetailCurve(view, Autodesk.Revit.DB.Line.CreateBound(P(a.X, a.Y), P(b.X, b.Y)));
        }

        public void Rect(double x0, double y0, double x1, double y1)
        {
            Line(new(x0, y0), new(x1, y0)); Line(new(x1, y0), new(x1, y1));
            Line(new(x1, y1), new(x0, y1)); Line(new(x0, y1), new(x0, y0));
        }

        public void Circle(Vec2D c, double r) =>
            doc.Create.NewDetailCurve(view, Arc.Create(P(c.X, c.Y), F(r), 0, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY));

        public void Text(Vec2D at, string s, double paperMm, double rotation = 0, bool right = false, double width = 0)
        {
            var o = new TextNoteOptions(Type(paperMm))
            {
                HorizontalAlignment = right ? HorizontalTextAlignment.Right : HorizontalTextAlignment.Left,
                Rotation = rotation,
            };
            if (width > 0)
            {
                // the note width is in paper space and limited by the text type
                double paper = Math.Clamp(F(width) / scale, TextNote.GetMinimumAllowedWidth(doc, o.TypeId), TextNote.GetMaximumAllowedWidth(doc, o.TypeId));
                TextNote.Create(doc, view.Id, P(at.X, at.Y), paper, s, o);
            }
            else TextNote.Create(doc, view.Id, P(at.X, at.Y), s, o);
        }

        /// <summary>A text type of the given paper height (UQ 2.5 mm …), duplicated from the default once per size.</summary>
        ElementId Type(double paperMm)
        {
            if (_types.TryGetValue(paperMm, out var id)) return id;
            string name = string.Create(Inv, $"UQ {paperMm:0.0} mm");
            var t = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().FirstOrDefault(x => x.Name == name);
            if (t is null)
            {
                var src = (TextNoteType)doc.GetElement(textType);
                t = (TextNoteType)src.Duplicate(name);
                t.get_Parameter(BuiltInParameter.TEXT_SIZE)?.Set(F(paperMm));
                t.get_Parameter(BuiltInParameter.TEXT_FONT)?.Set("Consolas");
            }
            return _types[paperMm] = t.Id;
        }
    }
}
