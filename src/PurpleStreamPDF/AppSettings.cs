using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>What the app remembers between runs, in %AppData%\PurpleStreamPDF\settings.json.</summary>
public sealed class AppSettings
{
    const int MaxRecentFiles = 10;

    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PurpleStreamPDF", "settings.json");
    /// <summary>Where they were under the app's first name, read until the first save under the new one.</summary>
    static readonly string OldFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PocketPDF", "settings.json");

    /// <summary>Set when the file is there but couldn't be opened: saving would put defaults over it.</summary>
    bool _keepFile;

    public double? Left { get; set; }
    public double? Top { get; set; }
    public double? Width { get; set; }
    public double? Height { get; set; }
    public bool Maximized { get; set; }
    public bool PagesPanelOpen { get; set; } = true;
    /// <summary>Whether the tool palette panel is open (View ▸ Tool palette).</summary>
    public bool ToolPaletteOpen { get; set; } = true;
    /// <summary>Whether the side panel shows its Layers tab (View ▸ Layers).</summary>
    public bool LayersOpen { get; set; }
    /// <summary>The fill picker lists the company's colours (company-colours.txt) instead of its own.</summary>
    public bool ShowCompanyFills { get; set; }
    /// <summary>The hatch picker lists the ANSI patterns instead of hatch and crosshatch.</summary>
    public bool ShowAnsiHatches { get; set; }
    /// <summary>Lets AI assistants on this computer read the open drawing and add markups to it, over MCP (see MainWindow.Assistant).</summary>
    public bool AssistantConnection { get; set; }
    /// <summary>The side panel's width (tool palette, layers, search), as dragged at its left edge.</summary>
    public double ToolPaletteWidth { get; set; } = 220;
    /// <summary>A folder of DXF symbols on a shared drive, read only: the app never writes there. Null for none.</summary>
    public string? SharedSymbolFolder { get; set; }
    /// <summary>The user's own folder of DXF symbols; null for <see cref="DefaultLocalSymbolFolder"/>.</summary>
    public string? LocalSymbolFolder { get; set; }
    /// <summary>The symbol last picked from each palette tile with a menu, by "section\folder" (Steel\UB), as its name.</summary>
    public Dictionary<string, string> SymbolPicks { get; set; } = [];
    /// <summary>The length in mm typed under each palette tile whose symbols take one (a bolt's), by "section\folder".</summary>
    public Dictionary<string, double> SymbolLengths { get; set; } = [];
    /// <summary>The depth in mm typed under each palette tile whose symbols take one (an opaque break line's mask), by "section\folder".</summary>
    public Dictionary<string, double> SymbolDepths { get; set; } = [];
    /// <summary>The palette's folder tiles switched off in Settings ▸ Tool palette, by "section\folder"; ones added later start shown.</summary>
    public List<string> HiddenSymbolGroups { get; set; } = [];
    /// <summary>The style each tool was last left in (Highlight, Select…), as the template pickers' tags by picker name.</summary>
    public Dictionary<string, Dictionary<string, string>> ToolStyles { get; set; } = [];

    public static readonly string DefaultLocalSymbolFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PurpleStreamPDF", "Symbols");
    public bool Snap { get; set; } = true;
    /// <summary>The CAD line tool's Polyline box: carry on from point to point. Its Fill box: fill a polyline once closed.</summary>
    public bool CadChain { get; set; } = true;
    public bool CadChainFill { get; set; }
    /// <summary>Experimental: the CAD size boxes also shown in a small box next to the cursor (View ▸ Size box at cursor).</summary>
    public bool CursorSizeBox { get; set; } = true;
    /// <summary>The snaps switched off next to the Snap box, by name, so snaps added later start on.</summary>
    public List<string> SnapsOff { get; set; } = [];
    /// <summary>The grid over the sheet and the rulers (View ▸ Grid and rulers).</summary>
    public bool ShowGrid { get; set; }
    /// <summary>How the grid looks (View ▸ Grid settings).</summary>
    public GridStyle Grid { get; set; } = new();
    /// <summary>False shows the drawing's lines one pixel wide.</summary>
    public bool LineWeights { get; set; } = true;
    /// <summary>Zoomed in past the page image's size, the part in view is drawn sharp.</summary>
    public bool SharpZoom { get; set; } = true;
    /// <summary>Shape and outline of new callouts and clouds, as the pickers' tags.</summary>
    public string AreaShape { get; set; } = "Box";
    public string AreaOutline { get; set; } = "Cloud";
    /// <summary>Pattern of new CAD hatches, as the hatch picker's tag.</summary>
    public string HatchPattern { get; set; } = "Lines";
    /// <summary>Dark or light window, as switched in View; null follows Windows.</summary>
    public bool? DarkMode { get; set; }
    public string? LastFolder { get; set; }
    /// <summary>
    /// The tool templates on the tool bar. To start with, dashed-box callouts whose colour says what to do, for review
    /// markups a script or AI can act on, and a Comment for the reviewer to read, which asks for no change.
    /// </summary>
    public List<ToolTemplate> Templates { get; set; } = [.. ReviewTools()];

    static IEnumerable<ToolTemplate> ReviewTools() =>
        [Review("Delete", "#E53935"), Review("Edit", "#1E88E5"), Review("Add", "#43A047"), Review("Comment", "#FF00FF")];

    static ToolTemplate Review(string name, string color) =>
        new() { Name = name, Tool = "CalloutTool", Styles = { ["ColorPicker"] = color, ["ShapePicker"] = "Box", ["LineStylePicker"] = "Dashed" } };

    /// <summary>How far the review tools in <see cref="Templates"/> have been brought up to date (see <see cref="UpgradeReviewTools"/>).</summary>
    public int ReviewToolsVersion { get; set; }

    /// <summary>
    /// Version 1: the clouded Delete, Edit and Add callouts saved by earlier versions become dashed boxes, and Comment
    /// joins them. Runs once, so a review tool changed or removed since stays as the user left it.
    /// </summary>
    internal void UpgradeReviewTools()
    {
        if (ReviewToolsVersion >= 1) return;
        ReviewToolsVersion = 1;
        var defaults = ReviewTools().ToList();
        foreach (var template in Templates)
            if (template is { Section: null, Tool: "CalloutTool" } && template.Styles.GetValueOrDefault("LineStylePicker") == "Cloud"
                && defaults.Find(review => review.Name == template.Name) is { } review)
                template.Styles = review.Styles;
        if (!Templates.Any(template => template.Name.Equals("Comment", StringComparison.OrdinalIgnoreCase)))
        {
            int afterReviewTools = Templates.FindLastIndex(template => template.Section == null) + 1;
            Templates.Insert(afterReviewTools, defaults[^1]);
        }
    }
    public List<string> RecentFiles { get; set; } = [];

    // The styles set in Settings.
    public QaBoxStyle QaBox { get; set; } = new();
    public DiffCloudStyle DiffCloud { get; set; } = new();
    public DimensionStyle Dimension { get; set; } = new();

    /// <summary>The saved settings, or defaults if there are none or the file is unreadable.</summary>
    public static AppSettings Load()
    {
        string path = File.Exists(FilePath) ? FilePath : OldFilePath;
        try
        {
            var settings = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new() : new();
            settings.UpgradeReviewTools();
            return settings;
        }
        catch (JsonException)
        {
            // Damaged: kept beside the new settings, so tools and templates in it can still be taken out by hand.
            try { File.Copy(path, Path.ChangeExtension(path, ".damaged.json"), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new() { _keepFile = true };
        }
    }

    /// <summary>Saves the settings. Failing to save only loses preferences, so errors are ignored.</summary>
    public void Save()
    {
        if (_keepFile) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // Written beside it and swapped in, so a crash or a full disk never leaves half a file.
            string temporaryPath = FilePath + ".saving";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Puts a file at the top of the recent list.</summary>
    public void AddRecentFile(string filePath)
    {
        RecentFiles.RemoveAll(path => string.Equals(path, filePath, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, filePath);
        if (RecentFiles.Count > MaxRecentFiles) RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        LastFolder = Path.GetDirectoryName(filePath);
    }
}

/// <summary>A tool and its style saved under a name. Markups drawn with it carry the name as their subject (/Subj in the file).</summary>
public sealed class ToolTemplate
{
    public string Name { get; set; } = "";
    /// <summary>The tool's button, for example "CalloutTool".</summary>
    public string Tool { get; set; } = "";
    /// <summary>Each style picker's name and the tag of the item picked in it.</summary>
    public Dictionary<string, string> Styles { get; set; } = [];
    /// <summary>The tool palette section it shows in: null for the review tools, <see cref="MyTools"/> for ones the user saved.</summary>
    public string? Section { get; set; }

    public const string MyTools = "My tools";
}

/// <summary>The boxes the QA checks (text overlaps, spelling) put round what they find.</summary>
public sealed class QaBoxStyle
{
    public string Color { get; set; } = "#E53935";
    public double LineWidth { get; set; } = 1;
    /// <summary>Room between the text and the box, in points.</summary>
    public double Margin { get; set; } = 1.5;
}

/// <summary>The clouds Compare puts round the changes it finds.</summary>
public sealed class DiffCloudStyle
{
    public string Color { get; set; } = "#E53935";
    public double LineWidth { get; set; } = 1;
    public AreaLineStyle Outline { get; set; } = AreaLineStyle.Cloud;
}

/// <summary>How new CAD dimensions look.</summary>
public sealed class DimensionStyle
{
    public string Color { get; set; } = "#E53935";
    public double LineWidth { get; set; } = 0.5;
    public LineEnding Ending { get; set; } = LineEnding.Tick;
    /// <summary>Text height on paper, in points.</summary>
    public double TextSize { get; set; } = CadDimensionMarkup.DefaultTextSize;
}

/// <summary>The grid over the sheet: like technical graph paper, dark major lines and light minor ones, in mm on paper.</summary>
public sealed class GridStyle
{
    public double MajorMm { get; set; } = 10;
    /// <summary>0 for no minor lines.</summary>
    public double MinorMm { get; set; } = 1;
    /// <summary>How far in from the sheet's edges the grid stops.</summary>
    public double BorderMm { get; set; } = 10;
    public string MajorColor { get; set; } = "#808080";
    public string MinorColor { get; set; } = "#D9D9D9";

    [System.Text.Json.Serialization.JsonIgnore]
    public GridSpacing Spacing => new(MajorMm, MinorMm, BorderMm);
}

/// <summary>Shows a path's file name or its folder, for the recent files list.</summary>
public sealed class PathParts(Func<string, string?> part) : IValueConverter
{
    public static PathParts FileName { get; } = new(Path.GetFileName);
    public static PathParts Folder { get; } = new(Path.GetDirectoryName);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is string path ? part(path) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
