using Autodesk.Revit.DB;
using Autodesk.Revit.DB.DirectContext3D;
using Autodesk.Revit.DB.ExternalService;
using UQ.Core.Building;
using UQ.Core.Model;
using UQ.Core.Rules;
using static UQ.Revit.Units;

namespace UQ.Revit;

/// <summary>Draws every hole of the built members as a small coloured cross (by gauge line) without adding elements to the model.</summary>
public sealed class HolePreview : IDirectContext3DServer
{
    static readonly Guid ServerId = new("8f2b6a51-3c1e-4d7a-9b0e-6a1f5c2d7e10");
    static HolePreview? _server;

    readonly List<(XYZ p, XYZ a, XYZ b, ColorWithTransparency c)> _marks = [];
    string _docKey = "";
    readonly List<(VertexBuffer vb, IndexBuffer ib, int lines)> _buffers = [];
    VertexFormat? _vf;
    EffectInstance? _fx;
    Outline? _box;

    public static int Show(Document doc, BuildingModel b)
    {
        var svc = (MultiServerService)ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService);
        if (_server is null)
        {
            _server = new HolePreview();
            svc.AddServer(_server);
        }
        _server.Load(doc, b);
        var active = svc.GetActiveServerIds();
        if (!active.Contains(ServerId)) { active.Add(ServerId); svc.SetActiveServers(active); }
        return _server._marks.Count;
    }

    public static void Clear()
    {
        if (_server is null) return;
        _server._marks.Clear();
        _server.Dispose();
        var svc = (MultiServerService)ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService);
        var active = svc.GetActiveServerIds();
        if (active.Remove(ServerId)) svc.SetActiveServers(active);
    }

    public static bool Active => _server is { _marks.Count: > 0 };

    static ColorWithTransparency Colour(Hole h) => h.Face != Faces.Web ? new(30, 120, 230, 0) : h.Gauge switch
    {
        "G1+" or "G1-" => new(220, 40, 40, 0),
        "G2+" or "G2-" => new(240, 150, 0, 0),
        "C" or "0" => new(30, 160, 70, 0),
        _ => new(140, 40, 200, 0),
    };

    void Load(Document doc, BuildingModel b)
    {
        Dispose();
        _marks.Clear();
        _docKey = doc.Title;
        double r = Ft(12);
        var min = new XYZ(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = -min;
        foreach (var m in b.Members.Where(m => m.Type is not null))
        {
            var axis = Dir(m.Axis);
            var top = Dir(m.Top);
            var lat = Math.Abs(axis.Y) < 1e-6 ? XYZ.BasisY : top.CrossProduct(axis).Normalize();
            var origin = Xyz(m.Start);
            double half = m.Section.D / 2;
            foreach (var (side, holes) in new[] { (-1, (IEnumerable<Hole>)m.Type!.Holes), (1, SigmaRules.MirrorHand(m.Type.Holes)) })
                foreach (var h in holes)
                {
                    XYZ p, n;
                    if (h.Face == Faces.Web)
                    {
                        p = origin + axis * Ft(h.X) + top * Ft(h.Y) + lat * (side * Ft(5.0));
                        n = lat;
                    }
                    else
                    {
                        double z = h.Face == Faces.FlangeTop ? half : -half;
                        p = origin + axis * Ft(h.X) + top * Ft(z) + lat * (side * Ft(5.0 + Math.Abs(h.Y)));
                        n = top;
                    }
                    var a = axis * r;
                    var c = n.CrossProduct(axis).Normalize() * r;
                    _marks.Add((p, a, c, Colour(h)));
                    min = new XYZ(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                    max = new XYZ(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
                }
        }
        _box = _marks.Count > 0 ? new Outline(min, max) : null;
    }

    void Dispose()
    {
        foreach (var (vb, ib, _) in _buffers) { vb.Dispose(); ib.Dispose(); }
        _buffers.Clear();
        _vf?.Dispose(); _fx?.Dispose();
        _vf = null; _fx = null;
    }

    /// <summary>Index buffers hold 16-bit indices, so the crosses go into buffers of at most 8,000 holes each.</summary>
    void Prepare()
    {
        Dispose();
        const int perBuffer = 8000;
        for (int start = 0; start < _marks.Count; start += perBuffer)
        {
            int n = Math.Min(perBuffer, _marks.Count - start), lines = n * 2, verts = lines * 2;
            var vb = new VertexBuffer(verts * VertexPositionColored.GetSizeInFloats());
            vb.Map(verts * VertexPositionColored.GetSizeInFloats());
            var vs = vb.GetVertexStreamPositionColored();
            for (int i = start; i < start + n; i++)
            {
                var (p, a, c, col) = _marks[i];
                vs.AddVertex(new VertexPositionColored(p - a, col));
                vs.AddVertex(new VertexPositionColored(p + a, col));
                vs.AddVertex(new VertexPositionColored(p - c, col));
                vs.AddVertex(new VertexPositionColored(p + c, col));
            }
            vb.Unmap();
            var ib = new IndexBuffer(lines * IndexLine.GetSizeInShortInts());
            ib.Map(lines * IndexLine.GetSizeInShortInts());
            var ix = ib.GetIndexStreamLine();
            for (int i = 0; i < lines; i++) ix.AddLine(new IndexLine(2 * i, 2 * i + 1));
            ib.Unmap();
            _buffers.Add((vb, ib, lines));
        }
        _vf = new VertexFormat(VertexFormatBits.PositionColored);
        _fx = new EffectInstance(VertexFormatBits.PositionColored);
    }

    public void RenderScene(View view, DisplayStyle displayStyle)
    {
        if (_marks.Count == 0 || view.Document.Title != _docKey) return;
        if (_buffers.Count == 0 || !_buffers[0].vb.IsValid()) Prepare();
        foreach (var (vb, ib, lines) in _buffers)
            DrawContext.FlushBuffer(vb, lines * 2, ib, lines * IndexLine.GetSizeInShortInts(), _vf!, _fx!, PrimitiveType.LineList, 0, lines);
    }

    public Guid GetServerId() => ServerId;
    public string GetVendorId() => "UNIQUBE";
    public ExternalServiceId GetServiceId() => ExternalServices.BuiltInExternalServices.DirectContext3DService;
    public string GetName() => "UQ Builder hole preview";
    public string GetDescription() => "Holes of UQ members coloured by gauge line";
    public string GetApplicationId() => "";
    public string GetSourceId() => "";
    public bool UsesHandles() => false;
    public bool CanExecute(View view) => _marks.Count > 0 && view.Document.Title == _docKey && view is View3D or ViewPlan or ViewSection;
    public Outline? GetBoundingBox(View view) => _box;
    public bool UseInTransparentPass(View view) => false;
}
