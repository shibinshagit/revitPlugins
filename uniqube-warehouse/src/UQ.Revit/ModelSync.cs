using System.Globalization;
using Autodesk.Revit.DB;
using UQ.Core;
using UQ.Core.Building;
using UQ.Core.Model;

namespace UQ.Revit;

/// <summary>Creates, updates and deletes UQ Builder elements by UQ id. Elements without a UQ id are never touched.</summary>
public sealed class ModelSync(Document doc, BuildingModel b)
{
    public int Created, Updated, Unchanged, Deleted;
    public readonly List<string> Problems = [];

    public static Dictionary<string, DirectShape> Existing(Document doc)
    {
        var d = new Dictionary<string, DirectShape>();
        foreach (var e in new FilteredElementCollector(doc).OfClass(typeof(DirectShape)).Cast<DirectShape>())
            if (e.ApplicationId == Storage.AppId && !string.IsNullOrEmpty(e.ApplicationDataId)) d[e.ApplicationDataId] = e;
        return d;
    }

    /// <summary>UQ ids the core wants in the model (members and joints that have geometry).</summary>
    public HashSet<string> Wanted() =>
        [.. b.Members.Select(m => m.UqId), .. b.Joints.Where(HasGeometry).Select(j => j.UqId), .. b.Rods.Select(r => r.UqId)];

    static bool HasGeometry(JointInstance j) => j.Kind is "frame" or "base" or "bent";

    public void Run(IReadOnlyCollection<string> delete)
    {
        var existing = Existing(doc);
        var mats = Materials.Ensure(doc);
        var steel = new SolidOptions(mats.Steel, ElementId.InvalidElementId);
        var prov = new SolidOptions(mats.Provisional, ElementId.InvalidElementId);
        var plate = new SolidOptions(mats.Plate, ElementId.InvalidElementId);

        foreach (var m in b.Members)
        {
            string sig = ShapeBuilder.Signature(m);
            var cat = m.Category == MemberCategory.Column ? BuiltInCategory.OST_StructuralColumns : BuiltInCategory.OST_StructuralFraming;
            if (existing.TryGetValue(m.UqId, out var ds) && Storage.Read(ds, Storage.Element, "Signature") == sig) { Unchanged++; continue; }
            try
            {
                var geo = ShapeBuilder.Member(m, m.Provisional ? prov : steel);
                ds = Place(ds, cat, m.UqId, geo, out bool created);
                if (created) Created++; else Updated++;
                WriteMember(ds, m, sig);
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException or ArgumentException or InvalidOperationException)
            {
                Problems.Add($"{m.UqId}: {ex.Message}");
            }
        }

        foreach (var j in b.Joints.Where(HasGeometry))
        {
            string sig = ShapeBuilder.Signature(j);
            if (existing.TryGetValue(j.UqId, out var ds) && Storage.Read(ds, Storage.Element, "Signature") == sig) { Unchanged++; continue; }
            try
            {
                var geo = j.Kind switch
                {
                    "frame" => ShapeBuilder.FramePlate(j, b.Catalogue[j.Mark], plate),
                    "base" => ShapeBuilder.Base(j, b.Catalogue, plate),
                    _ => ShapeBuilder.Bent(j, prov),
                };
                ds = Place(ds, BuiltInCategory.OST_StructConnections, j.UqId, geo, out bool created);
                if (created) Created++; else Updated++;
                WriteJoint(ds, j, sig);
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException or ArgumentException or InvalidOperationException)
            {
                Problems.Add($"{j.UqId}: {ex.Message}");
            }
        }

        foreach (var r in b.Rods)
        {
            string sig = ShapeBuilder.Signature(r);
            if (existing.TryGetValue(r.UqId, out var ds) && Storage.Read(ds, Storage.Element, "Signature") == sig) { Unchanged++; continue; }
            try
            {
                ds = Place(ds, BuiltInCategory.OST_StructuralFraming, r.UqId, ShapeBuilder.Rod(r, steel), out bool created);
                if (created) Created++; else Updated++;
                Storage.Set(ds, Storage.Element, new Dictionary<string, string> { ["UqId"] = r.UqId, ["Kind"] = "rod", ["Mark"] = r.Mark, ["Signature"] = sig });
                ds.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.Set(r.UqId);
                ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set($"M{r.Dia:0} {(r.Kind == "ROOF" ? "roof" : "wall")} bracing rod, bay {r.Bay + 1}");
                SharedParams.Set(ds, "UQ_Role", r.Kind == "ROOF" ? "ROD_ROOF" : "ROD_WALL");
                SharedParams.Set(ds, "UQ_Mark", $"{r.Mark}{r.Dia:0}");
                SharedParams.SetMm(ds, "UQ_CutLength", r.Length);
                SharedParams.Set(ds, "UQ_Batch", "RODS");
                if (string.IsNullOrEmpty(SharedParams.Get(ds, "UQ_Status"))) SharedParams.Set(ds, "UQ_Status", "MODELLED");
            }
            catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException or ArgumentException or InvalidOperationException)
            {
                Problems.Add($"{r.UqId}: {ex.Message}");
            }
        }

        foreach (var id in delete)
            if (existing.TryGetValue(id, out var ds)) { doc.Delete(ds.Id); Deleted++; }
    }

    DirectShape Place(DirectShape? ds, BuiltInCategory cat, string uqId, List<GeometryObject> geo, out bool created)
    {
        var catId = new ElementId(cat);
        if (!DirectShape.IsValidCategoryId(catId, doc)) catId = new ElementId(BuiltInCategory.OST_GenericModel);
        created = false;
        if (ds is not null && ds.Category?.Id != catId) { doc.Delete(ds.Id); ds = null; }
        if (ds is null)
        {
            ds = DirectShape.CreateElement(doc, catId);
            ds.ApplicationId = Storage.AppId;
            ds.ApplicationDataId = uqId;
            created = true;
        }
        ds.SetShape(geo);
        ds.SetName(uqId);
        return ds;
    }

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    void WriteMember(DirectShape ds, MemberInstance m, string sig)
    {
        Storage.Set(ds, Storage.Element, new Dictionary<string, string>
        {
            ["UqId"] = m.UqId, ["Kind"] = m.Group == "Frames" ? "member" : m.Group.ToLowerInvariant(), ["Mark"] = m.Mark, ["Signature"] = sig,
        });
        if (m.Type is not null)
        {
            Storage.Set(ds, Storage.Holes, new Dictionary<string, string>
            {
                ["Holes"] = string.Join("\n", m.Type.Holes.Select(h =>
                    $"{Py.Fmt(h.X, 1)};{h.Face};{Py.Fmt(h.Y, 1)};{h.Type};{h.Gauge};{h.Source}")),
                ["LeadingEnd"] = "START",
            });
            Storage.Set(ds, Storage.Stitches, new Dictionary<string, string>
            {
                ["Positions"] = string.Join(";", m.Type.Stitches.Select(x => Py.Fmt(x, 1))), ["PackerMark"] = "PK-1",
            });
        }
        ds.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.Set(m.UqId);
        ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(m.Provisional
            ? "Provisional: placed from the design geometry; holes and production file follow the extended toolkit rules (M1)."
            : $"{m.Section.Short} {m.Mark}");
        SharedParams.Set(ds, "UQ_Series", m.Section.Series);
        SharedParams.SetMm(ds, "UQ_Depth", m.Section.D);
        SharedParams.SetMm(ds, "UQ_Thickness", m.Section.T);
        SharedParams.Set(ds, "UQ_Pair", m.Section.Pair ? 1 : 0);
        SharedParams.Set(ds, "UQ_Role", m.Role);
        SharedParams.Set(ds, "UQ_Mark", m.Mark);
        SharedParams.Set(ds, "UQ_Hand", m.Type is not null ? "L+R" : "");
        SharedParams.Set(ds, "UQ_LeadingEnd", "START");
        SharedParams.SetMm(ds, "UQ_CutLength", m.Length);
        SharedParams.SetMm(ds, "UQ_StartCut", m.StartCut);
        SharedParams.SetMm(ds, "UQ_EndCut", m.EndCut);
        SharedParams.Set(ds, "UQ_FrameLine", m.FrameLine > 0 ? m.FrameLine.ToString(Inv) : "");
        SharedParams.Set(ds, "UQ_Batch", m.Batch);
        SharedParams.Set(ds, "UQ_Bundle", m.Batch);
        if (string.IsNullOrEmpty(SharedParams.Get(ds, "UQ_Status"))) SharedParams.Set(ds, "UQ_Status", "MODELLED");
    }

    void WriteJoint(DirectShape ds, JointInstance j, string sig)
    {
        Storage.Set(ds, Storage.Element, new Dictionary<string, string>
        {
            ["UqId"] = j.UqId, ["Kind"] = j.Kind, ["Mark"] = j.Mark, ["Signature"] = sig,
        });
        Storage.Set(ds, Storage.Joint, new Dictionary<string, string>
        {
            ["JointId"] = j.UqId, ["Code"] = j.Code, ["PlateMark"] = j.Mark, ["BoltCount"] = j.Bolts.ToString(Inv),
            ["BoltSpec"] = BoltSpec, ["Members"] = string.Join(";", j.Members), ["Utilisation"] = "",
        });
        ds.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.Set(j.UqId);
        SharedParams.Set(ds, "UQ_ConnCode", j.Code);
        SharedParams.Set(ds, "UQ_PlateMark", j.Mark);
        SharedParams.Set(ds, "UQ_BoltCount", j.Bolts);
        SharedParams.Set(ds, "UQ_BoltSpec", BoltSpec);
        SharedParams.Set(ds, "UQ_JointId", j.UqId);
    }

    public const string BoltSpec = "M16x45 8.8 HDG + 2 washers";
}

public static class Materials
{
    public sealed record Set(ElementId Steel, ElementId Plate, ElementId Provisional);

    public static Set Ensure(Document doc) => new(
        Get(doc, "UQ Steel HDG", new Color(168, 172, 178), 0),
        Get(doc, "UQ Plate S355", new Color(96, 118, 150), 0),
        Get(doc, "UQ Provisional", new Color(120, 190, 235), 35));

    static ElementId Get(Document doc, string name, Color c, int transparency)
    {
        var m = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().FirstOrDefault(x => x.Name == name);
        if (m is not null) return m.Id;
        var id = Material.Create(doc, name);
        var mat = (Material)doc.GetElement(id);
        mat.Color = c;
        mat.Transparency = transparency;
        mat.UseRenderAppearanceForShading = false;
        return id;
    }
}
