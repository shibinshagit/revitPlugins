using System.Globalization;
using System.Text.Json;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UQ.Core.Export;
using Level = UQ.Core.Rules.Level;

namespace UQ.Revit.Commands;

/// <summary>Runs Check, writes every output to a new release folder &lt;Job&gt;_R&lt;nn&gt; and records the release.
/// Refuses on any Check error, on joint utilisation over 1.00 and when the model changed after Check (R18).</summary>
[Transaction(TransactionMode.Manual)]
public sealed class ReleaseCommand : CommandBase
{
    protected override string Title => "Release";

    protected override Result Run(UIDocument uidoc, Log log)
    {
        var doc = uidoc.Document;
        if (!Session.HasDesign(doc)) throw new Refusal("No design file imported.", "Run Import design, Build / Update and Check first.");
        var s = Settings.Load();
        var pi = Session.ProjectInfo(doc);

        string last = Storage.Read(pi, Storage.Building, "LastCheck");
        var parts = last.Split('|');
        string state = ModelChecks.State(doc);
        if (parts.Length < 3) throw new Refusal("R18: Check has not been run on this model.", "Run Check, then Release.");
        if (parts[1] != state) throw new Refusal("R18: the model changed after the last Check.", $"Last Check {parts[0]}. Run Check again before Release.");

        var (faults, _) = CheckCommand.RunAll(doc, s);
        var errors = faults.Where(f => f.Level == Level.Error).ToList();
        if (errors.Count > 0)
            throw new Refusal($"Check has {errors.Count} errors.", string.Join("\n", errors.Take(40).Select(f => f.ToString())));
        var warnings = faults.Where(f => f.Level == Level.Warning).ToList();
        if (warnings.Count > 0)
        {
            var td = new TaskDialog("UQ Builder")
            {
                MainInstruction = $"Accept {warnings.Count} warnings for this release?",
                MainContent = string.Join("\n", warnings.Take(25).Select(f => f.ToString())),
                FooterText = "Accepted warnings are written into release.json with your user name.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
            };
            if (td.Show() != TaskDialogResult.Yes) return Result.Cancelled;
        }

        var b = Session.Model(doc, s);
        string root = Session.ReleaseRoot(doc, s);
        log.Line($"release root {root}");
        var modelFaults = ModelChecks.Run(doc, b);
        var r = Release.Write(b, root, new ReleaseOptions(
            Environment.UserName, $"UQ Builder {App.Version} (Revit {doc.Application.VersionNumber})", s.ExportJob,
            AcceptedWarnings: warnings.Select(w => $"{w} (accepted by {Environment.UserName})").ToList(),
            Extra: folder => s.ReleaseIfc ? Ifc(doc, Path.Combine(folder, "model"), b.Design.Job, log) : [],
            ModelFaults: modelFaults));
        log.Line($"released {r.Folder}: {r.Files.Count} files");

        string rev = $"R{r.Revision:00}";
        Commit(doc, "UQ release record", () =>
        {
            var history = Storage.Read(pi, Storage.Building, "Releases");
            var entry = JsonSerializer.Serialize(new
            {
                revision = rev, date = DateTime.Now.ToString("s", CultureInfo.InvariantCulture), user = Environment.UserName,
                folder = r.Folder, design = b.Design.Sha256, warnings = warnings.Count,
            });
            Storage.Set(pi, Storage.Building, new Dictionary<string, string> { ["Releases"] = (history.Length > 0 ? history + "\n" : "") + entry });
            foreach (var (_, ds) in ModelSync.Existing(doc))
            {
                if (Storage.Read(ds, Storage.Element, "Kind") != "member") continue;
                SharedParams.Set(ds, "UQ_Revision", rev);
                if (SharedParams.Get(ds, "UQ_Status") is "" or "MODELLED") SharedParams.Set(ds, "UQ_Status", "RELEASED");
            }
        });
        // The release record changes UQ_Status, not geometry; keep Check valid for the same state.
        string newState = ModelChecks.State(doc);
        Commit(doc, "UQ release check state", () =>
            Storage.Set(pi, Storage.Building, new Dictionary<string, string> { ["LastCheck"] = string.Join("|", parts.Take(1).Append(newState).Concat(parts.Skip(2))) }));

        string copied = "";
        if (!string.IsNullOrWhiteSpace(s.LineFolder))
        {
            try
            {
                Directory.CreateDirectory(s.LineFolder);
                foreach (var f in Directory.GetFiles(Path.Combine(r.Folder, "cnc"), "*.csv"))
                    File.Copy(f, Path.Combine(s.LineFolder, Path.GetFileName(f)), overwrite: true);
                copied = $"\nProduction files copied to the line folder {s.LineFolder}.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                copied = $"\nCould not copy to the line folder {s.LineFolder}: {ex.Message}";
                log.Line(copied.Trim());
            }
        }

        var done = new TaskDialog("UQ Builder")
        {
            MainInstruction = $"{b.Design.Job} {rev} released",
            MainContent = $"{r.Files.Count} files in\n{r.Folder}{copied}\n\nThe production files were read back from disk and pass the line rules (R02 to R07, R19).",
            CommonButtons = TaskDialogCommonButtons.Close,
        };
        done.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the release folder");
        if (done.Show() == TaskDialogResult.CommandLink1)
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{r.Folder}\"") { UseShellExecute = true });
        return Result.Succeeded;
    }

    static IEnumerable<string> Ifc(Document doc, string folder, string job, Log log)
    {
        Directory.CreateDirectory(folder);
        string name = job + "_coordination";
        try
        {
            using var t = new Transaction(doc, "UQ IFC export");
            t.Start();
            var opt = new IFCExportOptions { FileVersion = IFCVersion.IFC4RV, ExportBaseQuantities = false };
            opt.AddOption("ExportUserDefinedPsets", "false");
            opt.AddOption("ExportInternalRevitPropertySets", "true");
            doc.Export(folder, name, opt);
            t.RollBack();
        }
        catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException or InvalidOperationException)
        {
            log.Line("IFC export failed: " + ex.Message);
            return [];
        }
        string path = Path.Combine(folder, name + ".ifc");
        return File.Exists(path) ? [path] : [];
    }
}
