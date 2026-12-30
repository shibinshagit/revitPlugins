using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using UQ.Core.Building;
using UQ.Core.Rules;

namespace UQ.Revit;

/// <summary>Rules that need the model: R01 (built), R14 (design link), R16 (elements without a UQ id), R18 (edits after Check).</summary>
public static class ModelChecks
{
    public static List<Fault> Run(Document doc, BuildingModel b)
    {
        var e = new List<Fault>();
        var pi = Session.ProjectInfo(doc);
        string path = Storage.Read(pi, Storage.Building, "DesignFile");
        string sha = Storage.Read(pi, Storage.Building, "DesignSha256");
        if (b.Design.IsPreliminary) { }
        else if (File.Exists(path))
        {
            string now = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            if (now != sha) e.Add(Fault.Error("R14", $"design file {Path.GetFileName(path)} changed since import (hash); run Import design again"));
        }
        else e.Add(Fault.Warning("R14", $"design file {path} not found; the copy stored at import is used"));

        var existing = ModelSync.Existing(doc);
        var sigs = b.Members.ToDictionary(m => m.UqId, ShapeBuilder.Signature);
        foreach (var j in b.Joints.Where(j => j.Kind is "frame" or "base" or "bent")) sigs[j.UqId] = ShapeBuilder.Signature(j);
        foreach (var r in b.Rods) sigs[r.UqId] = ShapeBuilder.Signature(r);
        int missing = 0, differ = 0;
        foreach (var (id, sig) in sigs)
        {
            if (!existing.TryGetValue(id, out var ds)) { if (missing++ < 50) e.Add(Fault.Error("R01", $"{id}: in the design but not built; run Build / Update", id)); continue; }
            if (Storage.Read(ds, Storage.Element, "Signature") != sig && differ++ < 50)
                e.Add(Fault.Error("R14", $"{id}: model differs from the design; run Build / Update", id));
        }
        if (missing > 50) e.Add(Fault.Error("R01", $"… {missing - 50} more elements not built"));
        if (differ > 50) e.Add(Fault.Error("R14", $"… {differ - 50} more elements differ from the design"));
        foreach (var id in existing.Keys.Where(k => !sigs.ContainsKey(k)))
            e.Add(Fault.Warning("R14", $"{id}: UQ element no longer in the design (kept at the last Build)", id));

        var stray = new List<string>();
        foreach (var bic in SharedParams.MemberCategories.Concat([BuiltInCategory.OST_StructConnections]))
            foreach (var el in new FilteredElementCollector(doc).OfCategory(bic).WhereElementIsNotElementType())
                if (el is not DirectShape ds || ds.ApplicationId != Storage.AppId) stray.Add(el.Id.Value.ToString(CultureInfo.InvariantCulture));
        if (stray.Count > 0)
            e.Add(Fault.Warning("R16", $"{stray.Count} elements in UQ categories have no UQ id (hand-modelled; never touched by UQ Builder)",
                stray.Take(200).Select(s => "#" + s).ToArray()));
        return e;
    }

    /// <summary>Hash of every UQ element's id, signature and position, to detect edits after Check (R18).</summary>
    public static string State(Document doc)
    {
        var rows = new List<string>();
        foreach (var (id, ds) in ModelSync.Existing(doc))
        {
            var bb = ds.get_BoundingBox(null);
            string box = bb is null ? "" : string.Create(CultureInfo.InvariantCulture,
                $"{Units.Mm(bb.Min.X):0},{Units.Mm(bb.Min.Y):0},{Units.Mm(bb.Min.Z):0},{Units.Mm(bb.Max.X):0},{Units.Mm(bb.Max.Y):0},{Units.Mm(bb.Max.Z):0}");
            rows.Add($"{id}|{Storage.Read(ds, Storage.Element, "Signature")}|{box}");
        }
        rows.Sort(StringComparer.Ordinal);
        rows.Add(Storage.Read(Session.ProjectInfo(doc), Storage.Building, "DesignSha256"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", rows))))[..24];
    }

    /// <summary>Elements the faults point at (UQ ids or #element ids).</summary>
    public static List<ElementId> Resolve(Document doc, Fault f)
    {
        var existing = ModelSync.Existing(doc);
        var ids = new List<ElementId>();
        foreach (var t in f.Targets)
        {
            if (t.StartsWith('#') && long.TryParse(t[1..], out long n)) ids.Add(new ElementId(n));
            else if (existing.TryGetValue(t, out var ds)) ids.Add(ds.Id);
            else ids.AddRange(existing.Where(kv => SharedParams.Get(kv.Value, "UQ_Mark") == t).Select(kv => kv.Value.Id));
        }
        return ids;
    }
}
