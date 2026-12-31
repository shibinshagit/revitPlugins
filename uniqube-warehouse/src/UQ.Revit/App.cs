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

        var panel = app.CreateRibbonPanel(Tab, "UNIQUBE");
        panel.AddItem(B("UQ_Warehouse", "Warehouse", typeof(Commands.WarehouseCommand),
            "Enter the client's building (span, length, eave, bay, wind and sections): the plug-in designs it to ASCE 7-16 / AISI S100 / AISC 360, " +
            "models every frame, purlin, girt, plate, bolt and rod, checks it, makes the shop drawings and schedules, writes the CNC files " +
            $"and the UNIQUBE OS hand-off.\nUQ Builder {Version}", "UQ", Color.FromRgb(0x1C, 0x6E, 0x9E)));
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
