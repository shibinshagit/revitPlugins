namespace UQ.Core.Analysis;

/// <summary>Building geometry of the design tool (geo, ez and gable blocks of the design file), m.</summary>
public sealed record Geometry
{
    public int NSpans, NP, NG, PerEnd, NEnd, NInt, Lines;
    public double Span, B, Length, Bay, He, Theta, Rise, Hr, Lraf, PSp, GSp, A, Psp, K;
    public List<double> Girts = [];
    public List<(double X, double H)> Posts = [];

    public static Geometry Of(DesignInput i, double knee)
    {
        double th = i.Theta * Math.PI / 180, tan = Math.Tan(th);
        int bays = Math.Max(1, (int)Math.Round(i.Length / i.Bay));
        var g = new Geometry
        {
            NSpans = i.NSpans, Span = i.Span, B = i.B, Length = i.Length, Bay = i.Length / bays, He = i.Eave, Theta = th, K = knee,
            Rise = i.Span / 2 * tan, Lraf = i.Span / 2 / Math.Cos(th),
        };
        g.Hr = g.He + g.Rise;
        g.NP = (int)Math.Ceiling(g.Lraf / i.PurlinMax - 1e-9) + 1;
        g.PSp = g.Lraf / (g.NP - 1);
        double top = i.Eave - 0.3;
        g.NG = (int)Math.Ceiling((top - i.GirtFirst) / i.GirtMax - 1e-9) + 1;
        g.GSp = (top - i.GirtFirst) / (g.NG - 1);
        g.Girts = Enumerable.Range(0, g.NG).Select(k => i.GirtFirst + k * g.GSp).ToList();
        double least = Math.Min(g.B, i.Length);
        g.A = Math.Max(Math.Max(Math.Min(0.1 * least, 0.4 * i.Eave), 0.04 * least), 0.9);
        g.Lines = bays + 1;
        g.PerEnd = Math.Max(1, (int)Math.Ceiling(2 * g.A / g.Bay - 0.5 - 1e-9));
        g.NEnd = 2 * g.PerEnd;
        g.NInt = g.Lines - 2 - g.NEnd;
        if (g.NInt < 0) { g.PerEnd = (g.Lines - 2) / 2; g.NEnd = 2 * g.PerEnd; g.NInt = g.Lines - 2 - g.NEnd; }
        int m = (int)Math.Ceiling(i.Span / i.PostMax - 1e-9);
        g.Psp = i.Span / m;
        for (int s = 0; s < i.NSpans; s++)
            for (int k = 1; k < m; k++)
            {
                double x = k * g.Psp;
                g.Posts.Add((s * i.Span + x, i.Eave + Math.Min(x, i.Span - x) * tan));
            }
        for (int c = 1; c < i.NSpans; c++) g.Posts.Add((c * i.Span, i.Eave));
        return g;
    }

    /// <summary>Purlin positions along one half-rafter from the eave (or valley) work point, m.</summary>
    public IEnumerable<double> PurlinStations => Enumerable.Range(0, NP).Select(k => k * PSp);
}
