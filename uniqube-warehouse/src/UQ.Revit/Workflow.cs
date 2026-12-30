using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Building;
using UQ.Core.Design;
using UQ.Core.Export;
using UQ.Core.Rules;
using UQ.Revit.Commands;
using Level = UQ.Core.Rules.Level;

namespace UQ.Revit;

/// <summary>The model steps of the warehouse wizard. Each step is one transaction group with its own log entry:
/// a failed step leaves the model as it was.</summary>
public sealed class Workflow(UIDocument uidoc)
{
    public Document Doc => uidoc.Document;
    public Settings Settings { get; private set; } = Settings.Load();
    public void ReloadSettings() => Settings = Settings.Load();

    public sealed record BuildReport(BuildingModel Model, string DesignPath, int Created, int Updated, int Unchanged, int Deleted,
        int Grids, int Levels, IReadOnlyList<string> Problems, ElementId View3D, double Seconds);

    public sealed record CheckReport(List<Fault> Faults, int Errors, int Warnings, string State);

    /// <summary>Runs one step in a transaction group; commits it when the step returns, rolls back when it throws.</summary>
    public T Step<T>(string title, Func<Log, T> body)
    {
        using var log = new Log(Doc, title);
        using var tg = new TransactionGroup(Doc, "UQ " + title);
        tg.Start();
        try
        {
            var r = body(log);
            tg.Assimilate();
            log.Result = "ok";
            return r;
        }
        catch (Exception ex)
        {
            if (tg.HasStarted()) tg.RollBack();
            log.Line(ex.ToString());
            log.Result = ex is Refusal or RuleViolationException ? "refused" : "failed";
            throw;
        }
    }

    /// <summary>Where the engine's design files are kept: next to the release folders.</summary>
    public string DesignFolder => Path.Combine(Path.GetDirectoryName(Session.ReleaseRoot(Doc, Settings).TrimEnd('\\', '/'))!, "UQ Designs");

    /// <summary>Saves the design file, writes it into the model (project information, grids, levels) and builds every member,
    /// plate, base and rod. Returns null when the user keeps the model (deletions dialog cancelled).</summary>
    public BuildReport? Build(EngineResult er, Action<string> progress) => Step("Build warehouse", log =>
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Directory.CreateDirectory(DesignFolder);
        string path = Path.Combine(DesignFolder, $"fd_{er.Input.Job}.json");
        File.WriteAllBytes(path, er.Json);
        var d = DesignFile.Parse(er.Json, path);
        progress($"Reading {Path.GetFileName(path)}  ·  sha256 {d.Sha256[..12]}");
        log.Line($"design {path} sha256 {d.Sha256}");

        var b = Layout.Build(d, Session.Catalogue(Settings), new LayoutOptions(Settings.ExportJob, true));
        var sync = new ModelSync(Doc, b);
        var delete = BuildCommand.AskDeletions(Doc, sync, log);
        if (delete is null) return null;

        int grids = 0, levels = 0;
        CommandBase.Commit(Doc, "UQ design", () => (_, grids, levels) = ImportDesignCommand.Apply(Doc, d, er.Json, path));
        progress($"Grids {d.FrameLines + d.NSpans + 1}  ·  levels: top of base plate, eave, ridge");
        CommandBase.Commit(Doc, "UQ build", () => sync.Run(delete));
        foreach (var p in sync.Problems) log.Line("  problem: " + p);

        int frames = b.Members.Count(m => m.Group == "Frames");
        progress($"Frame lines {d.FrameLines}  ·  {frames} frame members  ·  {b.Joints.Count(j => j.Kind == "frame")} plates  ·  {b.Joints.Count(j => j.Kind == "base")} bases");
        progress($"Purlins {b.Members.Count(m => m.Role == "PURLIN")}  ·  girts {b.Members.Count(m => m.Role == "GIRT")}  ·  gable members {b.Members.Count(m => m.Group == "Gables")}");
        progress($"Bracing: {b.BracedBays.Count} braced bay(s), {b.Rods.Count} rods");
        progress($"Created {sync.Created}  ·  updated {sync.Updated}  ·  unchanged {sync.Unchanged}  ·  deleted {sync.Deleted}  ({sw.Elapsed.TotalSeconds:0.0} s)");
        log.Line($"created {sync.Created}, updated {sync.Updated}, unchanged {sync.Unchanged}, deleted {sync.Deleted}");

        ElementId view = ElementId.InvalidElementId;
        CommandBase.Commit(Doc, "UQ 3D view", () => view = View3DOf(Doc, d.Job).Id);
        return new BuildReport(b, path, sync.Created, sync.Updated, sync.Unchanged, sync.Deleted, grids, levels, sync.Problems, view, sw.Elapsed.TotalSeconds);
    });

    /// <summary>An isometric 3D view "UQ 3D {job}" showing the building, made once.</summary>
    public static View3D View3DOf(Document doc, string job)
    {
        string name = $"UQ 3D {job}";
        var v = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().FirstOrDefault(x => !x.IsTemplate && x.Name == name);
        if (v is not null) return v;
        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>().First(x => x.ViewFamily == ViewFamily.ThreeDimensional);
        v = View3D.CreateIsometric(doc, vft.Id);
        v.Name = name;
        v.DetailLevel = ViewDetailLevel.Fine;
        v.DisplayStyle = DisplayStyle.ShadingWithEdges;
        v.SetOrientation(new ViewOrientation3D(new XYZ(-1, -1, 1), new XYZ(1, 1, 2).Normalize(), new XYZ(1, 1, -1).Normalize()));
        return v;
    }

    public CheckReport Check() => Step("Check", log =>
    {
        var (faults, state) = CheckCommand.RunAll(Doc, Settings);
        int errors = faults.Count(f => f.Level == Level.Error), warnings = faults.Count(f => f.Level == Level.Warning);
        foreach (var f in faults) log.Line("  " + f);
        log.Line($"{errors} errors, {warnings} warnings; state {state}");
        CommandBase.Commit(Doc, "UQ check record", () =>
            Storage.Set(Session.ProjectInfo(Doc), Storage.Building, new Dictionary<string, string>
            {
                ["LastCheck"] = string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-ddTHH:mm:ss}|{state}|{errors}|{warnings}|{Environment.UserName}"),
            }));
        return new CheckReport(faults, errors, warnings, state);
    });

    public Drawings.Result MakeDrawings(BuildingModel b) => Step("Drawings", log =>
    {
        Drawings.Result r = null!;
        CommandBase.Commit(Doc, "UQ drawings", () => r = Drawings.Create(Doc, b));
        foreach (var n in r.Names) log.Line("  " + n);
        return r;
    });

    public ReleaseCommand.Outcome? Release(Func<List<Fault>, bool> acceptWarnings) =>
        Step("Release", log => ReleaseCommand.Execute(Doc, Settings, log, acceptWarnings));

    public ProductionLogCommand.Summary ProductionLog(string path) =>
        Step("Production log", log => ProductionLogCommand.Apply(Doc, path, log));
}
