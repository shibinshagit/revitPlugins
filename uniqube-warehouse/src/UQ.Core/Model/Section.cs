using System.Globalization;
using System.Text.RegularExpressions;

namespace UQ.Core.Model;

/// <summary>A UNIQUBE sigma section as selected by the design tool, e.g. DS300x3.0 (pair) or SS220x1.5 (single).</summary>
public sealed partial record Section(string Id, string Series, bool Pair, int D, double T, double MassPerMetre, string Label)
{
    public const double PairGap = 10.0;
    public double Flange => 65.0;
    public double Lip => Series == "H" ? 20.0 : 18.0;
    /// <summary>Lip return of the S series (the "10" in UQS 300x65x18x10); the H series has none.</summary>
    public double LipReturn => Series == "H" ? 0.0 : 10.0;
    public string Short => $"{(Pair ? "2×" : "")}UQ{Series} {D}×{T.ToString("0.0#", CultureInfo.InvariantCulture)}";

    [GeneratedRegex(@"^(?<kind>[SD])(?<series>[SH])(?<d>\d+)x(?<t>\d+(\.\d+)?)$")]
    private static partial Regex IdPattern();

    public static bool TryParseId(string id, out bool pair, out string series, out int d, out double t)
    {
        var m = IdPattern().Match(id);
        pair = false; series = ""; d = 0; t = 0;
        if (!m.Success) return false;
        pair = m.Groups["kind"].Value == "D";
        series = m.Groups["series"].Value;
        d = int.Parse(m.Groups["d"].Value, CultureInfo.InvariantCulture);
        t = double.Parse(m.Groups["t"].Value, CultureInfo.InvariantCulture);
        return true;
    }
}
