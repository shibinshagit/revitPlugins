namespace UQ.Core.Catalogue;

/// <summary>Bought-in bent parts of drawing UQ-24 (mass each and bolts per part).</summary>
public static class BentParts
{
    public static readonly IReadOnlyDictionary<string, (double Mass, int Bolts, string Desc)> All = new Dictionary<string, (double, int, string)>
    {
        ["GB-1"] = (5.5, 4, "Gable post base, pinned"),
        ["GB-2"] = (9.0, 6, "Base of a single corner column"),
        ["GT-1"] = (3.0, 6, "Gable post top cleat"),
        ["PC-1"] = (1.71, 4, "Purlin cleat"),
        ["PC-2"] = (1.96, 4, "Purlin joint cleat"),
        ["GC-1"] = (1.71, 4, "Girt cleat"),
        ["FB"] = (0.97, 1, "Fly brace angle 50 x 50 x 3"),
        ["RB-1"] = (5.059046732448597, 4, "Rod bracket, rods up to d24"),
        ["RB-2"] = (8.288570098672896, 6, "Rod bracket, rod force over 110 kN"),
    };
}
