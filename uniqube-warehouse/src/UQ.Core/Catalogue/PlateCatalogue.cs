using System.Text.Json;
using UQ.Core.Geometry;

namespace UQ.Core.Catalogue;

/// <summary>One catalogue plate (catalogue.json): outline and holes in its own coordinates, datum from its work point
/// for the left-hand joint, thickness, mass and group.</summary>
public sealed class Plate
{
    public required string Mark { get; init; }
    public required IReadOnlyList<Vec2> Outline { get; init; }
    public required IReadOnlyList<(string Member, Vec2 At)> Holes { get; init; }
    public required double T { get; init; }
    public required double Mass { get; init; }
    public required string Desc { get; init; }
    public required string Grade { get; init; }
    public required string Group { get; init; }
    public Vec2? Datum { get; init; }
    public IReadOnlyList<Vec2> AnchorHoles { get; init; } = [];
    public double AnchorHoleD { get; init; }
    public double Kmin { get; init; }

    /// <summary>Outline placed in the frame plane at a work point; mirrored about the vertical through it for a right-hand joint.</summary>
    public List<Vec2> Placed(Vec2 workPoint, bool rightHand)
    {
        var d = Datum ?? new Vec2(0, 0);
        var o = Outline.Select(p => p + d).Select(p => rightHand ? new Vec2(-p.X, p.Y) : p).Select(p => p + workPoint).ToList();
        if (rightHand) o.Reverse();
        return o;
    }

    public List<Vec2> PlacedHoles(Vec2 workPoint, bool rightHand)
    {
        var d = Datum ?? new Vec2(0, 0);
        return Holes.Select(h => h.At + d).Select(p => rightHand ? new Vec2(-p.X, p.Y) : p).Select(p => p + workPoint).ToList();
    }
}

public sealed class PlateCatalogue
{
    readonly Dictionary<string, Plate> _plates;
    public string SourcePath { get; }
    public string DxfFolder => Path.Combine(Path.GetDirectoryName(SourcePath)!, "dxf");

    PlateCatalogue(Dictionary<string, Plate> plates, string path) { _plates = plates; SourcePath = path; }

    public IEnumerable<Plate> All => _plates.Values;
    public bool Contains(string mark) => _plates.ContainsKey(mark);
    public Plate this[string mark] => _plates.TryGetValue(mark, out var p) ? p : throw new KeyNotFoundException($"plate {mark} is not in the catalogue (R12)");
    public Plate? Find(string mark) => _plates.GetValueOrDefault(mark);

    public static PlateCatalogue Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var plates = new Dictionary<string, Plate>();
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            static Vec2 V(JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble());
            var holes = new List<(string, Vec2)>();
            foreach (var h in e.GetProperty("holes").EnumerateArray()) holes.Add((h[0].GetString() ?? "", V(h[1])));
            var p = new Plate
            {
                Mark = e.GetProperty("mark").GetString()!,
                Outline = e.GetProperty("poly").EnumerateArray().Select(V).ToList(),
                Holes = holes,
                T = e.GetProperty("t").GetDouble(),
                Mass = e.GetProperty("mass").GetDouble(),
                Desc = e.TryGetProperty("desc", out var d) ? d.GetString() ?? "" : "",
                Grade = e.TryGetProperty("grade", out var g) ? g.GetString() ?? "" : "",
                Group = e.TryGetProperty("group", out var gr) ? gr.GetString() ?? "" : "",
                Datum = e.TryGetProperty("datum", out var dt) && dt.ValueKind == JsonValueKind.Array ? V(dt) : null,
                AnchorHoles = e.TryGetProperty("anchor_holes", out var ah) ? ah.EnumerateArray().Select(V).ToList() : [],
                AnchorHoleD = e.TryGetProperty("anchor_hole_d", out var ad) ? ad.GetDouble() : 0,
                Kmin = e.TryGetProperty("Kmin", out var km) && km.ValueKind == JsonValueKind.Number ? km.GetDouble() : 0,
            };
            plates[p.Mark] = p;
        }
        return new PlateCatalogue(plates, path);
    }

    /// <summary>Finds data/catalogue.json next to the running assembly or up the folder tree (development layout).</summary>
    public static string DefaultPath()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(typeof(PlateCatalogue).Assembly.Location) ?? "" })
        {
            var dir = new DirectoryInfo(start);
            while (dir is not null)
            {
                var c = Path.Combine(dir.FullName, "data", "catalogue.json");
                if (File.Exists(c)) return c;
                dir = dir.Parent;
            }
        }
        throw new FileNotFoundException("catalogue.json not found; set the catalogue path in Settings");
    }
}
