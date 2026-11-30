using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PurpleStreamPDF.Core;
using Path = System.IO.Path;

namespace PurpleStreamPDF;

/// <summary>
/// The tool palette's symbols (work in progress): the DXF files of the program's own Symbols folder, the shared folder
/// (only ever read) and the local folder, one palette section per subfolder. Click one to carry it onto the page, or drag it there.
/// </summary>
public partial class MainWindow
{
    const string SymbolDragFormat = "PurpleStreamPDF.Symbol";
    int _symbolsVersion; // a newer read of the folders wins over an older one still running
    readonly Dictionary<string, DxfDrawing> _symbols = new(StringComparer.OrdinalIgnoreCase); // by file path, for drops

    sealed record SymbolFile(string Path, DxfDrawing? Drawing, string? Error);
    sealed record SymbolSection(string Title, List<SymbolFile> Files);

    void OnRefreshSymbols(object sender, RoutedEventArgs e) => ShowSymbols();

    /// <summary>Reads the symbol folders in the background and shows them in the palette. Nothing is read while the palette is switched off.</summary>
    async void ShowSymbols()
    {
        int version = ++_symbolsVersion;
        PaletteSymbols.Children.Clear();
        _symbols.Clear();
        if (!_settings.ShowToolPalette) return;
        (string? Root, string Name, string Suffix)[] places =
        [
            (Path.Combine(AppContext.BaseDirectory, "Symbols"), "Symbols", ""),
            (_settings.SharedSymbolFolder, "Shared", " (shared)"),
            (_settings.LocalSymbolFolder ?? AppSettings.DefaultLocalSymbolFolder, "Local", " (local)"),
        ];
        // In the background: a shared drive that is offline can take many seconds to say so.
        var sections = await Task.Run(() => places.SelectMany(place => ReadSymbolFolder(place.Root, place.Name, place.Suffix)).ToList());
        if (version != _symbolsVersion) return;
        foreach (var section in sections)
        {
            var items = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            foreach (var file in section.Files) items.Children.Add(SymbolButton(file));
            PaletteSymbols.Children.Add(new Expander { Header = section.Title, IsExpanded = true, Margin = new Thickness(0, 6, 0, 0), Content = items });
        }
    }

    /// <summary>A folder's sections: its own DXFs (named <paramref name="name"/>), then one per subfolder with all the DXFs under it. A missing or unreachable folder has none.</summary>
    static List<SymbolSection> ReadSymbolFolder(string? root, string name, string suffix)
    {
        var sections = new List<SymbolSection>();
        if (root == null) return sections;
        try
        {
            if (!Directory.Exists(root)) return sections;
            if (ReadSymbols(Directory.GetFiles(root)) is { Count: > 0 } own) sections.Add(new(name, own));
            foreach (var folder in Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
                if (ReadSymbols(Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) is { Count: > 0 } files)
                    sections.Add(new(Path.GetFileName(folder) + suffix, files));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // gone or locked mid-read: show what was read
        return sections;
    }

    static List<SymbolFile> ReadSymbols(IEnumerable<string> paths) => paths
        .Where(path => path.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase)) // not "*.dxf": Windows also matches longer extensions with it
        .Order(StringComparer.OrdinalIgnoreCase)
        .Select(path =>
        {
            try
            {
                return new SymbolFile(path, DxfReader.Read(path), null);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return new SymbolFile(path, null, ex.Message);
            }
        })
        .ToList();

    /// <summary>A symbol's thumbnail and name. Click carries it onto the page; dragging drops it where it is let go.</summary>
    Button SymbolButton(SymbolFile file)
    {
        string name = Path.GetFileNameWithoutExtension(file.Path);
        FrameworkElement picture;
        if (file.Drawing is { } drawing && Thumbnail(drawing) is { } geometry)
        {
            var path = new System.Windows.Shapes.Path { Data = geometry, Stretch = Stretch.Uniform, StrokeThickness = 1 };
            path.SetResourceReference(Shape.StrokeProperty, "TextFillColorPrimaryBrush");
            picture = path;
        }
        else
            picture = new TextBlock { Style = (Style)FindResource("MenuIcon"), Text = "", FontSize = 24, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Width = 84, Margin = new Thickness(2), Padding = new Thickness(4), // two to a row in the palette
            Content = new StackPanel
            {
                Children =
                {
                    new Border { Width = 48, Height = 48, Child = picture },
                    new TextBlock { Text = name, FontSize = 11, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) },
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
        _symbols[file.Path] = symbol;
        button.Click += (_, _) => PlaceSymbol(symbol, name);
        Point? pressedAt = null;
        button.PreviewMouseLeftButtonDown += (_, e) => pressedAt = e.GetPosition(button);
        button.PreviewMouseMove += (_, e) =>
        {
            if (pressedAt is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(button) - start;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            pressedAt = null;
            DragDrop.DoDragDrop(button, new DataObject(SymbolDragFormat, file.Path), DragDropEffects.Copy);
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

    void PlaceSymbol(DxfDrawing symbol, string name)
    {
        if (!CanEditMarkups) return;
        if (!HasScale)
        {
            MessageBox.Show(this, NoScaleMessage, "Place symbol");
            return;
        }
        StartPlacing(symbol, $"Click to place {name}: R or Space turns it 90°, Esc cancels.");
    }

    /// <summary>A symbol dragged from the palette: placed where it was let go on the page, unturned. False if the drop wasn't a symbol.</summary>
    bool DropSymbol(DragEventArgs e)
    {
        if (e.Data.GetData(SymbolDragFormat) is not string symbolPath || !_symbols.TryGetValue(symbolPath, out var symbol)) return false;
        if (!CanEditMarkups || _doc?.Loaded is not { } loaded) return true;
        if (!HasScale)
        {
            MessageBox.Show(this, NoScaleMessage, "Place symbol");
            return true;
        }
        var at = e.GetPosition(MarkupLayer);
        var page = loaded.Pages[CurrentPageIndex];
        if (at.X < 0 || at.Y < 0 || at.X > page.ViewWidth || at.Y > page.ViewHeight) return true; // let go off the page
        PrepareForLineWork();
        MarkupLayer.PlaceLineWork(symbol, new ViewPoint(at.X, at.Y));
        NoticeStatus.Text = $"Placed {Path.GetFileNameWithoutExtension(symbolPath)}";
        return true;
    }
}
