using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>The letter shortcuts' text file, next to the settings.</summary>
static class ShortcutFile
{
    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PurpleStreamPDF", "shortcuts.txt");

    /// <summary>The shortcuts in the file, written out first if it is missing or lacks commands new in this version.</summary>
    public static ShortcutMap Load()
    {
        var map = ShortcutMap.Defaults();
        bool complete = false;
        try
        {
            if (File.Exists(FilePath)) map = ShortcutMap.Parse(File.ReadAllText(FilePath), out complete);
        }
        catch (IOException) { } // unreadable just now: the keys out of the box
        if (!complete) Save(map);
        return map;
    }

    public static void Save(ShortcutMap map)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, map.Format());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // the shortcuts still work; the file catches up next time
    }

    public static DateTime Written => File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : default;
}

/// <summary>
/// Letter shortcuts typed one after the other (MV move, CO copy), from <see cref="ShortcutFile"/>, and a double press of Alt that
/// shows every shortcut on its button.
/// </summary>
public partial class MainWindow
{
    ShortcutMap _shortcuts = ShortcutMap.Defaults();
    KeySequenceReader _keyReader = new(ShortcutMap.Defaults());
    DateTime _shortcutsWritten;
    readonly DispatcherTimer _keyPause = new() { Interval = KeySequenceReader.Pause };
    Dictionary<string, (Action Run, FrameworkElement? On)>? _shortcutCommands;
    DateTime _lastAltDown;
    bool _swallowAltUp;
    ShortcutOverlay? _shortcutOverlay;

    /// <summary>What each shortcut does, and the button it is shown on. Every <see cref="ShortcutMap.Commands"/> id is here.</summary>
    Dictionary<string, (Action Run, FrameworkElement? On)> ShortcutCommands
    {
        get
        {
            if (_shortcutCommands != null) return _shortcutCommands;
            (Action, FrameworkElement?) Pick(RadioButton tool) => (() => { if (tool.IsEnabled) tool.IsChecked = true; }, tool);
            (Action, FrameworkElement?) Press(Button button, string? whenOff = null) => (() =>
            {
                if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                else if (whenOff != null) NoticeStatus.Text = whenOff;
            }, button);
            const string selectFirst = "Select the markups first, with the Select tool";
            const string selectTwo = "Select two or more markups first, with the Select tool";
            const string selectThree = "Select three or more markups first, with the Select tool";
            _shortcutCommands = new()
            {
                ["Select"] = Pick(SelectTool),
                ["SelectText"] = Pick(SelectTextTool),
                ["CreateSimilar"] = (CreateSimilar, CreateSimilarMenuItem),
                ["MatchProperties"] = Press(MatchPropertiesButton, "Select one markup first, with the Select tool: the one whose style to copy"),
                ["Move"] = Press(MoveButton),
                ["Copy"] = Press(CopyButton),
                ["Rotate"] = Press(RotateButton),
                ["Mirror"] = Press(MirrorButton),
                ["MirrorPick"] = Press(MirrorPickButton),
                ["ToFront"] = Press(ToFrontButton, selectFirst),
                ["Up"] = Press(UpButton, selectFirst),
                ["Down"] = Press(DownButton, selectFirst),
                ["ToBack"] = Press(ToBackButton, selectFirst),
                ["AlignLeft"] = Press(AlignToLeftButton, selectTwo),
                ["AlignCentre"] = Press(AlignToCentreButton, selectTwo),
                ["AlignRight"] = Press(AlignToRightButton, selectTwo),
                ["AlignTop"] = Press(AlignToTopButton, selectTwo),
                ["AlignMiddle"] = Press(AlignToMiddleButton, selectTwo),
                ["AlignBottom"] = Press(AlignToBottomButton, selectTwo),
                ["SpreadAcross"] = Press(SpreadAcrossButton, selectThree),
                ["SpreadDown"] = Press(SpreadDownButton, selectThree),
                ["AlignWidths"] = Press(AlignWidthsButton, "Select two or more text boxes first, with the Select tool"),
                ["RemoveLeader"] = Press(RemoveLeaderButton, "Select text with a leader first, with the Select tool"),
                ["Text"] = Pick(TextTool),
                ["Callout"] = Pick(CalloutTool),
                ["Tag"] = Pick(TagTool),
                ["Cloud"] = Pick(CloudTool),
                ["Pen"] = Pick(PenTool),
                ["Highlight"] = Pick(HighlightTool),
                ["Line"] = Pick(LineTool),
                ["Rectangle"] = Pick(RectangleTool),
                ["Mask"] = Pick(MaskTool),
                ["Measure"] = Pick(MeasureTool),
                ["Calibrate"] = Press(CalibrateButton),
                ["RescaleDashes"] = Press(RescaleDashesButton),
                ["CadLine"] = Pick(CadLineTool),
                ["CadRectangle"] = Pick(CadRectangleTool),
                ["CadCircle"] = Pick(CadCircleTool),
                ["CadOffset"] = Pick(CadOffsetTool),
                ["CadTrim"] = Pick(CadTrimTool),
                ["CadFillet"] = Pick(CadFilletTool),
                ["CadHatch"] = Pick(CadHatchTool),
                ["CadDimension"] = Pick(CadDimensionTool),
                ["CadJoin"] = Press(CadJoinButton),
                ["CadExplode"] = Press(CadExplodeButton),
                ["Search"] = (ToggleSearch, null),
                ["Layers"] = (() =>
                {
                    LayersMenuItem.IsChecked = !LayersMenuItem.IsChecked;
                    OnLayersToggled(LayersMenuItem, new RoutedEventArgs());
                }, LayersMenuItem),
                ["Fit"] = (FitPage, FitButton),
                ["Properties"] = (ShowMarkupProperties, null),
                ["Delete"] = (DeleteSelection, null),
                ["SelectAll"] = (SelectAll, null),
                ["Snap"] = (() =>
                {
                    SnapToggle.IsChecked = SnapToggle.IsChecked != true;
                    OnSnapToggled(SnapToggle, new RoutedEventArgs());
                }, SnapToggle),
                ["LineWeights"] = (() =>
                {
                    LineWeightsMenuItem.IsChecked = !LineWeightsMenuItem.IsChecked;
                    OnLineWeightsToggled(LineWeightsMenuItem, new RoutedEventArgs());
                }, LineWeightsToggle),
                ["Grid"] = (() =>
                {
                    GridMenuItem.IsChecked = !GridMenuItem.IsChecked;
                    UpdateGrid();
                }, GridToggle), // its tag is the menu item, which shows the letters too
            };
            Debug.Assert(ShortcutMap.Commands.All(command => _shortcutCommands.ContainsKey(command.Id)), "a shortcut command with nothing to run");
            return _shortcutCommands;
        }
    }

    /// <summary>At start, and whenever the file may have changed (back from Settings, or from editing it by hand).</summary>
    void LoadShortcuts()
    {
        _shortcuts = ShortcutFile.Load();
        _shortcutsWritten = ShortcutFile.Written;
        _keyReader = new(_shortcuts);
        ShowShortcutsInMenus(MainMenu.Items);
    }

    void ReloadShortcutsIfChanged()
    {
        if (ShortcutFile.Written != _shortcutsWritten) LoadShortcuts();
    }

    /// <summary>Each menu item of a command (its tag the button's name or tag) shows the command's letters.</summary>
    void ShowShortcutsInMenus(ItemCollection items)
    {
        foreach (var item in items.OfType<MenuItem>())
        {
            ShowShortcutsInMenus(item.Items);
            if (item.Tag is not string tag) continue;
            var id = ShortcutCommands.FirstOrDefault(pair => pair.Value.On is { } on && (on.Name == tag || on.Tag as string == tag)).Key;
            if (id != null) item.InputGestureText = string.Join(", ", _shortcuts.KeysOf(id));
        }
    }

    /// <summary>A letter typed with nothing held, outside any text box: true if it is part of a shortcut.</summary>
    bool TypeShortcutLetter(Key key)
    {
        var (consumed, run) = _keyReader.Type((char)('A' + (key - Key.A)), DateTime.UtcNow);
        _keyPause.Stop();
        if (run != null) RunShortcut(run);
        else if (consumed) _keyPause.Start();
        return consumed;
    }

    void OnShortcutPause(object? sender, EventArgs e)
    {
        _keyPause.Stop();
        if (_keyReader.Paused() is { } id) RunShortcut(id);
    }

    void RunShortcut(string id)
    {
        HideShortcutOverlay();
        if (_doc != null && ShortcutCommands.TryGetValue(id, out var command)) command.Run();
    }

    /// <summary>
    /// Alt pressed twice quickly shows the shortcuts on the buttons (again hides them). The second Alt's release is kept from
    /// the menu, so the menu bar doesn't take the keys. True if the key was this.
    /// </summary>
    bool HandleAltKey(KeyEventArgs e)
    {
        bool alt = e.Key == Key.System && e.SystemKey is Key.LeftAlt or Key.RightAlt;
        if (!alt)
        {
            _lastAltDown = default;
            if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl)) HideShortcutOverlay();
            return false;
        }
        if (e.IsRepeat) return true;
        var now = DateTime.UtcNow;
        if (now - _lastAltDown < TimeSpan.FromMilliseconds(500))
        {
            _lastAltDown = default;
            _swallowAltUp = true;
            if (_shortcutOverlay == null) ShowShortcutOverlay();
            else HideShortcutOverlay();
            e.Handled = true;
            return true;
        }
        _lastAltDown = now;
        return false; // a single Alt still opens the menu's letters
    }

    bool HandleAltKeyUp(KeyEventArgs e)
    {
        if (!_swallowAltUp || e.Key != Key.System || e.SystemKey is not (Key.LeftAlt or Key.RightAlt)) return false;
        _swallowAltUp = false;
        e.Handled = true;
        Focus(); // out of the menu, if the first Alt put the keys there
        return true;
    }

    void ShowShortcutOverlay()
    {
        if (Content is not UIElement root || AdornerLayer.GetAdornerLayer(root) is not { } layer) return;
        var shown = ShortcutMap.Commands.Select(command => (command, keys: string.Join(" ", _shortcuts.KeysOf(command.Id)), ShortcutCommands[command.Id].On))
            .Where(entry => entry.keys.Length > 0).ToList();
        _shortcutOverlay = new ShortcutOverlay(root,
            [.. shown.Where(entry => entry.On is { IsVisible: true }).Select(entry => (entry.On!, entry.keys))],
            [.. shown.Where(entry => entry.On is not { IsVisible: true }).Select(entry => (entry.keys, entry.command.Name))]) { IsHitTestVisible = false };
        layer.Add(_shortcutOverlay);
    }

    void HideShortcutOverlay()
    {
        if (_shortcutOverlay == null) return;
        AdornerLayer.GetAdornerLayer(_shortcutOverlay.AdornedElement)?.Remove(_shortcutOverlay);
        _shortcutOverlay = null;
    }
}

/// <summary>Every shortcut on its button, as a small yellow tag, and those without a button in a list at the bottom left.</summary>
sealed class ShortcutOverlay(UIElement root, List<(FrameworkElement On, string Keys)> onButtons, List<(string Keys, string Name)> others) : Adorner(root)
{
    static readonly Brush TagFill = new SolidColorBrush(Color.FromRgb(0xFF, 0xE8, 0x7A));
    static readonly Pen TagEdge = new(new SolidColorBrush(Color.FromRgb(0x80, 0x60, 0x00)), 1);
    static readonly Brush ListFill = new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xF6, 0xC8));
    static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    protected override void OnRender(DrawingContext drawing)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string text, Typeface face, double size) =>
            new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, Brushes.Black, dpi);
        foreach (var (on, keys) in onButtons)
        {
            var text = Text(keys, Bold, 11);
            var corner = on.TranslatePoint(new Point(on.ActualWidth / 2, on.ActualHeight), AdornedElement);
            var box = new Rect(corner.X - text.Width / 2 - 3, corner.Y - text.Height - 1, text.Width + 6, text.Height + 2);
            drawing.DrawRoundedRectangle(TagFill, TagEdge, box, 3, 3);
            drawing.DrawText(text, new Point(box.X + 3, box.Y + 1));
        }
        if (others.Count == 0) return;
        var lines = others.Select(other => (Keys: Text(other.Keys, Bold, 12), Name: Text(other.Name, Regular, 12))).ToList();
        double keysWidth = lines.Max(line => line.Keys.Width), lineHeight = lines.Max(line => line.Keys.Height) + 2;
        var list = new Rect(16, RenderSize.Height - 48 - lines.Count * lineHeight - 12, keysWidth + 16 + lines.Max(line => line.Name.Width) + 20, lines.Count * lineHeight + 12);
        drawing.DrawRoundedRectangle(ListFill, TagEdge, list, 4, 4);
        for (int i = 0; i < lines.Count; i++)
        {
            drawing.DrawText(lines[i].Keys, new Point(list.X + 10, list.Y + 6 + i * lineHeight));
            drawing.DrawText(lines[i].Name, new Point(list.X + 10 + keysWidth + 16, list.Y + 6 + i * lineHeight));
        }
    }
}
