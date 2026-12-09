using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PurpleStreamPDF.Core;
using Path = System.IO.Path;

namespace PurpleStreamPDF;

/// <summary>
/// The tool palette's symbols: the DXF and .script files (SymbolScript) of the program's own Symbols folder, the shared folder
/// (only ever read) and the local folder, one palette section per subfolder; a folder inside that is one tile with a menu
/// of its symbols. Click one to carry it onto the page, or drag it there.
/// </summary>
public partial class MainWindow
{
    const string SymbolDragFormat = "PurpleStreamPDF.Symbol";
    const string SymbolColor = "#000000"; // symbols and steel sections are drawn in black, whatever colour is picked
    /// <summary>Every folder tile read (Steel\UB), shown or not, for Settings ▸ Tool palette to list.</summary>
    List<string> _symbolGroups = [];
    int _symbolsVersion; // a newer read of the folders wins over an older one still running
    readonly Dictionary<string, SymbolFile> _symbols = new(StringComparer.OrdinalIgnoreCase); // by DragKey, for drops
    readonly Dictionary<string, string> _symbolLengthKeys = new(StringComparer.OrdinalIgnoreCase); // a script's tile, by its path, for its length in the settings

    sealed record SymbolFile(string Path, string Name, DxfDrawing? Drawing, string? Error)
    {
        public string DragKey => $"{Path}|{Name}"; // a script draws many symbols from one file
    }
    sealed record SymbolGroup(string Name, List<SymbolFile> Files);
    sealed record SymbolSection(string Title, List<SymbolFile> Files, List<SymbolGroup> Groups);

    void OnRefreshSymbols(object sender, RoutedEventArgs e) => ShowSymbols();

    /// <summary>Reads the symbol folders in the background and shows them in the palette.</summary>
    async void ShowSymbols()
    {
        int version = ++_symbolsVersion;
        PaletteSymbols.Children.Clear();
        _symbols.Clear();
        _symbolLengthKeys.Clear();
        // In the background: a shared drive that is offline can take many seconds to say so.
        var places = SymbolPlaces();
        var sections = await Task.Run(() => places.SelectMany(place => ReadSymbolFolder(place.Root, place.Name, place.Suffix)).ToList());
        if (version != _symbolsVersion) return;
        _symbolGroups = [.. sections.SelectMany(section => section.Groups.Select(group => GroupKey(section.Title, group)))];
        var hidden = _settings.HiddenSymbolGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var section in sections)
        {
            var shown = section.Groups.Where(group => !hidden.Contains(GroupKey(section.Title, group))).ToList();
            if (shown.Count == 0 && section.Files.Count == 0) continue; // every tile in it switched off in Settings
            var items = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var group in shown) items.Children.Add(SymbolGroupTile(section.Title, group));
            foreach (var file in section.Files)
            {
                if (file.Drawing is { Length: not null } or { Depth: not null }) _symbolLengthKeys[file.Path] = $@"{section.Title}\{file.Name}"; // a target's size, typed while placing
                items.Children.Add(SymbolButton(file));
            }
            PaletteSymbols.Children.Add(new Expander { Header = section.Title, IsExpanded = true, Margin = new Thickness(0, 6, 0, 0), Content = items });
        }
    }

    /// <summary>The program's own symbol folder, the shared one and the local one, with the names their palette sections get.</summary>
    (string? Root, string Name, string Suffix)[] SymbolPlaces() =>
    [
        (Path.Combine(AppContext.BaseDirectory, "Symbols"), "Symbols", ""),
        (_settings.SharedSymbolFolder, "Shared", " (shared)"),
        (_settings.LocalSymbolFolder ?? AppSettings.DefaultLocalSymbolFolder, "Local", " (local)"),
    ];

    /// <summary>
    /// A folder's sections: its own DXFs (named <paramref name="name"/>), then one per subfolder with its DXFs, and a group
    /// (one tile) per folder inside that with all the DXFs under it. A missing or unreachable folder has none.
    /// </summary>
    static List<SymbolSection> ReadSymbolFolder(string? root, string name, string suffix)
    {
        var sections = new List<SymbolSection>();
        if (root == null) return sections;
        try
        {
            if (!Directory.Exists(root)) return sections;
            if (ReadSymbols(Directory.GetFiles(root)) is { Count: > 0 } own) sections.Add(new(name, own, []));
            foreach (var folder in Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
            {
                var groups = Directory.GetDirectories(folder).Order(StringComparer.OrdinalIgnoreCase)
                    .Select(inner => new SymbolGroup(Path.GetFileName(inner), ReadSymbols(Directory.GetFiles(inner, "*", SearchOption.AllDirectories))))
                    .Where(group => group.Files.Count > 0).ToList();
                var files = ReadSymbols(Directory.GetFiles(folder));
                if (files.Count > 0 || groups.Count > 0) sections.Add(new(Path.GetFileName(folder) + suffix, files, groups));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // gone or locked mid-read: show what was read
        return sections;
    }

    static List<SymbolFile> ReadSymbols(IEnumerable<string> paths) => paths
        .Where(path => path.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) || IsScript(path)) // not "*.dxf": Windows also matches longer extensions with it
        .Order(StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, System.Globalization.CompareOptions.NumericOrdering | System.Globalization.CompareOptions.IgnoreCase)) // 457x191x67 before 457x191x106
        .SelectMany<string, SymbolFile>(path =>
        {
            try
            {
                return IsScript(path) ? SymbolScript.Read(path).Select(symbol => new SymbolFile(path, symbol.Name, symbol.Drawing, null))
                    : [new SymbolFile(path, Path.GetFileNameWithoutExtension(path), DxfReader.Read(path), null)];
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return [new SymbolFile(path, Path.GetFileNameWithoutExtension(path), null, ex.Message)];
            }
        })
        .ToList();

    /// <summary>A folder tile's name in the settings, "section\folder": not the path, as the program's folder moves with every version.</summary>
    static string GroupKey(string section, SymbolGroup group) => $@"{section}\{group.Name}";

    void OnToolPaletteSettings(object sender, RoutedEventArgs e) => ShowSettings(SettingsWindow.ToolPaletteTab);

    static bool IsScript(string path) => path.EndsWith(".script", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A folder of symbols as one row, like any other: the picked symbol, with a small button at the row's right end
    /// that lists them all. Picking one carries it onto the page and makes it the tile's symbol, remembered for next time,
    /// so a click on the tile places it again. A length (bolts) or depth (an opaque break line) is typed in the status bar while placing.
    /// </summary>
    FrameworkElement SymbolGroupTile(string section, SymbolGroup group)
    {
        string key = GroupKey(section, group);
        var tile = new Grid();
        var menu = new ContextMenu();
        var more = new Button
        {
            Content = new TextBlock { Style = (Style)FindResource("MenuIcon"), Text = "", FontSize = 9 }, // chevron down
            Width = 18, Height = 18, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), // on the row's right end
            ToolTip = $"Pick another {group.Name}", ContextMenu = menu,
        };
        more.Click += (_, _) => (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (more, PlacementMode.Bottom, true);
        void Show(SymbolFile file)
        {
            tile.Children.Clear();
            var row = SymbolButton(file);
            row.Padding = new Thickness(4, 4, 28, 4); // the name stops short of the menu button
            tile.Children.Add(row);
            tile.Children.Add(more);
            foreach (MenuItem item in menu.Items) item.IsChecked = ReferenceEquals(item.Tag, file);
        }
        foreach (var file in group.Files)
        {
            string name = file.Name;
            var item = new MenuItem { Header = name, Tag = file };
            item.Click += (_, _) =>
            {
                Show(file);
                _settings.SymbolPicks[key] = name;
                _settings.Save();
                if (file.Drawing != null) PlaceSymbol(file);
            };
            menu.Items.Add(item);
        }
        Show(group.Files.FirstOrDefault(file => file.Name == _settings.SymbolPicks.GetValueOrDefault(key)) ?? group.Files[0]);
        if (group.Files.Any(file => file.Drawing is { Length: not null } or { Depth: not null }))
            foreach (var file in group.Files) _symbolLengthKeys[file.Path] = key; // its sizes are typed in the status bar while placing (ShowSymbolSize)
        return tile;
    }

    /// <summary>The symbol as it is placed: a script's symbol with a length or depth redrawn at the ones set under its tile. Null if the script can't be read now.</summary>
    DxfDrawing? AtSize(SymbolFile file, DxfDrawing drawing)
    {
        if (!_symbolLengthKeys.TryGetValue(file.Path, out var key)) return drawing;
        double? length = drawing.Length is { } l ? _settings.SymbolLengths.GetValueOrDefault(key, l) : null;
        double? depth = drawing.Depth is { } d ? _settings.SymbolDepths.GetValueOrDefault(key, d) : null;
        if (length == drawing.Length && depth == drawing.Depth) return drawing;
        try
        {
            return SymbolScript.Read(file.Path, length, depth).Single(symbol => symbol.Name == file.Name).Drawing;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            MessageBox.Show(this, $"{Path.GetFileName(file.Path)} can't be read: {ex.Message}", "Symbol");
            return null;
        }
    }

    /// <summary>A symbol's thumbnail and name. Click carries it onto the page; dragging drops it where it is let go.</summary>
    Button SymbolButton(SymbolFile file)
    {
        string name = file.Name;
        FrameworkElement picture;
        if (file.Drawing is { } drawing && Thumbnail(drawing) is { } geometry)
        {
            var path = new System.Windows.Shapes.Path { Data = geometry, Stretch = Stretch.Uniform, StrokeThickness = 1 };
            path.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
            picture = path;
        }
        else
            picture = new TextBlock { Style = (Style)FindResource("MenuIcon"), Text = "", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(4), // one full-width row (the theme left-aligns buttons)
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new Border { Width = 28, Height = 28, Margin = new Thickness(0, 0, 8, 0), Child = picture },
                    new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            },
            ToolTip = file.Drawing == null ? $"{name} can't be read: {file.Error}\n{file.Path}"
                : $"{name}: click to carry it onto the page (R or Space turns it), or drag it onto the page.\n{file.Path}",
        };
        if (file.Drawing is not { } symbol)
        {
            button.Click += (_, _) => MessageBox.Show(this, $"{Path.GetFileName(file.Path)} can't be read: {file.Error}", "Symbol");
            return button;
        }
        _symbols[file.DragKey] = file;
        button.Click += (_, _) => PlaceSymbol(file);
        Point? pressedAt = null;
        button.PreviewMouseLeftButtonDown += (_, e) => pressedAt = e.GetPosition(button);
        button.PreviewMouseMove += (_, e) =>
        {
            if (pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(button) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressedAt = null;
            DragDrop.DoDragDrop(button, new DataObject(SymbolDragFormat, file.DragKey), DragDropEffects.Copy);
        };
        return button;
    }

    /// <summary>The symbol's line work for a thumbnail, y turned to run down; null if it has none.</summary>
    static Geometry? Thumbnail(DxfDrawing drawing)
    {
        static Point OnScreen(DxfPoint point) => new(point.X, -point.Y);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var polyline in drawing.Polylines)
            {
                context.BeginFigure(OnScreen(polyline.Points[0]), false, polyline.Closed);
                context.PolyLineTo(polyline.Points.Skip(1).Select(OnScreen).ToList(), true, false);
            }
            foreach (var circle in drawing.Circles)
            {
                var (center, radius) = (OnScreen(circle.Center), circle.Radius);
                context.BeginFigure(new(center.X + radius, center.Y), false, true);
                context.ArcTo(new(center.X - radius, center.Y), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                context.ArcTo(new(center.X + radius, center.Y), new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
            }
        }
        geometry.Freeze();
        return geometry.Bounds.IsEmpty ? null : geometry;
    }

    void PlaceSymbol(SymbolFile file)
    {
        if (!CanEditMarkups || file.Drawing is not { } drawn || AtSize(file, drawn) is not { } symbol) return;
        string name = file.Name;
        if (!HasScale && !symbol.Paper)
        {
            MessageBox.Show(this, NoScaleMessage, "Place symbol");
            return;
        }
        StartPlacing(DxfPlacement.AsSymbol(symbol), $"Click to place {name}: R or Space turns it 90°, Esc cancels.", SymbolColor);
        ShowSymbolSize(file, drawn);
    }

    /// <summary>The symbol being placed, while its length or depth can be typed in the status bar. Null otherwise.</summary>
    SymbolFile? _sizingSymbol;

    /// <summary>A symbol with a length or depth: boxes for them in the status bar while it follows the cursor, with the sizes last used.</summary>
    void ShowSymbolSize(SymbolFile file, DxfDrawing drawing)
    {
        if (!_symbolLengthKeys.TryGetValue(file.Path, out var key) || (drawing.Length, drawing.Depth) is (null, null)) return;
        _sizingSymbol = file;
        CadInputBar.Visibility = Visibility.Visible;
        CadChainOptions.Visibility = CadFilletOptions.Visibility = Visibility.Collapsed;
        CadCircleSizeKind.Visibility = Visibility.Collapsed;
        CadInputLabel.Visibility = Visibility.Visible;
        CadInputLabel.Text = drawing.Length != null ? Capitalized(drawing.LengthName ?? "length") : "Depth";
        CadPickFirst.Visibility = Visibility.Visible;
        CadInputFirst.Text = FormatMm(drawing.Length is { } length ? _settings.SymbolLengths.GetValueOrDefault(key, length) : _settings.SymbolDepths.GetValueOrDefault(key, drawing.Depth!.Value));
        bool both = drawing is { Length: not null, Depth: not null };
        CadInputSecondLabel.Visibility = CadInputSecond.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        CadInputSecondLabel.Text = "Depth";
        CadInputSecond.Text = both ? FormatMm(_settings.SymbolDepths.GetValueOrDefault(key, drawing.Depth!.Value)) : "";
        CadInputFirst.Tag = CadInputSecond.Tag = true; // shown, not typed: the first key typed replaces it
        _symbolSizeApplied = SymbolSizeTyped;
        MeasureStatus.Text = both
            ? "Type a size, then Enter or Space for the depth, then again (or move the mouse a second): the symbol is redrawn at them. Then Space or R turns it"
            : "Type a size, then Enter, Space or move the mouse a second: the symbol is redrawn at it. Then Space or R turns it";
    }

    static string Capitalized(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    /// <summary>The symbol size boxes as they read now, and as the symbol under the cursor was last drawn at.</summary>
    string SymbolSizeTyped => $"{CadInputFirst.Text}|{CadInputSecond.Text}";
    string? _symbolSizeApplied;

    /// <summary>The sizes typed for the symbol being placed: kept for next time, and the symbol under the cursor redrawn at them. False if one isn't a size.</summary>
    bool ApplySymbolSize()
    {
        if (_sizingSymbol is not { Drawing: { } drawing } file || !_symbolLengthKeys.TryGetValue(file.Path, out var key)) return false;
        double? first = DrawingScale.ParseLengthMm(CadInputFirst.Text), second = DrawingScale.ParseLengthMm(CadInputSecond.Text);
        bool both = drawing is { Length: not null, Depth: not null };
        if (first is not > 0 || (both && second is not > 0)) return false;
        if (drawing.Length != null) _settings.SymbolLengths[key] = first.Value;
        else _settings.SymbolDepths[key] = first.Value;
        if (both) _settings.SymbolDepths[key] = second!.Value;
        _settings.Save();
        if (AtSize(file, drawing) is { } symbol) MarkupLayer.ReplacePlacing(DxfPlacement.AsSymbol(symbol));
        _symbolSizeApplied = SymbolSizeTyped;
        return true;
    }

    /// <summary>A symbol dragged from the palette: placed where it was let go on the page, unturned. False if the drop wasn't a symbol.</summary>
    bool DropSymbol(DragEventArgs e)
    {
        if (e.Data.GetData(SymbolDragFormat) is not string key || !_symbols.TryGetValue(key, out var file) || file.Drawing is not { } drawn) return false;
        if (!CanEditMarkups || _doc?.Loaded is not { } loaded || AtSize(file, drawn) is not { } symbol) return true;
        if (!HasScale && !symbol.Paper)
        {
            MessageBox.Show(this, NoScaleMessage, "Place symbol");
            return true;
        }
        var at = e.GetPosition(MarkupLayer);
        var page = loaded.Pages[CurrentPageIndex];
        if (at.X < 0 || at.Y < 0 || at.X > page.ViewWidth || at.Y > page.ViewHeight) return true; // let go off the page
        PrepareForLineWork();
        MarkupLayer.PlaceLineWork(DxfPlacement.AsSymbol(symbol), new ViewPoint(at.X, at.Y), SymbolColor);
        NoticeStatus.Text = $"Placed {file.Name}";
        return true;
    }
}
