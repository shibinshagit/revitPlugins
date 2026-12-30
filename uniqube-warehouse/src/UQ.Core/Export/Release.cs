using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UQ.Core.Building;
using UQ.Core.Frames;
using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Export;

public sealed record ReleaseOptions(string User, string AddinVersion, bool ExportJob = false, DateTime? Now = null,
    IReadOnlyList<string>? AcceptedWarnings = null,
    Func<string, IEnumerable<string>>? Extra = null,
    IReadOnlyList<Fault>? ModelFaults = null);

public sealed record ReleaseResult(string Folder, int Revision, IReadOnlyList<string> Files, IReadOnlyList<Fault> Check);

/// <summary>Writes one release folder &lt;Job&gt;_R&lt;nn&gt; (spec section 11). Never overwrites an earlier release.</summary>
public static class Release
{
    public static string CoreVersion => typeof(Release).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly UTF8Encoding Utf8 = new(false);

    public static int NextRevision(string root, string job)
    {
        if (!Directory.Exists(root)) return 1;
        int max = 0;
        foreach (var dir in Directory.GetDirectories(root, job + "_R*"))
            if (int.TryParse(Path.GetFileName(dir)[(job.Length + 2)..], NumberStyles.None, Inv, out int r)) max = Math.Max(max, r);
        return max + 1;
    }

    public static ReleaseResult Write(BuildingModel b, string root, ReleaseOptions o)
    {
        var check = BuildingChecks.Run(b, o.ExportJob);
        if (o.ModelFaults is not null) check.AddRange(o.ModelFaults);
        var errors = check.Where(f => f.Level == Level.Error).ToList();
        if (errors.Count > 0) throw new RuleViolationException($"release refused: {errors.Count} check errors", errors);

        var now = o.Now ?? DateTime.Now;
        string created = now.ToString("yyyy-MM-dd'T'HH:mm", Inv);
        string job = b.Design.Job;
        int rev = NextRevision(root, job);
        string folder = Path.Combine(root, $"{job}_R{rev:00}");
        Directory.CreateDirectory(folder);
        var files = new List<string>();
        string Sub(string name) { var p = Path.Combine(folder, name); Directory.CreateDirectory(p); return p; }
        void Text(string path, string text) { File.WriteAllText(path, text, Utf8); files.Add(path); }

        try
        {
            // cnc/: one production file per batch, read back before the folder is closed
            string cnc = Sub("cnc"), lists = Sub("lists"), plates = Sub("plates"), labels = Sub("labels"), reactions = Sub("reactions");
            Sub("drawings"); Sub("model");
            var batches = Production.FrameKinds(b).Select(k => (kind: k, batch: Production.FrameBatch(b, k, created))).ToList();
            foreach (var (kind, batch) in batches)
            {
                string path = Path.Combine(cnc, $"{job}_{batch.Name}.csv");
                CncFile.WriteFile(path, batch, o.ExportJob);
                var rb = CncFile.Verify(path, batch, o.ExportJob);
                if (rb.Count > 0) { File.Delete(path); throw new RuleViolationException($"read-back failed for {Path.GetFileName(path)}", rb); }
                files.Add(path);
                Text(Path.Combine(lists, $"cutting_list_{batch.Name}.csv"), CuttingList(b, kind, batch));
            }

            // lists/
            var q = Production.ConnectionQuantities(b);
            var sb = new StringBuilder("item,mark,qty,unit_kg,total_kg,bolts\r\n");
            foreach (var r in q) sb.Append(Inv, $"{r.Item},{r.Mark},{r.N},{r.Unit:0.000},{r.Kg:0.0},{r.Bolts}\r\n");
            Text(Path.Combine(lists, "connection_quantities.csv"), sb.ToString());

            sb = new StringBuilder("joint_type,bolts_per_joint,joints,bolts_total\r\n");
            int boltTotal = 0;
            foreach (var r in q.Where(r => r.Bolts > 0))
            {
                sb.Append(Inv, $"{r.Item} {r.Mark},{r.Bolts / Math.Max(1, r.N)},{r.N},{r.Bolts}\r\n");
                boltTotal += r.Bolts;
            }
            sb.Append(Inv, $"M16 8.8 HDG sets total,,,{boltTotal}\r\n");
            sb.Append(Inv, $"spares (+3 %),,,{(int)Math.Ceiling(boltTotal * 0.03)}\r\n");
            Text(Path.Combine(lists, "bolt_list.csv"), sb.ToString());

            var order = Production.PlateOrder(b);
            sb = new StringBuilder("mark,qty,grade,thickness_mm,finish,unit_kg,total_kg,dxf\r\n");
            foreach (var (mark, n, mass) in order)
            {
                var p = b.Catalogue.Find(mark);
                string dxf = Path.Combine(b.Catalogue.DxfFolder, mark + ".dxf");
                string dxfName = File.Exists(dxf) ? mark + ".dxf" : "";
                if (dxfName != "") { string to = Path.Combine(plates, dxfName); File.Copy(dxf, to, overwrite: false); files.Add(to); }
                sb.Append(Inv, $"{mark},{n},{p?.Grade ?? "S355JR"},{p?.T ?? 10:0},HDG,{mass:0.000},{mass * n:0.0},{dxfName}\r\n");
            }
            Text(Path.Combine(plates, "plate_order.csv"), sb.ToString());
            Text(Path.Combine(lists, "plate_order.csv"), sb.ToString());

            sb = new StringBuilder("uq_id,mark,role,section,frame_line,length_mm,batch,provisional\r\n");
            foreach (var m in b.Members)
                sb.Append(Inv, $"{m.UqId},{m.Mark},{m.Role},{m.Section.Id},{m.FrameLine},{m.Length:0.0},{m.Batch},{(m.Provisional ? "yes" : "no")}\r\n");
            Text(Path.Combine(lists, "members.csv"), sb.ToString());

            // labels/: one record per bundle for the label printer
            sb = new StringBuilder("release,bundle,mark,qty\r\n");
            foreach (var (_, batch) in batches)
                foreach (var p in batch.Parts) sb.Append(Inv, $"{job}_R{rev:00},{p.Bundle ?? batch.Name},{p.Mark},{batch.Qty[p.Mark]}\r\n");
            Text(Path.Combine(labels, "bundle_labels.csv"), sb.ToString());

            Text(Path.Combine(reactions, "base_reactions.csv"), Reactions(b));

            // site and UNIQUBE OS: bill of materials, erection order (braced bays first) and the project-tracking hand-off
            Text(Path.Combine(lists, "bom.csv"), Site.BomCsv(b));
            Text(Path.Combine(lists, "erection_order.csv"), Site.ErectionCsv(b));
            string os = Sub("os");
            string osPath = Path.Combine(os, $"{job}_R{rev:00}_uniqube_os.json");
            File.WriteAllBytes(osPath, Site.OsExport(b, $"{job}_R{rev:00}", now));
            files.Add(osPath);
            if (o.Extra is not null) files.AddRange(o.Extra(folder));

            // release.json, with the hash of every file in the folder
            var manifest = new Dictionary<string, object?>
            {
                ["job"] = job, ["revision"] = rev, ["date"] = now.ToString("yyyy-MM-dd'T'HH:mm:ss", Inv), ["user"] = o.User,
                ["designFile"] = Path.GetFileName(b.Design.Path), ["designSha256"] = b.Design.Sha256,
                ["addin"] = o.AddinVersion, ["uqCore"] = CoreVersion, ["rules"] = SigmaRules.RulesVersion, ["format"] = SigmaRules.Format,
                ["exportJob"] = o.ExportJob,
                ["check"] = new
                {
                    errors = 0, warnings = check.Count(f => f.Level == Level.Warning),
                    accepted = o.AcceptedWarnings ?? check.Where(f => f.Level == Level.Warning).Select(f => f.Message).ToList(),
                },
                ["batches"] = batches.Select(x => new { name = x.batch.Name, frames = x.kind, parts = x.batch.Parts.Count, pieces = x.batch.Qty.Values.Sum() }),
                ["notReleased"] = "Gable members, purlins and girts are modelled for coordination; their production files follow the extended toolkit rules (milestone M1).",
                ["files"] = files.Select(f => new { path = Path.GetRelativePath(folder, f).Replace('\\', '/'), sha256 = Sha(f) }),
            };
            string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(folder, "release.json"), json, Utf8);
            return new ReleaseResult(folder, rev, files, check);
        }
        catch
        {
            try { Directory.Move(folder, folder + "_FAILED_" + now.ToString("HHmmss", Inv)); } catch { }
            throw;
        }
    }

    public static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    static string CuttingList(BuildingModel b, string kind, CncFile.Batch batch)
    {
        var sb = new StringBuilder("seq,mark,hand,series,depth,thickness,length_mm,qty,holes,label,frame_lines\r\n");
        var lines = b.Members.Where(m => m.Type is not null && b.Design.FrameKindOfLine(m.FrameLine) == kind)
            .Select(m => m.FrameLine).Distinct().OrderBy(x => x).ToList();
        string fl = lines.Count == 0 ? "" : $"{lines.First()}-{lines.Last()}";
        int seq = 0;
        foreach (var p in batch.Parts)
        {
            seq++;
            string mark = p.Mark[..^1], hand = p.Mark[^1..];
            string label = $"{batch.Job} {p.Mark} L{Py.Fmt(p.Length, 0)}";
            sb.Append(Inv, $"{seq},{mark},{hand},{p.Series},{p.D},{Py.Fmt(p.T, 1)},{Py.Fmt(p.Length, 1)},{batch.Qty[p.Mark]},{p.Holes.Count},{label},{fl}\r\n");
        }
        return sb.ToString();
    }

    static string Reactions(BuildingModel b)
    {
        var sb = new StringBuilder("frames,support,case,H_kN,V_kN,M_kNm\r\n");
        if (!b.Design.Root.TryGetProperty("frames", out var frames)) return sb.ToString();
        foreach (var fr in frames.EnumerateObject())
        {
            if (!fr.Value.TryGetProperty("reactions", out var rs)) continue;
            foreach (var c in rs.EnumerateArray())
            {
                string name = c.TryGetProperty("name", out var nm) ? nm.ToString() : "";
                if (!c.TryGetProperty("R", out var R)) continue;
                int i = 0;
                foreach (var s in R.EnumerateArray())
                {
                    i++;
                    double H = s.TryGetProperty("H", out var h) ? h.GetDouble() : 0, V = s.TryGetProperty("V", out var v) ? v.GetDouble() : 0,
                        M = s.TryGetProperty("M", out var m) ? m.GetDouble() : 0;
                    sb.Append(Inv, $"{fr.Name},{i},\"{name.Replace("\"", "\"\"")}\",{H:0.00},{V:0.00},{M:0.00}\r\n");
                }
            }
        }
        return sb.ToString();
    }
}
