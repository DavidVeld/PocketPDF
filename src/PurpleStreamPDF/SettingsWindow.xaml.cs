using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// The styles the app draws with on its own (QA boxes, compare clouds, new dimensions), the work-in-progress switches, and the
/// letter shortcuts. OK writes them into the settings and the shortcut file.
/// </summary>
public partial class SettingsWindow : Window
{
    static readonly double[] LineWidths = [0.25, 0.35, 0.5, 0.7, 1, 1.5, 2, 3];
    static readonly double[] Margins = [0, 0.5, 1, 1.5, 2, 3, 5];
    static readonly double[] TextSizes = [6, 7, 8, 9, 10, 12, 14];

    readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        ShowColor(QaColor, settings.QaBox.Color);
        ShowNumbers(QaLineWidth, LineWidths, settings.QaBox.LineWidth);
        ShowNumbers(QaMargin, Margins, settings.QaBox.Margin);
        ShowColor(DiffColor, settings.DiffCloud.Color);
        ShowNumbers(DiffLineWidth, LineWidths, settings.DiffCloud.LineWidth);
        ShowChoices(DiffOutline, [AreaLineStyle.Cloud, AreaLineStyle.Dashed, AreaLineStyle.Solid], settings.DiffCloud.Outline);
        ShowColor(DimensionColor, settings.Dimension.Color);
        ShowNumbers(DimensionLineWidth, LineWidths, settings.Dimension.LineWidth);
        ShowChoices(DimensionEnding, [LineEnding.Tick, LineEnding.Arrow, LineEnding.Dot, LineEnding.None], settings.Dimension.Ending);
        ShowNumbers(DimensionTextSize, TextSizes, settings.Dimension.TextSize);
        ShowToolPalette.IsChecked = settings.ShowToolPalette;
        ShowFolders(settings.SharedSymbolFolder, settings.LocalSymbolFolder);
        _shortcutsAtStart = ShortcutFile.Load().Format();
        ShowShortcuts(ShortcutMap.Parse(_shortcutsAtStart, out _));
        OpenShortcutFile.ToolTip = ShortcutFile.FilePath;
    }

    /// <summary>One line of the shortcuts list: the command, and its letters as typed in the box.</summary>
    public sealed class ShortcutRow(string id, string name, string keys)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public string Keys { get; set; } = keys;
    }

    string _shortcutsAtStart = "";

    void ShowShortcuts(ShortcutMap map) =>
        ShortcutRows.ItemsSource = ShortcutMap.Commands.Select(command => new ShortcutRow(command.Id, command.Name, string.Join(", ", map.KeysOf(command.Id)))).ToList();

    void OnDefaultShortcuts(object sender, RoutedEventArgs e) => ShowShortcuts(ShortcutMap.Defaults());

    void OnOpenShortcutFile(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo(ShortcutFile.FilePath) { UseShellExecute = true }); // the window picks up the changes when it is back in front

    /// <summary>The shortcuts as typed in the list, or null after saying what is wrong with them.</summary>
    ShortcutMap? EditedShortcuts()
    {
        var map = ShortcutMap.Defaults();
        foreach (var row in (List<ShortcutRow>)ShortcutRows.ItemsSource)
        {
            if (ShortcutMap.ParseKeys(row.Keys) is not { } keys)
            {
                Tabs.SelectedItem = ShortcutsTab;
                MessageBox.Show(this, $"{row.Name}: use the letters A to Z only, at most three for one shortcut, with a comma between two shortcuts.", "Shortcuts");
                return null;
            }
            map.Set(row.Id, keys);
        }
        if (map.Problem() is { } problem)
        {
            Tabs.SelectedItem = ShortcutsTab;
            MessageBox.Show(this, problem, "Shortcuts");
            return null;
        }
        return map;
    }

    string? _sharedFolder, _localFolder;

    void ShowFolders(string? shared, string? local)
    {
        (_sharedFolder, _localFolder) = (shared, local);
        SharedFolderText.Text = shared ?? "None";
        SharedFolderText.ToolTip = shared;
        LocalFolderText.Text = local ?? AppSettings.DefaultLocalSymbolFolder;
        LocalFolderText.ToolTip = LocalFolderText.Text;
    }

    string? PickFolder(string title, string? current)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (current != null && Directory.Exists(current)) dialog.InitialDirectory = current;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    void OnBrowseSharedFolder(object sender, RoutedEventArgs e)
    {
        if (PickFolder("Shared symbol folder (read only)", _sharedFolder) is { } folder) ShowFolders(folder, _localFolder);
    }

    void OnClearSharedFolder(object sender, RoutedEventArgs e) => ShowFolders(null, _localFolder);

    void OnBrowseLocalFolder(object sender, RoutedEventArgs e)
    {
        if (PickFolder("Local symbol folder", _localFolder ?? AppSettings.DefaultLocalSymbolFolder) is { } folder) ShowFolders(_sharedFolder, folder);
    }

    void OnDefaultLocalFolder(object sender, RoutedEventArgs e) => ShowFolders(_sharedFolder, null);

    void OnOk(object sender, RoutedEventArgs e)
    {
        if (EditedShortcuts() is not { } shortcuts) return;
        if (shortcuts.Format() != _shortcutsAtStart) ShortcutFile.Save(shortcuts); // untouched, a file edited by hand meanwhile stays as it is
        _settings.QaBox = new() { Color = (string)QaColor.Tag, LineWidth = Number(QaLineWidth), Margin = Number(QaMargin) };
        _settings.DiffCloud = new() { Color = (string)DiffColor.Tag, LineWidth = Number(DiffLineWidth), Outline = (AreaLineStyle)DiffOutline.SelectedItem };
        // The dimension style is changed in place: the markup layer holds this object.
        _settings.Dimension.Color = (string)DimensionColor.Tag;
        _settings.Dimension.LineWidth = Number(DimensionLineWidth);
        _settings.Dimension.Ending = (LineEnding)DimensionEnding.SelectedItem;
        _settings.Dimension.TextSize = Number(DimensionTextSize);
        _settings.ShowToolPalette = ShowToolPalette.IsChecked == true;
        (_settings.SharedSymbolFolder, _settings.LocalSymbolFolder) = (_sharedFolder, _localFolder);
        DialogResult = true;
    }

    void OnPickColor(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml((string)button.Tag) };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) ShowColor(button, $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}");
    }

    /// <summary>A swatch and the colour's code on the button; the code is kept in its Tag.</summary>
    static void ShowColor(Button button, string hex)
    {
        button.Tag = hex;
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                new Border { Width = 28, Height = 14, Margin = new Thickness(0, 0, 8, 0), Background = (Brush)new BrushConverter().ConvertFromString(hex)!, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) },
                new TextBlock { Text = hex, VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    /// <summary>Sizes in points to pick from, the current one among them even if it isn't a usual size.</summary>
    static void ShowNumbers(ComboBox box, double[] values, double current)
    {
        foreach (double value in values.Append(current).Distinct().Order())
            box.Items.Add(new ComboBoxItem { Content = $"{value:0.##} pt", Tag = value });
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().First(item => (double)item.Tag == current);
    }

    static double Number(ComboBox box) => (double)((ComboBoxItem)box.SelectedItem).Tag;

    static void ShowChoices<T>(ComboBox box, T[] choices, T current) where T : struct, Enum
    {
        box.ItemsSource = choices.Contains(current) ? choices : [.. choices, current];
        box.SelectedItem = current;
    }
}
