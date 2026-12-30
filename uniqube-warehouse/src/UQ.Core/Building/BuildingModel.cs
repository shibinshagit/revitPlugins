using UQ.Core.Catalogue;
using UQ.Core.Design;
using UQ.Core.Frames;
using UQ.Core.Geometry;
using UQ.Core.Model;

namespace UQ.Core.Building;

public enum MemberCategory { Column, Framing }

/// <summary>One member element of the building. Pairs are one element; the L and R channels exist only in exported data.</summary>
public sealed class MemberInstance
{
    /// <summary>Stable UQ id, e.g. F07-R1-2 (frame line 7, second R1 rafter from grid A).</summary>
    public required string UqId { get; init; }
    /// <summary>Production mark without hand, e.g. INT-R1; secondary members use their line mark.</summary>
    public required string Mark { get; init; }
    public required string Role { get; init; }
    public required Section Section { get; init; }
    public required int FrameLine { get; init; }
    /// <summary>Leading end (X = 0 of every hole), mm.</summary>
    public required Vec3 Start { get; init; }
    public required Vec3 Axis { get; init; }
    /// <summary>Direction from mid-depth towards FLT of the L channel.</summary>
    public required Vec3 Top { get; init; }
    /// <summary>For single sections: direction from the back of the web towards the flange tips.</summary>
    public Vec3 Open { get; init; }
    public required double Length { get; init; }
    public required MemberCategory Category { get; init; }
    public required string Group { get; init; }
    public MemberType? Type { get; init; }
    /// <summary>Placed from the design geometry; holes and production data wait for the extended toolkit rules (milestone M1).</summary>
    public bool Provisional { get; init; }
    public string Batch { get; init; } = "";
    public double StartCut => Type?.StartCut ?? 0;
    public double EndCut => Type?.EndCut ?? 0;
    public Vec3 End => Start + Axis * Length;
}

/// <summary>One connection: a frame joint plate, a base weldment or a stitch packer set.</summary>
public sealed class JointInstance
{
    /// <summary>Unique joint id, e.g. F07-EAVE-L.</summary>
    public required string UqId { get; init; }
    public required string Code { get; init; }
    public required string Mark { get; init; }
    public required string Kind { get; init; }
    public required int FrameLine { get; init; }
    /// <summary>Work point in the frame plane (x across, z up), mm.</summary>
    public required Vec2 WorkPoint { get; init; }
    public required double Y { get; init; }
    public required bool RightHand { get; init; }
    public required int Bolts { get; init; }
    public required IReadOnlyList<string> Members { get; init; }
    /// <summary>Catalogue plates that make the joint: one gusset, or base plate + fin.</summary>
    public required IReadOnlyList<string> Plates { get; init; }
    public double Mass { get; init; }
}

/// <summary>One X-bracing rod (roof or side wall) between two frame lines, end points on the member faces, mm.</summary>
public sealed record RodInstance(string UqId, string Mark, string Kind, int Bay, Vec3 A, Vec3 B, double Dia)
{
    public double Length => (B - A).Length;
}

public sealed class BuildingModel
{
    public IReadOnlyList<RodInstance> Rods { get; init; } = [];
    /// <summary>Bays (0 = between frame lines 1 and 2) with X-bracing in the roof and side walls.</summary>
    public IReadOnlyList<int> BracedBays { get; init; } = [];
    public required DesignFile Design { get; init; }
    public required PlateCatalogue Catalogue { get; init; }
    public required IReadOnlyDictionary<string, FrameSet> Frames { get; init; }
    public required IReadOnlyList<MemberInstance> Members { get; init; }
    public required IReadOnlyList<JointInstance> Joints { get; init; }
    public required IReadOnlyList<double> FrameY { get; init; }
    public required IReadOnlyList<double> ColumnX { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }

    public int FrameCount(string kind) => kind == "int" ? Design.NInt : kind == "end" ? Design.NEnd : 2;
}
