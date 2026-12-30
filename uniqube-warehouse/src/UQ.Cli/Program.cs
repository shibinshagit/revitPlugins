using System.Text.Json;
using UQ.Core;
using UQ.Core.Building;
using UQ.Core.Catalogue;
using UQ.Core.Design;
using UQ.Core.Export;
using UQ.Core.Rules;

namespace UQ.Cli;

public static class Program
{
    const string Usage = """
        uq — UQ Builder core without Revit

          uq list    <design.json>                       frames, members and joints
          uq check   <design.json> [--export]            import validation and rule checks
          uq export  <design.json> <out-folder> [--created 2026-12-18T12:00] [--export]
                                                         production files, one per frame batch
          uq compare <design.json> <golden.csv>          frame batch against a golden file (JOB time stamp ignored)
          uq compare-quantities <design.json> <expected_connection_quantities.json>
          uq release <design.json> <release-root> [--export] [--user name]

          --catalogue <catalogue.json>   plate catalogue (default: data/catalogue.json next to uq)
          --job <JOB>                    job number (default: from the file name, fd_QW-12.json gives QW12)
        """;

    public static int Main(string[] args)
    {
        try { return Run(args, Console.Out); }
        catch (RuleViolationException ex) { Console.Error.WriteLine(ex.Message); return 2; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
    }

    public static int Run(string[] args, TextWriter o)
    {
        var pos = new List<string>();
        var opt = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                string k = args[i][2..];
                bool flag = k is "export";
                opt[k] = flag ? "1" : (i + 1 < args.Length ? args[++i] : "");
            }
            else pos.Add(args[i]);
        }
        if (pos.Count == 2 && pos[0] == "fsm-table")
        {
            File.WriteAllText(pos[1], UQ.Core.Analysis.BucklingTable.Generate());
            o.WriteLine("written " + pos[1]);
            return 0;
        }
        if (pos.Count == 2 && pos[0] == "calibrate") return Calibrate.Run(pos[1], o);
        if (pos.Count >= 1 && pos[0] == "design") return Design(opt, o);
        if (pos.Count < 2) { o.WriteLine(Usage); return pos.Count == 0 ? 0 : 1; }
        string cmd = pos[0];
        var design = DesignFile.Load(pos[1], opt.GetValueOrDefault("job"));
        bool export = opt.ContainsKey("export");
        var import = design.Validate();
        if (import.Count > 0)
        {
            foreach (var f in import) o.WriteLine(f);
            o.WriteLine($"design file refused: {import.Count} faults");
            return 2;
        }
        var cat = PlateCatalogue.Load(opt.GetValueOrDefault("catalogue") ?? PlateCatalogue.DefaultPath());
        var b = Layout.Build(design, cat, new LayoutOptions(export));

        switch (cmd)
        {
            case "list": return List(b, o);
            case "check":
            {
                var faults = BuildingChecks.Run(b, export);
                foreach (var f in faults) o.WriteLine(f);
                int errors = faults.Count(f => f.Level == Level.Error);
                o.WriteLine($"{design.Job}: {errors} errors, {faults.Count(f => f.Level == Level.Warning)} warnings");
                return errors > 0 ? 2 : 0;
            }
            case "export":
            {
                Need(pos, 3);
                if (b.Design.IsPreliminary) throw new RuleViolationException("export refused: preliminary design, not designed", b.Design.CheckUtilisation());
                Directory.CreateDirectory(pos[2]);
                string created = opt.GetValueOrDefault("created") ?? DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm");
                foreach (var kind in Production.FrameKinds(b))
                {
                    var batch = Production.FrameBatch(b, kind, created);
                    string path = Path.Combine(pos[2], $"{design.Job}_{batch.Name}_{Production.BatchTitle(kind)}.csv");
                    CncFile.WriteFile(path, batch, export);
                    var rb = CncFile.Verify(path, batch, export);
                    if (rb.Count > 0) { File.Delete(path); throw new RuleViolationException("read-back failed", rb); }
                    o.WriteLine($"{path}  {batch.Parts.Count} parts, {batch.Qty.Values.Sum()} pieces");
                }
                return 0;
            }
            case "compare":
            {
                Need(pos, 3);
                var golden = File.ReadAllLines(pos[2]);
                var batch = Production.FrameBatch(b, "int", golden[0].Split(',')[^1]);
                var mine = CncFile.Write(batch, export).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                int diffs = 0;
                for (int i = 1; i < Math.Max(mine.Length, golden.Length); i++)
                {
                    string a = i < mine.Length ? mine[i] : "<none>", g = i < golden.Length ? golden[i] : "<none>";
                    if (a != g) { if (diffs++ < 20) o.WriteLine($"line {i + 1}: uq '{a}'  golden '{g}'"); }
                }
                o.WriteLine(diffs == 0 ? $"identical: {golden.Length} lines" : $"{diffs} lines differ");
                return diffs == 0 ? 0 : 3;
            }
            case "compare-quantities":
            {
                Need(pos, 3);
                using var doc = JsonDocument.Parse(File.ReadAllBytes(pos[2]));
                var key = doc.RootElement.EnumerateObject().Select(p => p.Name).FirstOrDefault(n => n.Replace("-", "") == design.Job);
                if (key is null) { o.WriteLine($"{design.Job} not in {pos[2]}"); return 1; }
                var (ok, lines) = Golden.CompareQuantities(b, doc.RootElement.GetProperty(key));
                foreach (var l in lines) o.WriteLine(l);
                return ok ? 0 : 3;
            }
            case "release":
            {
                Need(pos, 3);
                var r = Release.Write(b, pos[2], new ReleaseOptions(opt.GetValueOrDefault("user") ?? Environment.UserName, "cli " + Release.CoreVersion, export));
                o.WriteLine($"released {r.Folder} ({r.Files.Count} files)");
                return 0;
            }
            default: o.WriteLine(Usage); return 1;
        }
    }

    static int Design(Dictionary<string, string> opt, TextWriter o)
    {
        double N(string k, double d) => opt.TryGetValue(k, out var v) ? double.Parse(v, System.Globalization.CultureInfo.InvariantCulture) : d;
        var inp = new UQ.Core.Analysis.DesignInput
        {
            Job = opt.GetValueOrDefault("job") ?? "QW1", NSpans = (int)N("spans", 1), Span = N("span", 12), Length = N("length", 60),
            Bay = N("bay", 3), Eave = N("eave", 6), V = N("wind", 45), Exposure = opt.GetValueOrDefault("exposure") ?? "C",
            Knee = N("knee", 0), BracedBays = (int)N("braced", 0),
        };
        var r = Engine.Run(inp, s => o.WriteLine("  " + s));
        o.WriteLine($"{inp.Job}: {(r.Passes ? "PASS" : "FAIL")}  {r.SteelKg:0} kg  {r.KgPerM2:0.0} kg/m²  knee {r.Geo.K} m");
        foreach (var (k, s) in r.Sel.OrderBy(kv => kv.Key)) o.WriteLine($"  {k,-12} {s.Id}");
        foreach (var row in r.Rows.OrderByDescending(x => x.U).Take(int.Parse(opt.GetValueOrDefault("rows") ?? "12")))
            o.WriteLine($"  {row.U,6:0.000}  {row.Group} / {row.Name} {row.Section}  [{row.Combo}] {row.Check}");
        if (opt.TryGetValue("out", out var path)) { File.WriteAllBytes(path, r.Json); o.WriteLine("written " + path); }
        return r.Passes ? 0 : 2;
    }

    static void Need(List<string> pos, int n)
    {
        if (pos.Count < n) throw new InvalidOperationException("missing argument; run uq without arguments for help");
    }

    static int List(BuildingModel b, TextWriter o)
    {
        var d = b.Design;
        o.WriteLine($"{d.Job}: {d.NSpans} × {d.SpanM} m spans, {d.LengthM} m long, eave {d.EaveM} m, bay {d.BayM} m, K {d.KneeColM} m");
        o.WriteLine($"frame lines {d.FrameLines}: 2 gables, {d.NEnd} end-zone ({d.EndFramesPerEnd} per end), {d.NInt} interior");
        foreach (var fs in b.Frames.Values)
        {
            o.WriteLine($"  {fs.Kind} frames ({b.FrameCount(fs.Kind)}): column {fs.Column.Id}, rafter {fs.Rafter.Id}" +
                        (d.NSpans > 1 ? $", valley column {fs.ValleyColumn.Id}" : ""));
            foreach (var m in fs.Members)
                o.WriteLine($"    {m.Mark,-8} {m.Role,-8} {m.Section.Id,-10} L {Py.Fmt(m.Length, 1),8}  holes {m.Holes.Count,3}  stitches {m.Stitches.Count}");
        }
        foreach (var g in b.Members.GroupBy(m => m.Group))
            o.WriteLine($"  {g.Key}: {g.Count()} members{(g.Any(m => m.Provisional) ? " (provisional)" : "")}");
        foreach (var g in b.Joints.GroupBy(j => j.Code).OrderBy(g => g.Key))
            o.WriteLine($"  joints {g.Key}: {g.Count()} ({string.Join(", ", g.Select(j => j.Mark).Distinct())})");
        foreach (var w in b.Warnings) o.WriteLine("  warning: " + w);
        return 0;
    }
}
