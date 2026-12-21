using UQ.Core.Design;
using UQ.Core.Model;

namespace UQ.Core.Frames;

/// <summary>All member types of one frame kind (int or end) with their cuts, and the work-point geometry they came from.</summary>
public sealed class FrameSet
{
    public required string Kind { get; init; }
    public required IReadOnlyList<MemberType> Members { get; init; }
    public required double Theta { get; init; }
    public required double Phi { get; init; }
    public required double K { get; init; }
    public required Section Column { get; init; }
    public required Section ValleyColumn { get; init; }
    public required Section Rafter { get; init; }
    /// <summary>Purlin line positions along the slope from the low work point, mm, for eave-side (R1) and valley-side (R2) half-rafters.</summary>
    public required IReadOnlyList<double> PurlinS1 { get; init; }
    public required IReadOnlyList<double> PurlinS2 { get; init; }
    /// <summary>Girt heights above the top of the base plate, mm (column slot X + 10).</summary>
    public required IReadOnlyList<double> GirtZ { get; init; }

    public MemberType this[string suffix] => Members.First(m => m.Mark.EndsWith("-" + suffix));
    public MemberType? Find(string suffix) => Members.FirstOrDefault(m => m.Mark.EndsWith("-" + suffix));
}

/// <summary>Port of toolkit frame_members(), extended to valley columns, valley-side rafters and valley knees for multi-span frames.</summary>
public static class FrameBuilder
{
    public static FrameSet Build(DesignFile d, string frame)
    {
        var (th, phi) = JointCuts.Angles(d.Theta);
        double K = d.KneeColM * 1000.0, he = d.EaveM * 1000.0;
        Section col = d.Col(frame), raf = d.Raf(frame);
        double Dc = col.D, Dr = raf.D;
        var (sc, sr) = JointCuts.Eave(Dc, Dr, th);
        double sa = JointCuts.Apex(Dr, th);
        string P = frame.ToUpperInvariant();
        var members = new List<MemberType>();

        // exterior column: leading end = foot (10 mm above the base plate)
        double Lc = Py.Round(he - sc - 10.0, 1), xa = Py.Round(he - K - 10.0, 1);
        var h = new List<Hole>();
        h.AddRange(BoltGroups.E12(0.0, 1, "BASE"));
        h.AddRange(BoltGroups.E12(Lc, -1, "EAVE"));
        h.AddRange(BoltGroups.C4(xa, "KNEE-A"));
        var girtZ = new List<double>();
        foreach (var gy in d.GirtsM)
        {
            double x = BoltGroups.ClearX(gy * 1000.0 - 10.0, h, Lc, $"{frame} column girt {gy:0.00} m");
            h.Add(BoltGroups.Flange(x, Faces.FlangeBottom, "GIRT"));
            girtZ.Add(x + 10.0);
        }
        members.Add(Finish($"{P}-C1", "COL_EXT", col, Lc, 10.0, sc, h));

        // eave-side rafter: leading end = eave end
        double Lr = Py.Round(d.LrafM * 1000.0 - sr - sa, 1), xb = Py.Round(K - sr, 1);
        h = [.. BoltGroups.E12(0.0, 1, "EAVE"), .. BoltGroups.E12(Lr, -1, "APEX"), .. BoltGroups.C4(xb, "KNEE-B")];
        var s1 = new List<double>();
        for (int i = 0; i < d.NPurlins; i++)
        {
            double x = BoltGroups.ClearX(i * d.PurlinSpacingM * 1000.0 - sr, h, Lr, $"{frame} rafter purlin line {i}");
            h.Add(BoltGroups.Flange(x, Faces.FlangeTop, "PURLIN"));
            s1.Add(x + sr);
        }
        members.Add(Finish($"{P}-R1", "RAF", raf, Lr, sr, sa, h));

        // eave knee: leading end = column end
        double skA = JointCuts.Knee(Dc, Dr, Math.PI / 2 - phi), skB = JointCuts.Knee(Dr, Dr, phi - th);
        double Lk = Py.Round(2 * K * Math.Sin((Math.PI / 2 + th) / 2) - skA - skB, 1);
        h = [.. BoltGroups.K4(0.0, 1, "KNEE-A"), .. BoltGroups.K4(Lk, -1, "KNEE-B")];
        members.Add(Finish($"{P}-K1", "KNEE", raf, Lk, skA, skB, h));

        Section vcol = d.NSpans > 1 ? d.ColInt(frame) : col;
        var s2 = new List<double>();
        if (d.NSpans > 1)
        {
            double Dv = vcol.D;
            double sv = JointCuts.ValleyRafter(Dr, th), cvc = JointCuts.ValleyColumn(Dr, th);
            // valley column: leading end = foot; one C4 shared by both knee struts
            double Lv = Py.Round(he - cvc - 10.0, 1);
            h = [.. BoltGroups.E12(0.0, 1, "BASE"), .. BoltGroups.E12(Lv, -1, "VALLEY"), .. BoltGroups.C4(xa, "KNEE-A")];
            members.Add(Finish($"{P}-C2", "COL_INT", vcol, Lv, 10.0, cvc, h));

            // valley-side rafter: leading end = valley end
            double Lr2 = Py.Round(d.LrafM * 1000.0 - sv - sa, 1), xb2 = Py.Round(K - sv, 1);
            h = [.. BoltGroups.E12(0.0, 1, "VALLEY"), .. BoltGroups.E12(Lr2, -1, "APEX"), .. BoltGroups.C4(xb2, "KNEE-B")];
            for (int i = 0; i < d.NPurlins; i++)
            {
                double x = BoltGroups.ClearX(i * d.PurlinSpacingM * 1000.0 - sv, h, Lr2, $"{frame} valley rafter purlin line {i}");
                h.Add(BoltGroups.Flange(x, Faces.FlangeTop, "PURLIN"));
                s2.Add(x + sv);
            }
            members.Add(Finish($"{P}-R2", "RAF", raf, Lr2, sv, sa, h));

            // valley knee: from A on the valley column to B on the valley-side rafter
            double skA2 = JointCuts.Knee(Dv, Dr, Math.PI / 2 - phi);
            double Lk2 = Py.Round(2 * K * Math.Sin((Math.PI / 2 + th) / 2) - skA2 - skB, 1);
            h = [.. BoltGroups.K4(0.0, 1, "KNEE-A"), .. BoltGroups.K4(Lk2, -1, "KNEE-B")];
            members.Add(Finish($"{P}-K2", "KNEE", raf, Lk2, skA2, skB, h));
        }

        return new FrameSet
        {
            Kind = frame, Members = members, Theta = th, Phi = phi, K = K,
            Column = col, ValleyColumn = vcol, Rafter = raf, PurlinS1 = s1, PurlinS2 = s2, GirtZ = girtZ,
        };
    }

    static MemberType Finish(string mark, string role, Section s, double length, double startCut, double endCut, List<Hole> h)
    {
        var st = BoltGroups.Stitches(h);
        h.AddRange(st);
        h.Sort();
        return new MemberType
        {
            Mark = mark, Role = role, Section = s, Length = length, StartCut = startCut, EndCut = endCut, Holes = h,
            Stitches = st.Where(x => x.Gauge == "G1+").Select(x => x.X).ToList(),
        };
    }

    /// <summary>Number of each member type in one frame of n spans (each is a pair: one L and one R channel).</summary>
    public static int CountPerFrame(string suffix, int nSpans) => suffix switch
    {
        "C1" => 2,
        "R1" => 2,
        "K1" => 2,
        "C2" => nSpans - 1,
        "R2" => 2 * nSpans - 2,
        "K2" => 2 * (nSpans - 1),
        _ => 0,
    };

    public static string Suffix(MemberType m) => m.Mark[(m.Mark.LastIndexOf('-') + 1)..];
}
