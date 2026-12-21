using System.Text.Json;

namespace UQ.Revit;

/// <summary>User settings: paths and production options (spec section 6, Settings).</summary>
public sealed class Settings
{
    /// <summary>Plate catalogue (blank = the catalogue installed with the add-in).</summary>
    public string CataloguePath { get; set; } = "";
    /// <summary>Release root folder (blank = "UQ Releases" next to the project file).</summary>
    public string ReleaseRoot { get; set; } = "";
    /// <summary>The line's network folder: production files are copied there after a release (blank = off).</summary>
    public string LineFolder { get; set; } = "";
    /// <summary>Export job: 11.9 m piece limit instead of 13.0 m.</summary>
    public bool ExportJob { get; set; }
    /// <summary>Place purlins, girts and gable members (provisional until the M1 rules).</summary>
    public bool PlaceSecondary { get; set; } = true;
    /// <summary>Export an IFC 4 Reference View coordination model into model/ on release.</summary>
    public bool ReleaseIfc { get; set; } = true;

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UNIQUBE", "UQBuilder");
    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (JsonException) { }
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
