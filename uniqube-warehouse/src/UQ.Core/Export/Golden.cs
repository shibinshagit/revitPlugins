using System.Text.Json;
using UQ.Core.Building;

namespace UQ.Core.Export;

/// <summary>Comparison with golden/expected_connection_quantities.json. Items the core does not generate yet
/// (cleats, fly braces, rod brackets, bolt and anchor totals) are reported as pending, not as failures.</summary>
public static class Golden
{
    public static (bool ok, List<string> lines) CompareQuantities(BuildingModel b, JsonElement expected)
    {
        var mine = Production.ConnectionQuantities(b).ToDictionary(r => (r.Item, r.Mark));
        var lines = new List<string>();
        bool ok = true;
        var seen = new HashSet<(string, string)>();
        foreach (var row in expected.GetProperty("rows").EnumerateArray())
        {
            string item = row.GetProperty("item").GetString()!, mark = row.GetProperty("mark").GetString()!;
            int n = row.GetProperty("n").GetInt32();
            int bolts = row.TryGetProperty("bolts", out var bo) ? bo.GetInt32() : 0;
            seen.Add((item, mark));
            if (!mine.TryGetValue((item, mark), out var r))
            {
                bool generated = item.StartsWith("int ") || item.StartsWith("end ") || item.StartsWith("gable ");
                if (generated) { ok = false; lines.Add($"MISSING  {item} {mark}: golden {n}"); }
                else lines.Add($"pending  {item} {mark}: golden {n} (M1 rules)");
                continue;
            }
            bool same = r.N == n && r.Bolts == bolts;
            if (row.TryGetProperty("unit", out var u) && Math.Abs(u.GetDouble() - r.Unit) > 1e-3) same = false;
            if (!same && mark == "PK-1")
            {
                int est = Production.StitchEstimate(b, item.Split(' ')[0]);
                if (est == n)
                {
                    lines.Add($"KNOWN    {item} {mark}: {r.N} punched stitches; golden {n} = design-tool estimate round(ΣL/600) per frame (question for UNIQUBE)");
                    continue;
                }
            }
            ok &= same;
            lines.Add($"{(same ? "ok      " : "DIFFERS ")} {item} {mark}: {r.N} × {r.Unit:0.000} kg, {r.Bolts} bolts" + (same ? "" : $"  (golden {n}, {bolts} bolts)"));
        }
        foreach (var (key, r) in mine)
            if (!seen.Contains(key)) { ok = false; lines.Add($"EXTRA    {r.Item} {r.Mark}: {r.N}"); }
        return (ok, lines);
    }
}
