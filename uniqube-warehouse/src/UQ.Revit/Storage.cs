using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace UQ.Revit;

/// <summary>Extensible storage schemas of spec section 5. All fields are text so the data reads the same in every tool.</summary>
public static class Storage
{
    public const string AppId = "UQBuilder";
    const string Vendor = "UNIQUBE";

    static readonly Guid ElementGuid = new("8f2b6a51-3c1e-4d7a-9b0e-6a1f5c2d7e01");
    static readonly Guid HolesGuid = new("8f2b6a51-3c1e-4d7a-9b0e-6a1f5c2d7e02");
    static readonly Guid JointGuid = new("8f2b6a51-3c1e-4d7a-9b0e-6a1f5c2d7e03");
    static readonly Guid StitchesGuid = new("8f2b6a51-3c1e-4d7a-9b0e-6a1f5c2d7e04");
    static readonly Guid BuildingGuid = new("8f2b6a51-3c1e-4d7a-9b0e-6a1f5c2d7e05");

    static Schema Get(Guid guid, string name, string doc, params string[] fields)
    {
        var s = Schema.Lookup(guid);
        if (s is not null) return s;
        var b = new SchemaBuilder(guid);
        b.SetSchemaName(name);
        b.SetDocumentation(doc);
        b.SetVendorId(Vendor);
        b.SetReadAccessLevel(AccessLevel.Public);
        b.SetWriteAccessLevel(AccessLevel.Public);
        foreach (var f in fields) b.AddSimpleField(f, typeof(string));
        return b.Finish();
    }

    /// <summary>Identity on every element UQ Builder creates: UQ id, kind and a signature of what was built.</summary>
    public static Schema Element => Get(ElementGuid, "UQ_Element", "UQ.Element v1: UQ id of a UQ Builder element", "UqId", "Kind", "Mark", "Signature", "Production");
    /// <summary>UQ.Holes v1: one line per hole "x;face;y;type;gauge;source" on the L channel, X from the leading end.</summary>
    public static Schema Holes => Get(HolesGuid, "UQ_Holes", "UQ.Holes v1: hole list of a member", "Holes", "LeadingEnd");
    public static Schema Joint => Get(JointGuid, "UQ_Joint", "UQ.Joint v1: connection data", "JointId", "Code", "PlateMark", "BoltCount", "BoltSpec", "Members", "Utilisation");
    public static Schema Stitches => Get(StitchesGuid, "UQ_Stitches", "UQ.Stitches v1: stitch positions of a pair", "Positions", "PackerMark");
    public static Schema Building => Get(BuildingGuid, "UQ_Building", "UQ.Building v1: design link and release history",
        "DesignFile", "DesignSha256", "DesignJson", "Job", "ToolVersion", "BuilderVersion", "Releases", "LastCheck", "ExportJob");

    public static void Set(Element e, Schema s, IReadOnlyDictionary<string, string> values)
    {
        var ent = e.GetEntity(s);
        if (!ent.IsValid()) ent = new Entity(s);
        foreach (var (k, v) in values) ent.Set(k, v ?? "");
        e.SetEntity(ent);
    }

    public static string Read(Element e, Schema s, string field)
    {
        var ent = e.GetEntity(s);
        return ent.IsValid() ? ent.Get<string>(field) ?? "" : "";
    }

    public static string UqId(Element e) => Read(e, Element, "UqId");
}
