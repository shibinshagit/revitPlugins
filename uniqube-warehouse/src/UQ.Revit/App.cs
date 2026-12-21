using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;

namespace UQ.Revit;

/// <summary>UQ Builder: the ribbon tab "UNIQUBE Warehouse" (the pyRevit tools keep the "UNIQUBE" tab).</summary>
public sealed class App : IExternalApplication
{
    public const string Tab = "UNIQUBE Warehouse";
    public static string Version => typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public Result OnStartup(UIControlledApplication app)
    {
        try { app.CreateRibbonTab(Tab); } catch (Autodesk.Revit.Exceptions.ArgumentException) { }
        string dll = typeof(App).Assembly.Location;
        PushButtonData B(string name, string text, Type cmd, string tip, string glyph, Color colour) =>
            new(name, text, dll, cmd.FullName)
            {
                ToolTip = tip,
                LargeImage = Icon(glyph, colour, 32),
                Image = Icon(glyph, colour, 16),
            };

        var navy = Color.FromRgb(0x11, 0x18, 0x27);
        var blue = Color.FromRgb(0x1D, 0x4E, 0xD8);
        var green = Color.FromRgb(0x15, 0x80, 0x3D);
        var amber = Color.FromRgb(0xB4, 0x53, 0x09);

        var design = app.CreateRibbonPanel(Tab, "Design");
        design.AddItem(B("UQ_New", "New\nbuilding", typeof(Commands.NewBuildingCommand),
            "Type the spans, length, bay, eave height and wind: the whole building is generated and built (preliminary sections).\nRun again to change the dimensions.", "NB", blue));
        design.AddItem(B("UQ_Import", "Import\ndesign", typeof(Commands.ImportDesignCommand),
            "Reads the design tool's checked design file (fd_*.json), validates it and creates the grids and levels. Needed for Release.", "IN", navy));
        design.AddItem(B("UQ_Build", "Build /\nUpdate", typeof(Commands.BuildCommand),
            "Creates or updates every frame member, plate and base from the design. Unchanged elements are left alone.", "BU", blue));

        var check = app.CreateRibbonPanel(Tab, "Check");
        check.AddItem(B("UQ_Check", "Check", typeof(Commands.CheckCommand),
            "Runs every rule (R01 to R19) and the plate clash check; select the elements each fault points at.", "CK", green));
        check.AddStackedItems(
            B("UQ_Holes", "Hole preview", typeof(Commands.HolePreviewCommand), "Shows every hole coloured by gauge line, without adding elements.", "HP", green),
            B("UQ_HolesOff", "Clear preview", typeof(Commands.ClearPreviewCommand), "Hides the hole preview.", "X", Colors.Gray));

        var prod = app.CreateRibbonPanel(Tab, "Production");
        prod.AddItem(B("UQ_Release", "Release", typeof(Commands.ReleaseCommand),
            "Runs Check and writes the production files, lists, plates, labels and the coordination model into a new release folder.", "RE", amber));
        prod.AddItem(B("UQ_Log", "Production\nlog", typeof(Commands.ProductionLogCommand),
            "Reads the line's production log and marks the members made, with coil numbers.", "PL", amber));

        var setup = app.CreateRibbonPanel(Tab, "Setup");
        setup.AddItem(B("UQ_Settings", "Settings", typeof(Commands.SettingsCommand),
            $"Release folder, line folder, catalogue and production options.\nUQ Builder {Version}", "ST", Colors.DimGray));
        return Result.Succeeded;
    }

    public Result OnShutdown(UIControlledApplication app)
    {
        HolePreview.Clear();
        return Result.Succeeded;
    }

    static BitmapSource Icon(string glyph, Color colour, int size)
    {
        var v = new DrawingVisual();
        using (var g = v.RenderOpen())
        {
            double r = size * 0.18;
            g.DrawRoundedRectangle(new SolidColorBrush(colour), null, new Rect(0.5, 0.5, size - 1, size - 1), r, r);
            var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                size * (glyph.Length > 1 ? 0.42 : 0.6), Brushes.White, 1.0);
            g.DrawText(text, new Point((size - text.Width) / 2, (size - text.Height) / 2));
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        bmp.Freeze();
        return bmp;
    }
}
