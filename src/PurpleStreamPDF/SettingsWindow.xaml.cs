using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// The settings as lists, one per tab: the styles the app draws with on its own (QA boxes, compare clouds, new dimensions),
/// the tool palette (its switch, folders and which folder tiles it shows) and the letter shortcuts. Each list is
/// rows (SettingRows.cs) made here; OK saves every row into the settings and the shortcut file.
/// </summary>
public partial class SettingsWindow : Window
{
    public const string ToolPaletteTab = "Tool palette";
    public const string GridTab = "Grid";

    static readonly double[] LineWidths = [0.25, 0.35, 0.5, 0.7, 1, 1.5, 2, 3];
    static readonly double[] Margins = [0, 0.5, 1, 1.5, 2, 3, 5];
    static readonly double[] TextSizes = [6, 7, 8, 9, 10, 12, 14];
    const string Points = "{0:0.##} pt";

    readonly List<SettingRow> _rows; // the General, Tool palette and Grid lists
    readonly List<KeysRow> _shortcutRows;
    readonly string _shortcutsAtStart;

    /// <param name="symbolGroups">The palette's folder tiles ("Steel\UB") to list for switching on and off.</param>
    /// <param name="tab">The header of the tab to open on; null for the first.</param>
    public SettingsWindow(AppSettings settings, IEnumerable<string> symbolGroups, string? tab = null)
    {
        InitializeComponent();
        var (qa, diff, dimension) = (settings.QaBox, settings.DiffCloud, settings.Dimension); // changed in place: the markup layer holds the dimension style
        const string QaNote = "Check text overlaps and Check spelling put these round what they find. Tools ▸ Clear QA markers removes them all.";
        const string DiffNote = "Put round each change found when comparing with an old revision.";
        const string DimensionNote = "How new CAD dimensions look. Ones already drawn keep their look; select them to restyle them from the bar along the top.";
        var assistants = new CheckRow("AI assistants", "Let AI assistants work on the open drawing", settings.AssistantConnection, value => settings.AssistantConnection = value)
            { Note = $"Claude and other assistants on this computer can read the drawing and add markups (each request is one undo step). They connect to {MainWindow.AssistantAddress}" };
        List<SettingRow> general =
        [
            assistants,
            new ButtonRow("AI assistants", "Claude desktop app", "Register with Claude", () =>
            {
                assistants.Value = true; // no use registered without it
                MessageBox.Show(this, MainWindow.RegisterWithClaude(), "Register with Claude");
            }) { Note = "Adds PurpleStreamPDF to the Claude desktop app's connectors, so you can ask Claude to work on the open drawing in a chat" },
            new ButtonRow("AI assistants", "Claude desktop app", "Unregister from Claude",
                () => MessageBox.Show(this, MainWindow.UnregisterFromClaude(), "Unregister from Claude"))
                { Note = "Takes PurpleStreamPDF off the Claude desktop app's connectors again; Claude's other settings are kept" },
            new ButtonRow("Updates", "Central version", "Set central folder…", () => Updater.SetCentralFolder(this))
                { Note = $"For whoever hands out new versions: picks the release folder on the server that every copy updates from. {Updater.Status()}" },
            new ColorRow("QA check boxes", "Colour", qa.Color, value => qa.Color = value) { Note = QaNote },
            Numbers("QA check boxes", "Line weight", LineWidths, qa.LineWidth, value => qa.LineWidth = value, QaNote),
            Numbers("QA check boxes", "Room round the text", Margins, qa.Margin, value => qa.Margin = value, QaNote),
            new ColorRow("Compare clouds", "Colour", diff.Color, value => diff.Color = value) { Note = DiffNote },
            Numbers("Compare clouds", "Line weight", LineWidths, diff.LineWidth, value => diff.LineWidth = value, DiffNote),
            Choice("Compare clouds", "Outline", [AreaLineStyle.Cloud, AreaLineStyle.Dashed, AreaLineStyle.Solid], diff.Outline, value => diff.Outline = value, DiffNote),
            new ColorRow("Dimensions", "Colour", dimension.Color, value => dimension.Color = value) { Note = DimensionNote },
            Numbers("Dimensions", "Line weight", LineWidths, dimension.LineWidth, value => dimension.LineWidth = value, DimensionNote),
            Choice("Dimensions", "Line ends", [LineEnding.Tick, LineEnding.Arrow, LineEnding.Dot, LineEnding.None], dimension.Ending, value => dimension.Ending = value, DimensionNote),
            Numbers("Dimensions", "Text size", TextSizes, dimension.TextSize, value => dimension.TextSize = value, DimensionNote),
        ];
        List<SettingRow> palette =
        [
            new FolderRow("Tool palette", "Shared symbol folder", settings.SharedSymbolFolder, "None", "Clear", value => settings.SharedSymbolFolder = value)
                { Note = "A folder of symbols on a shared drive. It is only read, never written to" },
            new FolderRow("Tool palette", "Local symbol folder", settings.LocalSymbolFolder, AppSettings.DefaultLocalSymbolFolder, "Default", value => settings.LocalSymbolFolder = value)
                { Note = "Your own folder of symbols" },
            .. symbolGroups.Select(key => new CheckRow("Shown in the palette", key, !settings.HiddenSymbolGroups.Contains(key, StringComparer.OrdinalIgnoreCase), on =>
            {
                settings.HiddenSymbolGroups.RemoveAll(hidden => hidden.Equals(key, StringComparison.OrdinalIgnoreCase));
                if (!on) settings.HiddenSymbolGroups.Add(key);
            })),
        ];
        var grid = settings.Grid;
        const string GridNote = "In mm on paper. Pick a size or type your own";
        List<SettingRow> gridRows =
        [
            new SizeRow("Grid", "Major lines every", GridSpacing.UsualSpacings, grid.MajorMm, value => grid.MajorMm = value)
                { Note = $"{GridNote}. Drawn in the major colour" },
            new SizeRow("Grid", "Minor lines every", GridSpacing.UsualSpacings, grid.MinorMm, value => grid.MinorMm = value, none: "None")
                { Note = $"{GridNote}, smaller than the major spacing; None for major lines only" },
            new ColorRow("Grid", "Major line colour", grid.MajorColor, value => grid.MajorColor = value) { Note = "Dark grey to start with" },
            new ColorRow("Grid", "Minor line colour", grid.MinorColor, value => grid.MinorColor = value) { Note = "Light grey to start with" },
            new SizeRow("Grid", "Border from the sheet's edge", [0, 5, 10, 20, 100], grid.BorderMm, value => grid.BorderMm = value)
                { Note = "How far in from the sheet's edges the grid stops; a frame is drawn there. 0 runs the grid to the edges" },
            new CheckRow("Snapping", "Snap to grid and guide lines", !settings.SnapsOff.Contains(nameof(SnapKind.Grid)), on =>
            {
                settings.SnapsOff.Remove(nameof(SnapKind.Grid));
                if (!on) settings.SnapsOff.Add(nameof(SnapKind.Grid));
            }) { Note = "While the grid is shown, points snap to its lines and to the guides when no point of the drawing or the markups is in reach. Hold Ctrl not to snap. Also next to the Snap box" },
        ];
        _rows = [.. general, .. palette, .. gridRows];
        Show(GeneralList, general);
        Show(PaletteList, palette);
        Show(GridList, gridRows);

        _shortcutsAtStart = ShortcutFile.Load().Format();
        var map = ShortcutMap.Parse(_shortcutsAtStart, out _);
        _shortcutRows = [.. ShortcutMap.Commands.Select(command => new KeysRow(command.Id, command.Name, string.Join(", ", map.KeysOf(command.Id))))];
        Show(ShortcutList, _shortcutRows);
        OpenShortcutFile.ToolTip = ShortcutFile.FilePath;

        if (Tabs.Items.Cast<TabItem>().FirstOrDefault(item => (string)item.Header == tab) is { } open) Tabs.SelectedItem = open;
    }

    /// <summary>Fills a list with rows, under their headings if they have any.</summary>
    void Show(ListView list, IEnumerable<SettingRow> rows)
    {
        list.ItemsSource = rows;
        if (rows.All(row => row.Group == null)) return;
        CollectionViewSource.GetDefaultView(rows).GroupDescriptions.Add(new PropertyGroupDescription(nameof(SettingRow.Group)));
        list.GroupStyle.Add((GroupStyle)FindResource("Headings"));
    }

    /// <summary>Sizes in points to pick from, in order, the current one among them even if it isn't a usual size.</summary>
    static ChoiceRow Numbers(string group, string name, double[] values, double current, Action<double> save, string note) =>
        new(group, name, values.Append(current).Distinct().Order().Cast<object>(), current, value => save((double)value), Points) { Note = note };

    static ChoiceRow Choice<T>(string group, string name, T[] choices, T current, Action<T> save, string note) where T : struct, Enum =>
        new(group, name, choices.Cast<object>(), current, value => save((T)value)) { Note = note };

    void OnSearchShortcuts(object sender, TextChangedEventArgs e)
    {
        string text = ShortcutSearch.Text.Trim();
        CollectionViewSource.GetDefaultView(_shortcutRows).Filter = text.Length == 0 ? null
            : row => ((KeysRow)row).Name.Contains(text, StringComparison.OrdinalIgnoreCase) || (((KeysRow)row).Value as string ?? "").Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    void OnDefaultShortcuts(object sender, RoutedEventArgs e)
    {
        var defaults = ShortcutMap.Defaults();
        foreach (var row in _shortcutRows) row.Value = string.Join(", ", defaults.KeysOf(row.Id));
    }

    void OnOpenShortcutFile(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(ShortcutFile.FilePath) { UseShellExecute = true }); // the window picks up the changes when it is back in front

    /// <summary>The shortcuts as typed in the list, or null after saying what is wrong with them.</summary>
    ShortcutMap? EditedShortcuts()
    {
        var map = ShortcutMap.Defaults();
        foreach (var row in _shortcutRows)
        {
            if (ShortcutMap.ParseKeys(row.Value as string ?? "") is not { } keys)
            {
                ShowShortcut(row);
                MessageBox.Show(this, $"{row.Name}: use the letters A to Z only, at most three for one shortcut, with a comma between two shortcuts.", "Shortcuts");
                return null;
            }
            map.Set(row.Id, keys);
        }
        if (map.Problem() is { } problem)
        {
            ShowShortcut(null);
            MessageBox.Show(this, problem, "Shortcuts");
            return null;
        }
        return map;
    }

    /// <summary>The Shortcuts tab, unfiltered, with this row in view.</summary>
    void ShowShortcut(KeysRow? row)
    {
        Tabs.SelectedIndex = Tabs.Items.Count - 1;
        ShortcutSearch.Text = "";
        if (row == null) return;
        ShortcutList.SelectedItem = row;
        ShortcutList.ScrollIntoView(row);
    }

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (_rows.OfType<SizeRow>().FirstOrDefault(row => row.Mm == null) is { } wrong)
        {
            Tabs.SelectedItem = Tabs.Items.Cast<TabItem>().First(item => (string)item.Header == GridTab);
            MessageBox.Show(this, $"{wrong.Name}: type a size in mm, from 0 to 1000.", "Grid");
            return;
        }
        if (EditedShortcuts() is not { } shortcuts) return;
        if (shortcuts.Format() != _shortcutsAtStart) ShortcutFile.Save(shortcuts); // untouched, a file edited by hand meanwhile stays as it is
        foreach (var row in _rows) row.Save();
        DialogResult = true;
    }

    void OnPickColor(object sender, RoutedEventArgs e)
    {
        var row = (ColorRow)((FrameworkElement)sender).DataContext;
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml((string)row.Value!) };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) row.Value = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
    }

    void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        var row = (FolderRow)((FrameworkElement)sender).DataContext;
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = row.Name };
        if (Directory.Exists(row.Shown)) dialog.InitialDirectory = row.Shown;
        if (dialog.ShowDialog(this) == true) row.Value = dialog.FolderName;
    }

    void OnRowButton(object sender, RoutedEventArgs e) => ((ButtonRow)((FrameworkElement)sender).DataContext).Click();

    void OnResetFolder(object sender, RoutedEventArgs e) => ((FolderRow)((FrameworkElement)sender).DataContext).Value = null;
}
