using System.Globalization;
using System.Text;

namespace UQ.Core.Export;

/// <summary>The line's production log in UNIQUBE's LOG record format (spec section 11):
/// job, batch, mark, hand, quantity, coil id, time, operator, status.
/// A mapping for the line's own log format is added once that format is known (open question 1).</summary>
public static class ProductionLog
{
    public sealed record Record(string Job, string Batch, string Mark, string Hand, int Qty, string Coil, string Time, string Operator, string Status)
    {
        public bool Scrap => Status.StartsWith("SCRAP", StringComparison.OrdinalIgnoreCase) || Status.Equals("REJECT", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One modelled element and the hands it needs (a sigma pair needs one L and one R channel).</summary>
    public sealed record Element(string UqId, string Mark, IReadOnlyList<string> Hands);

    public sealed record Result(string UqId, string Status, string Coil, string Time, string Operator, int Made);

    public sealed record Allocation(IReadOnlyList<Result> Elements, IReadOnlyList<string> NotInModel, int Scrapped, int Records, IReadOnlyList<string> Skipped);

    static readonly string[] Columns = ["job", "batch", "mark", "hand", "qty", "coil", "time", "operator", "status"];

    public static (List<Record> records, List<string> skipped) Parse(string text)
    {
        var records = new List<Record>();
        var skipped = new List<string>();
        int[] map = Enumerable.Range(0, Columns.Length).ToArray();
        int n = 0;
        bool first = true;
        foreach (var raw in text.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n'))
        {
            n++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var f = Split(line);
            if (first && f.Any(x => x.Trim().Equals("mark", StringComparison.OrdinalIgnoreCase)))
            {
                first = false;
                var lower = f.Select(x => x.Trim().ToLowerInvariant()).ToList();
                int Find(params string[] names) => names.Select(n => lower.IndexOf(n)).FirstOrDefault(i => i >= 0, -1);
                map = [Find("job"), Find("batch"), Find("mark"), Find("hand"), Find("qty", "quantity"), Find("coil", "coil id", "coil_id", "heat"),
                    Find("time", "date"), Find("operator"), Find("status")];
                continue;
            }
            first = false;
            string Get(int i) => map[i] >= 0 && map[i] < f.Count ? f[map[i]].Trim() : "";
            string mark = Get(2), hand = Get(3).ToUpperInvariant();
            if (mark.Length == 0) { skipped.Add($"line {n}: no mark"); continue; }
            if (hand.Length == 0 && (mark.EndsWith('L') || mark.EndsWith('R')) && mark.Length > 1 && char.IsDigit(mark[^2]))
                (mark, hand) = (mark[..^1], mark[^1..]);
            string q = Get(4);
            int qty = 1;
            if (q.Length > 0 && !int.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out qty)) { skipped.Add($"line {n}: quantity '{q}' is not a number"); continue; }
            string status = Get(8);
            records.Add(new Record(Get(0), Get(1), mark, hand, qty, Get(5), Get(6), Get(7), status.Length == 0 ? "OK" : status.ToUpperInvariant()));
        }
        return (records, skipped);
    }

    /// <summary>Gives made pieces to modelled elements of the same mark in UQ id order.
    /// An element is MADE when every hand it needs is made, PART MADE when only some are.</summary>
    public static Allocation Allocate(IReadOnlyList<Element> elements, IReadOnlyList<Record> records, string? job = null, IReadOnlyList<string>? skipped = null)
    {
        var use = records.Where(r => job is null || r.Job.Length == 0 || r.Job.Equals(job, StringComparison.OrdinalIgnoreCase)).ToList();
        var pool = new Dictionary<(string, string), Queue<Record>>();
        int scrapped = 0;
        foreach (var r in use)
        {
            if (r.Scrap) { scrapped += r.Qty; continue; }
            var key = (r.Mark.ToUpperInvariant(), r.Hand);
            if (!pool.TryGetValue(key, out var qu)) pool[key] = qu = new Queue<Record>();
            for (int i = 0; i < r.Qty; i++) qu.Enqueue(r);
        }

        var results = new List<Result>();
        foreach (var e in elements.OrderBy(e => e.UqId, StringComparer.Ordinal))
        {
            var got = new List<Record>();
            foreach (var h in e.Hands)
                if (pool.TryGetValue((e.Mark.ToUpperInvariant(), h), out var qu) && qu.Count > 0) got.Add(qu.Dequeue());
            string status = got.Count == 0 ? "" : got.Count == e.Hands.Count ? "MADE" : "PART MADE";
            var last = got.LastOrDefault();
            results.Add(new Result(e.UqId, status, string.Join(" ", got.Select(g => g.Coil).Where(c => c.Length > 0).Distinct()),
                last?.Time ?? "", last?.Operator ?? "", got.Count));
        }
        var extra = pool.Where(kv => kv.Value.Count > 0).OrderBy(kv => kv.Key.Item1, StringComparer.Ordinal).ThenBy(kv => kv.Key.Item2, StringComparer.Ordinal)
            .Select(kv => $"{kv.Key.Item1}{kv.Key.Item2} x{kv.Value.Count}").ToList();
        var notJob = records.Count - use.Count;
        var skip = new List<string>(skipped ?? []);
        if (notJob > 0) skip.Add($"{notJob} records for other jobs");
        return new Allocation(results, extra, scrapped, use.Count, skip);
    }

    static List<string> Split(string line)
    {
        char sep = line.Contains(';') && !line.Contains(',') ? ';' : line.Contains('\t') && !line.Contains(',') ? '\t' : ',';
        var o = new List<string>();
        var sb = new StringBuilder();
        bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') q = false;
                else sb.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == sep) { o.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        o.Add(sb.ToString());
        return o;
    }
}
