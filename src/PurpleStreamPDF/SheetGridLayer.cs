using System.Windows;
using System.Windows.Media;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// The grid over the sheet, like technical graph paper, and the guide lines dragged out of the rulers (View ▸ Grid and
/// rulers). Drawn in view points over the drawing and under the markups. Only on screen: never printed or saved in the PDF.
/// Lines too close together at the zoom are left out (<see cref="SheetGrid.MinScreenGap"/>); every line is one screen pixel wide.
/// </summary>
public sealed class SheetGridLayer : FrameworkElement
{
    SheetGrid? _grid;
    double _screenUnitsPerPoint = 1;
    Guide? _draggedGuide;
    Brush _major = Brushes.Gray, _minor = Brushes.LightGray;

    static readonly Brush GuideBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x00, 0x96, 0xD6)));

    public SheetGridLayer() => IsHitTestVisible = false;

    /// <summary>The grid and guides to draw; null draws nothing.</summary>
    public SheetGrid? Grid
    {
        get => _grid;
        set { _grid = value; InvalidateVisual(); }
    }

    /// <summary>Screen units per point at the current zoom: which lines show, and how thin a pixel is.</summary>
    public double ScreenUnitsPerPoint
    {
        get => _screenUnitsPerPoint;
        set { _screenUnitsPerPoint = value; InvalidateVisual(); }
    }

    /// <summary>A guide being dragged out of a ruler, drawn dashed; null when none is.</summary>
    public Guide? DraggedGuide
    {
        get => _draggedGuide;
        set { _draggedGuide = value; InvalidateVisual(); }
    }

    /// <summary>The colours of the major and minor lines, as "#RRGGBB".</summary>
    public void SetColours(string major, string minor)
    {
        _major = Frozen(ParseBrush(major, Brushes.Gray));
        _minor = Frozen(ParseBrush(minor, Brushes.LightGray));
        InvalidateVisual();
    }

    static Brush ParseBrush(string hex, Brush fallback)
    {
        try { return (Brush)new BrushConverter().ConvertFromString(hex)!; }
        catch (FormatException) { return fallback; }
    }

    static Brush Frozen(Brush brush)
    {
        if (brush.CanFreeze && !brush.IsFrozen) brush = brush.CloneCurrentValue();
        brush.Freeze();
        return brush;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_grid is not { } grid) return;
        double pixel = 1 / _screenUnitsPerPoint;
        if (grid.Area is { } area)
        {
            var spacing = grid.Spacing;
            if (spacing.HasMinor && SheetGrid.Shows(spacing.MinorMm, _screenUnitsPerPoint)) DrawLines(dc, area, spacing.MinorMm, new Pen(_minor, pixel));
            if (SheetGrid.Shows(spacing.MajorMm, _screenUnitsPerPoint)) DrawLines(dc, area, spacing.MajorMm, new Pen(_major, pixel));
            dc.DrawRectangle(null, new Pen(_major, pixel), new Rect(area.Left, area.Top, area.Width, area.Height)); // the border
        }
        var guidePen = new Pen(GuideBrush, pixel);
        foreach (var guide in grid.Guides) DrawGuide(dc, grid, guide, guidePen);
        if (_draggedGuide is { } dragged) DrawGuide(dc, grid, dragged, new Pen(GuideBrush, pixel) { DashStyle = new DashStyle([4, 3], 0) });
    }

    static void DrawLines(DrawingContext dc, ViewRect area, double spacingMm, Pen pen)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var x in SheetGrid.Lines(area.Left, area.Right, spacingMm))
            {
                context.BeginFigure(new Point(x, area.Top), false, false);
                context.LineTo(new Point(x, area.Bottom), true, false);
            }
            foreach (var y in SheetGrid.Lines(area.Top, area.Bottom, spacingMm))
            {
                context.BeginFigure(new Point(area.Left, y), false, false);
                context.LineTo(new Point(area.Right, y), true, false);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    /// <summary>A guide runs right across the sheet, border and all.</summary>
    static void DrawGuide(DrawingContext dc, SheetGrid grid, Guide guide, Pen pen)
    {
        if (guide.Axis == GuideAxis.Vertical) dc.DrawLine(pen, new Point(guide.At, 0), new Point(guide.At, grid.Height));
        else dc.DrawLine(pen, new Point(0, guide.At), new Point(grid.Width, guide.At));
    }
}
