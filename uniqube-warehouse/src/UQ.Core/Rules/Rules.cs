using UQ.Core.Model;

namespace UQ.Core.Rules;

public enum Level { Error, Warning, Info }

/// <summary>One rule fault: rule number (R01 to R19), a one-line message and the UQ ids or marks it concerns.</summary>
public sealed record Fault(string Rule, Level Level, string Message, IReadOnlyList<string> Targets)
{
    public static Fault Error(string rule, string message, params string[] targets) => new(rule, Level.Error, message, targets);
    public static Fault Warning(string rule, string message, params string[] targets) => new(rule, Level.Warning, message, targets);
    public override string ToString() => $"{Rule} {Level.ToString().ToUpperInvariant()}: {Message}";
}

/// <summary>Production rules shared by the add-in, the exporter and the checker (toolkit uq_rules.py, Rev P1).</summary>
public static class SigmaRules
{
    public const string RulesVersion = "UQ-RULES-P1";
    public const string Format = "UQ-SIG-1.0";
    public const double GF = 32.5;
    public const int G2MinDepth = 250;
    public const double MinPitch = 48.0, MinEnd = 35.0;
    public const int MaxHoles = 200;
    public const double MaxLenLine = 13000.0, MaxLenExport = 11900.0, MinLen = 600.0, ShortWarn = 900.0;
    public const double StitchMax = 600.0;
    public const double FlangeG2Clear = 50.0;

    public static readonly IReadOnlyDictionary<string, double> Gauge = new Dictionary<string, double>
    {
        ["G0"] = 0.0, ["G1+"] = 75.0, ["G1-"] = -75.0, ["G2+"] = 123.0, ["G2-"] = -123.0,
    };

    public static readonly IReadOnlyDictionary<string, double> HoleTypes = new Dictionary<string, double>
    {
        ["R14"] = 14, ["R18"] = 18, ["R22"] = 22, ["S18X30"] = 18,
    };

    /// <summary>Rules R02 to R07 and R19 on one piece (the same rules the Hener line applies on load).</summary>
    public static List<Fault> CheckPart(Part p, bool export = false)
    {
        var e = new List<Fault>();
        string m = p.Mark;
        double L = p.Length;
        if (L > (export ? MaxLenExport : MaxLenLine)) e.Add(Fault.Error("R07", $"{m}: length {L:0.0} over limit", m));
        if (L < MinLen) e.Add(Fault.Error("R07", $"{m}: length {L:0.0} under {MinLen:0}", m));
        if (p.Holes.Count > MaxHoles) e.Add(Fault.Error("R06", $"{m}: {p.Holes.Count} holes over {MaxHoles}", m));
        foreach (var h in p.Holes)
        {
            if (!HoleTypes.ContainsKey(h.Type)) e.Add(Fault.Error("R02", $"{m}: hole type {h.Type}", m));
            if (h.X < MinEnd - 1e-6 || h.X > L - MinEnd + 1e-6) e.Add(Fault.Error("R05", $"{m}: hole at X {h.X:0.0} within {MinEnd:0} of an end", m));
            if (h.Face == Faces.Web)
            {
                if (!Gauge.TryGetValue(h.Gauge, out var gy) || Math.Abs(gy - h.Y) > 0.25)
                    e.Add(Fault.Error("R02", $"{m}: web hole Y {h.Y:0.0} not on gauge {h.Gauge}", m));
                if (h.Gauge.StartsWith("G2") && p.D < G2MinDepth) e.Add(Fault.Error("R02", $"{m}: G2 hole on depth {p.D}", m));
            }
            else if (h.Face is Faces.FlangeTop or Faces.FlangeBottom)
            {
                if (Math.Abs(h.Y - GF) > 0.25) e.Add(Fault.Error("R03", $"{m}: flange hole Y {h.Y:0.0} not on GF", m));
            }
            else e.Add(Fault.Error("R02", $"{m}: face {h.Face}", m));
        }
        var g2 = p.Holes.Where(h => h.Face == Faces.Web && h.Gauge.StartsWith("G2")).Select(h => h.X).ToList();
        foreach (var h in p.Holes)
            if (h.Face is Faces.FlangeTop or Faces.FlangeBottom && g2.Any(gx => Math.Abs(h.X - gx) < FlangeG2Clear - 1e-6))
                e.Add(Fault.Error("R19", $"{m}: flange hole at X {h.X:0.0} within {FlangeG2Clear:0} of a G2 web hole", m));
        foreach (var face in p.Holes.GroupBy(h => h.Face))
        {
            var hs = face.Select(h => (h.X, h.Y)).OrderBy(v => v.X).ThenBy(v => v.Y).ToList();
            for (int i = 0; i < hs.Count; i++)
                for (int j = i + 1; j < hs.Count; j++)
                {
                    if (hs[j].X - hs[i].X >= MinPitch) break;
                    double d = Math.Sqrt(Math.Pow(hs[j].X - hs[i].X, 2) + Math.Pow(hs[j].Y - hs[i].Y, 2));
                    if (d < MinPitch - 1e-6)
                        e.Add(Fault.Error("R04", $"{m}: holes {face.Key} at X {hs[i].X:0.0} and {hs[j].X:0.0} closer than {MinPitch:0}", m));
                }
        }
        return e;
    }

    /// <summary>R08: no two neighbouring web holes of a pair more than 600 mm apart.</summary>
    public static List<Fault> CheckStitchSpacing(Part p)
    {
        var xs = p.Holes.Where(h => h.Face == Faces.Web).Select(h => h.X).Distinct().OrderBy(x => x).ToList();
        var e = new List<Fault>();
        for (int i = 1; i < xs.Count; i++)
            if (xs[i] - xs[i - 1] > StitchMax + 0.05)
                e.Add(Fault.Error("R08", $"{p.Mark}: web holes {xs[i - 1]:0.0} to {xs[i]:0.0} are {xs[i] - xs[i - 1]:0.0} apart (max {StitchMax:0})", p.Mark));
        return e;
    }

    /// <summary>Right-hand channel of a back-to-back pair, as made: the L channel turned 180° about its axis.</summary>
    public static List<Hole> MirrorHand(IEnumerable<Hole> holes)
    {
        var o = new List<Hole>();
        foreach (var h in holes)
        {
            if (h.Face == Faces.Web)
            {
                string g = h.Gauge switch { "G1+" => "G1-", "G1-" => "G1+", "G2+" => "G2-", "G2-" => "G2+", _ => h.Gauge };
                o.Add(h with { Y = -h.Y, Gauge = g });
            }
            else o.Add(h with { Face = h.Face == Faces.FlangeTop ? Faces.FlangeBottom : Faces.FlangeTop });
        }
        return o;
    }

    /// <summary>Hand rule on a list of pair parts: each mark becomes markL and markR.</summary>
    public static List<Part> Hands(IEnumerable<Part> parts)
    {
        var o = new List<Part>();
        foreach (var p in parts)
        {
            o.Add(p.With(mark: p.Mark + "L"));
            var r = MirrorHand(p.Holes);
            r.Sort();
            o.Add(p.With(mark: p.Mark + "R", holes: r));
        }
        return o;
    }
}
