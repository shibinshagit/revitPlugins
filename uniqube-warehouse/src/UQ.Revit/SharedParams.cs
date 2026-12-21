using Autodesk.Revit.DB;

namespace UQ.Revit;

/// <summary>Adds the UNIQUBE shared parameter file (37 parameters, fixed GUIDs) and binds the groups to their categories.
/// Never creates a parameter of the same name by hand.</summary>
public static class SharedParams
{
    public static readonly BuiltInCategory[] MemberCategories = [BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming];
    public static readonly BuiltInCategory[] ConnectionCategories = [BuiltInCategory.OST_StructConnections, BuiltInCategory.OST_GenericModel];

    public static string FilePath => Path.Combine(Session.DataFolder, "UQ_SharedParameters.txt");

    static readonly Dictionary<string, Guid> Guids = new();

    public static Guid Id(string name)
    {
        if (Guids.Count == 0) Load();
        return Guids.TryGetValue(name, out var g) ? g : throw new KeyNotFoundException($"shared parameter {name} is not in UQ_SharedParameters.txt");
    }

    static void Load()
    {
        foreach (var line in File.ReadAllLines(FilePath))
        {
            var f = line.Split('\t');
            if (f.Length > 2 && f[0] == "PARAM") Guids[f[2]] = Guid.Parse(f[1]);
        }
    }

    /// <summary>Binds every group that is not bound yet. Returns the number of parameters bound in this call.</summary>
    public static int Ensure(Document doc)
    {
        var app = doc.Application;
        int bound = 0;
        string previous = app.SharedParametersFilename;
        try
        {
            app.SharedParametersFilename = FilePath;
            var file = app.OpenSharedParameterFile() ?? throw new InvalidOperationException("cannot open " + FilePath);
            foreach (var group in file.Groups)
            {
                var cats = group.Name switch
                {
                    "UQ_Member" => MemberCategories,
                    "UQ_Connection" => ConnectionCategories,
                    "UQ_Project" => [BuiltInCategory.OST_ProjectInformation],
                    _ => Array.Empty<BuiltInCategory>(),
                };
                if (cats.Length == 0) continue;
                var set = app.Create.NewCategorySet();
                foreach (var c in cats)
                {
                    var cat = Category.GetCategory(doc, c);
                    if (cat is not null && cat.AllowsBoundParameters) set.Insert(cat);
                }
                foreach (ExternalDefinition def in group.Definitions)
                {
                    if (SharedParameterElement.Lookup(doc, def.GUID) is not null && IsBound(doc, def.Name)) continue;
                    var binding = app.Create.NewInstanceBinding(set);
                    if (doc.ParameterBindings.Insert(def, binding, GroupTypeId.Data)) bound++;
                    else doc.ParameterBindings.ReInsert(def, binding, GroupTypeId.Data);
                }
            }
        }
        finally
        {
            try { app.SharedParametersFilename = previous ?? ""; } catch { }
        }
        return bound;
    }

    static bool IsBound(Document doc, string name)
    {
        var it = doc.ParameterBindings.ForwardIterator();
        while (it.MoveNext())
            if (it.Key is Definition d && d.Name == name) return true;
        return false;
    }

    public static void Set(Element e, string name, string value) => e.get_Parameter(Id(name))?.Set(value ?? "");
    public static void Set(Element e, string name, int value) => e.get_Parameter(Id(name))?.Set(value);
    public static void Set(Element e, string name, double valueInternal) => e.get_Parameter(Id(name))?.Set(valueInternal);
    public static void SetMm(Element e, string name, double mm) => e.get_Parameter(Id(name))?.Set(Units.Ft(mm));
    public static string Get(Element e, string name) => e.get_Parameter(Id(name))?.AsString() ?? "";
}
