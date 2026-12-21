using System.Globalization;
using System.Text;
using UQ.Core.Model;
using UQ.Core.Rules;

namespace UQ.Core.Export;

/// <summary>Production file UQ-SIG-1.0 (Addendum A): JOB, PART and HOLE records, CSV, UTF-8, decimal point, mm.</summary>
public static class CncFile
{
    public sealed record Batch(string Job, string Name, string Created, IReadOnlyList<Part> Parts, IReadOnlyDictionary<string, int> Qty);

    /// <summary>Writes the batch text; refuses (throws) if any piece fails R02 to R07 or R19, or a pair lacks a hand (R13).</summary>
    public static string Write(Batch b, bool export = false)
    {
        var errs = b.Parts.SelectMany(p => SigmaRules.CheckPart(p, export)).ToList();
        errs.AddRange(CheckHands(b.Parts));
        if (errs.Count > 0) throw new RuleViolationException("not written", errs);
        var sb = new StringBuilder();
        void Row(params string[] f) => sb.Append(string.Join(",", f.Select(Csv))).Append("\r\n");
        Row("JOB", b.Job, b.Name, SigmaRules.Format, b.Created);
        int seq = 0;
        foreach (var p in b.Parts)
        {
            seq++;
            string label = $"{b.Job} {p.Mark} L{Py.Fmt(p.Length, 0)}";
            if (label.Length > 40) label = label[..40];
            Row("PART", p.Mark, p.Series, p.D.ToString(CultureInfo.InvariantCulture), Py.Fmt(p.T, 1), Py.Fmt(p.Length, 1),
                b.Qty[p.Mark].ToString(CultureInfo.InvariantCulture), seq.ToString(CultureInfo.InvariantCulture), p.Bundle ?? b.Name, label);
            foreach (var h in p.Holes) Row("HOLE", p.Mark, Py.Fmt(h.X, 1), h.Face, Py.Fmt(h.Y, 1), h.Type, h.Gauge);
        }
        return sb.ToString();
    }

    public static void WriteFile(string path, Batch b, bool export = false)
    {
        string text = Write(b, export);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// <summary>R13: every pair part exports both an L and an R channel.</summary>
    public static List<Fault> CheckHands(IEnumerable<Part> parts)
    {
        var marks = parts.Select(p => p.Mark).ToHashSet();
        var e = new List<Fault>();
        foreach (var m in marks)
        {
            if (m.EndsWith('L') && !marks.Contains(m[..^1] + "R")) e.Add(Fault.Error("R13", $"{m}: no R channel", m));
            if (m.EndsWith('R') && !marks.Contains(m[..^1] + "L")) e.Add(Fault.Error("R13", $"{m}: no L channel", m));
        }
        return e;
    }

    static string Csv(string f) => f.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + f.Replace("\"", "\"\"") + "\"" : f;

    public sealed record ReadBack(string Job, string Batch, string Format, string Created, List<Part> Parts, Dictionary<string, int> Qty);

    /// <summary>Reads a production file back from disk (the release read-back check).</summary>
    public static ReadBack Read(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8).Where(l => l.Length > 0).ToList();
        var inv = CultureInfo.InvariantCulture;
        var job = lines[0].Split(',');
        if (job[0] != "JOB") throw new InvalidDataException("first record is not JOB");
        var parts = new List<Part>();
        var qty = new Dictionary<string, int>();
        var holes = new Dictionary<string, List<Hole>>();
        var heads = new List<string[]>();
        foreach (var l in lines.Skip(1))
        {
            var f = l.Split(',');
            if (f[0] == "PART") { heads.Add(f); holes[f[1]] = []; }
            else if (f[0] == "HOLE")
            {
                if (!holes.TryGetValue(f[1], out var hs)) throw new InvalidDataException($"HOLE for unknown part {f[1]}");
                hs.Add(new Hole(double.Parse(f[2], inv), f[3], double.Parse(f[4], inv), f[5], f[6]));
            }
            else throw new InvalidDataException($"unknown record {f[0]}");
        }
        foreach (var f in heads)
        {
            parts.Add(new Part
            {
                Mark = f[1], Role = "", Series = f[2], D = int.Parse(f[3], inv), T = double.Parse(f[4], inv),
                Length = double.Parse(f[5], inv), Holes = holes[f[1]], Bundle = f[8],
            });
            qty[f[1]] = int.Parse(f[6], inv);
        }
        return new ReadBack(job[1], job[2], job[3], job[4], parts, qty);
    }

    /// <summary>Reads the file back and re-runs the machine rules; returns the faults (empty = pass).</summary>
    public static List<Fault> Verify(string path, Batch expected, bool export = false)
    {
        var e = new List<Fault>();
        ReadBack r;
        try { r = Read(path); }
        catch (Exception ex) { e.Add(Fault.Error("READBACK", $"{Path.GetFileName(path)}: {ex.Message}")); return e; }
        if (r.Format != SigmaRules.Format) e.Add(Fault.Error("READBACK", $"format {r.Format}"));
        foreach (var p in r.Parts) e.AddRange(SigmaRules.CheckPart(p, export));
        e.AddRange(CheckHands(r.Parts));
        if (r.Parts.Count != expected.Parts.Count) e.Add(Fault.Error("READBACK", $"{r.Parts.Count} parts read, {expected.Parts.Count} written"));
        foreach (var (p, q) in r.Parts.Zip(expected.Parts))
        {
            if (p.Mark != q.Mark || Math.Abs(p.Length - q.Length) > 0.05 || p.Holes.Count != q.Holes.Count)
                e.Add(Fault.Error("READBACK", $"{q.Mark}: read back differs"));
            else
                for (int i = 0; i < p.Holes.Count; i++)
                    if (Math.Abs(p.Holes[i].X - q.Holes[i].X) > 0.05 || Math.Abs(p.Holes[i].Y - q.Holes[i].Y) > 0.05 || p.Holes[i].Gauge != q.Holes[i].Gauge)
                    { e.Add(Fault.Error("READBACK", $"{q.Mark}: hole {i + 1} differs")); break; }
        }
        return e;
    }
}

public sealed class RuleViolationException(string message, IReadOnlyList<Fault> faults)
    : Exception(message + ":\n" + string.Join("\n", faults.Select(f => f.Message)))
{
    public IReadOnlyList<Fault> Faults { get; } = faults;
}
