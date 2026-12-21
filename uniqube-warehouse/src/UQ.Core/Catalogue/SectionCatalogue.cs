using UQ.Core.Model;

namespace UQ.Core.Catalogue;

/// <summary>The 36 rolled sections of drawings UQ-01, UQ-02 and UQ-04: series, depth, thickness, strip width.</summary>
public static class SectionCatalogue
{
    public sealed record Entry(string Series, int D, double T, double StripWidth, double MassPerMetre);

    static readonly int[] Depths = [150, 200, 220, 250, 300, 350];

    // Strip width (mm) per depth and thickness, drawing UQ-04; mass (kg/m) from UQ-01/UQ-02.
    static readonly Dictionary<(string, int, double), (double strip, double mass)> Data = new()
    {
        [("S", 150, 1.5)] = (334.3, 3.94), [("S", 150, 2.0)] = (328.5, 5.16), [("S", 150, 2.5)] = (322.7, 6.33), [("S", 150, 3.0)] = (316.8, 7.46),
        [("S", 200, 1.5)] = (384.3, 4.52), [("S", 200, 2.0)] = (378.5, 5.94), [("S", 200, 2.5)] = (372.7, 7.31), [("S", 200, 3.0)] = (366.8, 8.64),
        [("S", 220, 1.5)] = (404.3, 4.76), [("S", 220, 2.0)] = (398.5, 6.26), [("S", 220, 2.5)] = (392.7, 7.71), [("S", 220, 3.0)] = (386.8, 9.11),
        [("S", 250, 1.5)] = (434.3, 5.11), [("S", 250, 2.0)] = (428.5, 6.73), [("S", 250, 2.5)] = (422.7, 8.29), [("S", 250, 3.0)] = (416.8, 9.82),
        [("S", 300, 1.5)] = (484.3, 5.70), [("S", 300, 2.0)] = (478.5, 7.51), [("S", 300, 2.5)] = (472.7, 9.28), [("S", 300, 3.0)] = (466.8, 10.99),
        [("S", 350, 1.5)] = (534.3, 6.29), [("S", 350, 2.0)] = (528.5, 8.30), [("S", 350, 2.5)] = (522.7, 10.26), [("S", 350, 3.0)] = (516.8, 12.17),
        [("H", 150, 3.5)] = (303.8, 8.35), [("H", 150, 4.0)] = (299.2, 9.40),
        [("H", 200, 3.5)] = (353.8, 9.72), [("H", 200, 4.0)] = (349.2, 10.97),
        [("H", 220, 3.5)] = (373.8, 10.27), [("H", 220, 4.0)] = (369.2, 11.59),
        [("H", 250, 3.5)] = (403.8, 11.09), [("H", 250, 4.0)] = (399.2, 12.54),
        [("H", 300, 3.5)] = (453.8, 12.47), [("H", 300, 4.0)] = (449.2, 14.11),
        [("H", 350, 3.5)] = (503.8, 13.84), [("H", 350, 4.0)] = (499.2, 15.68),
    };

    public static IEnumerable<Entry> All => Data.Select(kv => new Entry(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Value.strip, kv.Value.mass));

    public static Entry? Find(string series, int d, double t) =>
        Data.TryGetValue((series, d, Math.Round(t, 1)), out var v) ? new Entry(series, d, Math.Round(t, 1), v.strip, v.mass) : null;

    public static bool Contains(Section s) => Find(s.Series, s.D, s.T) is not null;

    public static IReadOnlyList<int> SeriesDepths => Depths;
}
