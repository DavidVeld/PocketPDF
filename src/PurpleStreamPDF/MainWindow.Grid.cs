using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// View ▸ Grid and rulers: a grid over the sheet like technical graph paper (SheetGridLayer), rulers in mm along the top
/// and left of the view (SheetRuler), and guide lines dragged out of the rulers. Points snap to the grid and the guides
/// (Snap to grid, in the snap settings) when nothing of the drawing or the markups is in reach. Only a view: nothing
/// of it is printed or saved in the PDF, and the guides last while the document is open.
/// </summary>
public partial class MainWindow
{
    /// <summary>A guide being dragged: the ruler it came from, and the guide as it was when picked up off its mark (null for a new one).</summary>
    (SheetRuler Ruler, Guide? Picked)? _guideDrag;

    bool GridShown => GridMenuItem.IsChecked && _doc != null;

    void SetUpGrid()
    {
        MarkupLayer.PageShown += UpdateGrid;
        Scroller.PreviewMouseMove += (_, e) =>
        {
            if (!GridShown) return;
            var at = e.GetPosition(MarkupLayer);
            (TopRuler.CursorAt, LeftRuler.CursorAt) = (at.X, at.Y);
        };
        Scroller.MouseLeave += (_, _) => TopRuler.CursorAt = LeftRuler.CursorAt = null;
        foreach (var ruler in new[] { TopRuler, LeftRuler })
        {
            ruler.MouseLeftButtonDown += OnRulerMouseDown;
            ruler.MouseMove += OnRulerMouseMove;
            ruler.MouseLeftButtonUp += OnRulerMouseUp;
            ruler.LostMouseCapture += (_, _) => EndGuideDrag(keep: _guideDrag?.Picked != null); // a guide moved off its mark stays, a new one is dropped
            ruler.MouseRightButtonUp += OnRulerRightClick;
        }
    }

    void OnGridToggled(object sender, RoutedEventArgs e) => UpdateGrid();

    void OnGridSettings(object sender, RoutedEventArgs e) => ShowSettings(SettingsWindow.GridTab);

    /// <summary>The colours from the settings, then the grid redrawn with their spacing.</summary>
    void ApplyGridStyle()
    {
        GridLayer.SetColours(_settings.Grid.MajorColor, _settings.Grid.MinorColor);
        UpdateGrid();
    }

    /// <summary>What the markup layer snaps to, from the snaps switched off in the settings.</summary>
    void ReadSnapKinds() =>
        MarkupLayer.SnapKinds = Enum.GetValues<SnapKind>().Where(kind => !_settings.SnapsOff.Contains(kind.ToString())).ToHashSet();

    /// <summary>Shows or hides the grid and rulers, and lays the grid over the page in view: on a page change, a turn, new settings or guides.</summary>
    void UpdateGrid()
    {
        bool shown = GridShown;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        TopRulerRow.Visibility = LeftRuler.Visibility = GridLayer.Visibility = visibility;
        if (!shown || double.IsNaN(MarkupLayer.Width) || double.IsNaN(MarkupLayer.Height))
        {
            GridLayer.Grid = MarkupLayer.Grid = null;
            return;
        }
        var grid = new SheetGrid(_settings.Grid.Spacing, MarkupLayer.Width, MarkupLayer.Height, [.. _doc!.GuidesOn(CurrentPageIndex)]);
        (GridLayer.Width, GridLayer.Height) = (grid.Width, grid.Height);
        GridLayer.Grid = MarkupLayer.Grid = grid;
        TopRuler.Guides = [.. grid.Guides.Where(guide => guide.Axis == GuideAxis.Vertical).Select(guide => guide.At)];
        LeftRuler.Guides = [.. grid.Guides.Where(guide => guide.Axis == GuideAxis.Horizontal).Select(guide => guide.At)];
        Dispatcher.BeginInvoke(PlaceRulers, System.Windows.Threading.DispatcherPriority.Loaded); // once the rulers have their size
    }

    /// <summary>Lines the rulers up with the sheet where it is scrolled to and zoomed.</summary>
    void PlaceRulers()
    {
        if (!GridShown || !TopRuler.IsVisible || !LeftRuler.IsVisible) return;
        double screenUnitsPerPoint = MarkupLayer.ScreenUnitsPerPoint;
        TopRuler.Place(MarkupLayer.TranslatePoint(new Point(0, 0), TopRuler).X, screenUnitsPerPoint);
        LeftRuler.Place(MarkupLayer.TranslatePoint(new Point(0, 0), LeftRuler).Y, screenUnitsPerPoint);
    }

    // ---- Guides --------------------------------------------------------------------------------

    /// <summary>The axis of the guides marked on this ruler: upright ones cross the top ruler, level ones the left.</summary>
    static GuideAxis MarkedOn(SheetRuler ruler) => ruler.IsVertical ? GuideAxis.Horizontal : GuideAxis.Vertical;

    /// <summary>
    /// A press on a guide's mark picks that guide up to move along the ruler; anywhere else on the ruler starts a new guide
    /// across it, to drag out onto the sheet: level from the top ruler, upright from the left one.
    /// </summary>
    void OnRulerMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_doc == null || sender is not SheetRuler ruler) return;
        var along = e.GetPosition(ruler);
        Guide? picked = ruler.GuideNear(ruler.IsVertical ? along.Y : along.X) is { } at ? new Guide(MarkedOn(ruler), at) : null;
        if (picked is { } guide)
        {
            _doc.GuidesOn(CurrentPageIndex).Remove(guide);
            UpdateGrid();
        }
        _guideDrag = (ruler, picked);
        ruler.CaptureMouse();
        MoveDraggedGuide(e);
        e.Handled = true;
    }

    void OnRulerMouseMove(object sender, MouseEventArgs e)
    {
        if (_guideDrag != null) MoveDraggedGuide(e);
    }

    void OnRulerMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_guideDrag is not { } drag) return;
        // A new guide counts once it is out over the sheet; one picked up off its mark stays wherever it is let go on the sheet.
        bool overView = new Rect(0, 0, Scroller.ActualWidth, Scroller.ActualHeight).Contains(e.GetPosition(Scroller));
        EndGuideDrag(keep: drag.Picked != null || overView);
        e.Handled = true;
    }

    /// <summary>The dragged guide where the mouse is, on the nearest ruler mark unless Ctrl is held.</summary>
    Guide? DraggedGuide(MouseEventArgs e)
    {
        if (_guideDrag is not { } drag) return null;
        var axis = drag.Picked?.Axis ?? (drag.Ruler.IsVertical ? GuideAxis.Vertical : GuideAxis.Horizontal);
        var at = e.GetPosition(MarkupLayer);
        double position = axis == GuideAxis.Vertical ? at.X : at.Y;
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) position = SheetGrid.RoundToRuler(position, MarkupLayer.ScreenUnitsPerPoint);
        return new Guide(axis, position);
    }

    void MoveDraggedGuide(MouseEventArgs e)
    {
        if (DraggedGuide(e) is not { } guide) return;
        bool onSheet = guide.At >= 0 && guide.At <= (guide.Axis == GuideAxis.Vertical ? MarkupLayer.Width : MarkupLayer.Height);
        GridLayer.DraggedGuide = onSheet ? guide : null;
        double mm = guide.At / SheetGrid.PointsPerMm;
        NoticeStatus.Text = onSheet
            ? $"Guide {mm:0.#} mm from the sheet's {(guide.Axis == GuideAxis.Vertical ? "left" : "top")} edge. Hold Ctrl to place it between the ruler's marks"
            : "Let go here to take the guide away";
    }

    /// <summary>Ends a guide drag, adding the guide if <paramref name="keep"/> and it is on the sheet.</summary>
    void EndGuideDrag(bool keep)
    {
        if (_guideDrag is not { } drag) return;
        _guideDrag = null;
        var guide = GridLayer.DraggedGuide;
        GridLayer.DraggedGuide = null;
        if (drag.Ruler.IsMouseCaptured) drag.Ruler.ReleaseMouseCapture();
        if (keep && guide is { } placed && _doc?.GuidesOn(CurrentPageIndex) is { } guides && !guides.Contains(placed)) guides.Add(placed);
        NoticeStatus.Text = "";
        UpdateGrid();
    }

    /// <summary>Right-click on a ruler: take away the guide whose mark is under the mouse, or all of them.</summary>
    void OnRulerRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_doc is not { } doc || sender is not SheetRuler ruler) return;
        var guides = doc.GuidesOn(CurrentPageIndex);
        var along = e.GetPosition(ruler);
        var menu = new ContextMenu { PlacementTarget = ruler };
        if (ruler.GuideNear(ruler.IsVertical ? along.Y : along.X) is { } at)
        {
            var one = new MenuItem { Header = $"_Remove this guide ({at / SheetGrid.PointsPerMm:0.#} mm)" };
            one.Click += (_, _) =>
            {
                guides.Remove(new Guide(MarkedOn(ruler), at));
                UpdateGrid();
            };
            menu.Items.Add(one);
        }
        var all = new MenuItem { Header = "_Clear all guides", IsEnabled = guides.Count > 0 };
        all.Click += (_, _) =>
        {
            guides.Clear();
            UpdateGrid();
        };
        menu.Items.Add(all);
        menu.IsOpen = true;
        e.Handled = true;
    }
}
