using UQ.Core.Building;
using UQ.Core.Catalogue;
using UQ.Core.Design;

namespace UQ.Tests;

/// <summary>The UQ Builder developer pack (design files and golden files) is NDA material and stays outside the repository.
/// Set UQ_DEVPACK to its folder, or keep it at Uniqube/reference files/uniqube-warehouse/.</summary>
public static class DevPack
{
    public static readonly string[] Jobs = ["QW-12", "QW-15", "QW-24", "QW-30", "QW-42", "QW-56", "RC-100D"];

    public static string Root
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("UQ_DEVPACK");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(env)) return env;
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                var c = Path.Combine(dir.FullName, "reference files", "uniqube-warehouse", "UQ Builder developer pack Rev 1", "UQ Builder developer pack Rev 1");
                if (Directory.Exists(c)) return c;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("developer pack not found: set UQ_DEVPACK to the 'UQ Builder developer pack Rev 1' folder");
        }
    }

    public static string DesignPath(string job) => Path.Combine(Root, "design_files", $"fd_{job}.json");
    public static string Golden(string name) => Path.Combine(Root, "golden", name);

    static PlateCatalogue? _cat;
    public static PlateCatalogue Catalogue => _cat ??= PlateCatalogue.Load(PlateCatalogue.DefaultPath());

    public static DesignFile Design(string job) => DesignFile.Load(DesignPath(job));
    public static BuildingModel Building(string job, bool export = false) => Layout.Build(Design(job), Catalogue, new LayoutOptions(export));
}
