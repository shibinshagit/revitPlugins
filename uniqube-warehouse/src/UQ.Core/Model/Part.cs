namespace UQ.Core.Model;

/// <summary>A production piece: one channel of a pair (mark ends in L or R) or a single section.</summary>
public sealed class Part
{
    public required string Mark { get; init; }
    public required string Role { get; init; }
    public required string Series { get; init; }
    public required int D { get; init; }
    public required double T { get; init; }
    public required double Length { get; init; }
    public required IReadOnlyList<Hole> Holes { get; init; }
    public string? Bundle { get; init; }

    public Part With(string? mark = null, IReadOnlyList<Hole>? holes = null) => new()
    {
        Mark = mark ?? Mark, Role = Role, Series = Series, D = D, T = T, Length = Length,
        Holes = holes ?? Holes, Bundle = Bundle,
    };

    public override string ToString() => $"{Mark} {Series}{D} t{T:0.0} L{Length:0.0} ({Holes.Count} holes)";
}

/// <summary>A frame member type of one frame kind, before the hand rule: e.g. INT-C1 with its cuts.</summary>
public sealed class MemberType
{
    public required string Mark { get; init; }
    /// <summary>COL_EXT, COL_INT, RAF, KNEE (shared parameter UQ_Role values).</summary>
    public required string Role { get; init; }
    public required Section Section { get; init; }
    public required double Length { get; init; }
    /// <summary>Cut position from the start work point, mm (negative = beyond it).</summary>
    public required double StartCut { get; init; }
    /// <summary>Cut position from the end work point, mm.</summary>
    public required double EndCut { get; init; }
    public required IReadOnlyList<Hole> Holes { get; init; }
    /// <summary>Stitch positions (X from the leading end).</summary>
    public required IReadOnlyList<double> Stitches { get; init; }

    public Part ToPart() => new()
    {
        Mark = Mark, Role = Role, Series = Section.Series, D = Section.D, T = Section.T, Length = Length, Holes = Holes,
    };
}
