using Autodesk.Revit.DB;
using UQ.Core.Building;
using UQ.Core.Catalogue;
using UQ.Core.Design;

namespace UQ.Revit;

/// <summary>The design link of a project (UQ.Building on Project Information) and the core model built from it.</summary>
public static class Session
{
    public static string DataFolder => Path.Combine(Path.GetDirectoryName(typeof(Session).Assembly.Location)!, "data");

    static (string path, DateTime stamp, PlateCatalogue cat)? _cat;

    public static PlateCatalogue Catalogue(Settings s)
    {
        string path = string.IsNullOrWhiteSpace(s.CataloguePath) ? Path.Combine(DataFolder, "catalogue.json") : s.CataloguePath;
        var stamp = File.GetLastWriteTimeUtc(path);
        if (_cat is { } c && c.path == path && c.stamp == stamp) return c.cat;
        var cat = PlateCatalogue.Load(path);
        _cat = (path, stamp, cat);
        return cat;
    }

    public static Element ProjectInfo(Document doc) => doc.ProjectInformation;

    public static bool HasDesign(Document doc) => Storage.Read(ProjectInfo(doc), Storage.Building, "DesignJson").Length > 0;

    /// <summary>The design file stored at import (exact bytes, base64), so the model can be rebuilt even if the file moved.</summary>
    public static DesignFile? StoredDesign(Document doc)
    {
        var pi = ProjectInfo(doc);
        string b64 = Storage.Read(pi, Storage.Building, "DesignJson");
        if (b64.Length == 0) return null;
        string path = Storage.Read(pi, Storage.Building, "DesignFile");
        string job = Storage.Read(pi, Storage.Building, "Job");
        return DesignFile.Parse(Convert.FromBase64String(b64), path, string.IsNullOrEmpty(job) ? null : job);
    }

    public static BuildingModel Model(Document doc, Settings s)
    {
        var d = StoredDesign(doc) ?? throw new InvalidOperationException("No design file imported. Run Import design first.");
        return Layout.Build(d, Catalogue(s), new LayoutOptions(s.ExportJob, s.PlaceSecondary));
    }

    public static string ReleaseRoot(Document doc, Settings s)
    {
        if (!string.IsNullOrWhiteSpace(s.ReleaseRoot)) return s.ReleaseRoot;
        string baseDir = !string.IsNullOrEmpty(doc.PathName) ? Path.GetDirectoryName(doc.PathName)! :
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(baseDir, "UQ Releases");
    }
}
