using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// A ruler along the top (<see cref="IsVertical"/> false) or left of the view, in mm on paper from the sheet's top-left
/// corner, kept in step with the scroll and zoom by the window. It marks where the cursor is, and the guides that cross
/// it: the top ruler the upright guides, the left ruler the level ones. Dragging out of it makes a guide (MainWindow.Grid.cs).
/// </summary>
public sealed class SheetRuler : FrameworkElement
{
    public const double Thickness = 22;
    /// <summary>How near, in screen units, a press on the ruler must be to a guide's mark to pick the guide up.</summary>
    public const double GuideReach = 5;

    double _origin, _screenUnitsPerPoint = 1;
    double? _cursor;
    IReadOnlyList<double> _guides = [];

    /// <summary>False for the top ruler, measuring across; true for the left one, measuring down.</summary>
    public bool IsVertical { get; init; }

    /// <summary>Lines the ruler up with the sheet: where the sheet's edge (0 mm) is along the ruler, in its own units, and the zoom.</summary>
    public void Place(double origin, double screenUnitsPerPoint)
    {
        if (origin == _origin && screenUnitsPerPoint == _screenUnitsPerPoint) return;
        (_origin, _screenUnitsPerPoint) = (origin, screenUnitsPerPoint);
        InvalidateVisual();
    }

    /// <summary>Where the cursor is on the sheet along the ruler, in view points; null when it is off the view.</summary>
    public double? CursorAt
    {
        get => _cursor;
        set
        {
            if (value == _cursor) return;
            _cursor = value;
            InvalidateVisual();
        }
    }

    /// <summary>The guides across the ruler, in view points along it.</summary>
    public IReadOnlyList<double> Guides
    {
        get => _guides;
        set { _guides = value; InvalidateVisual(); }
    }

    /// <summary>The view point along the sheet at this distance along the ruler, in its own units.</summary>
    public double PointAt(double along) => (along - _origin) / _screenUnitsPerPoint;

    double ScreenAt(double point) => _origin + point * _screenUnitsPerPoint;

    /// <summary>The guide whose mark is within <see cref="GuideReach"/> of this distance along the ruler, or null.</summary>
    public double? GuideNear(double along) =>
        _guides.Where(guide => Math.Abs(ScreenAt(guide) - along) <= GuideReach).Cast<double?>().MinBy(guide => Math.Abs(ScreenAt(guide!.Value) - along));

    static readonly Brush GuideBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x00, 0x96, 0xD6)));
    static readonly Brush CursorBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)));

    static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    Brush Themed(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    protected override void OnRender(DrawingContext dc)
    {
        double length = IsVertical ? ActualHeight : ActualWidth, depth = IsVertical ? ActualWidth : ActualHeight;
        var background = Themed("SolidBackgroundFillColorBaseBrush", Brushes.WhiteSmoke);
        var ink = Themed("TextFillColorSecondaryBrush", Brushes.DimGray);
        var edge = Themed("ControlStrokeColorDefaultBrush", Brushes.Silver);
        dc.DrawRectangle(background, null, new Rect(0, 0, ActualWidth, ActualHeight));
        dc.DrawLine(new Pen(edge, 1), IsVertical ? new Point(depth - 0.5, 0) : new Point(0, depth - 0.5), IsVertical ? new Point(depth - 0.5, length) : new Point(length, depth - 0.5));
        if (_screenUnitsPerPoint <= 0) return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tickPen = new Pen(ink, 1);
        tickPen.Freeze();
        var typeface = new Typeface("Segoe UI");
        foreach (var tick in SheetGrid.RulerTicks(PointAt(0), PointAt(length), _screenUnitsPerPoint))
        {
            double at = Math.Round(ScreenAt(tick.At)) + 0.5; // on a whole pixel, sharp
            double size = tick.Level switch { 0 => depth * 0.6, 1 => depth * 0.4, _ => depth * 0.22 };
            if (IsVertical) dc.DrawLine(tickPen, new Point(depth - size, at), new Point(depth, at));
            else dc.DrawLine(tickPen, new Point(at, depth - size), new Point(at, depth));
            if (tick.Level != 0) continue;
            var label = new FormattedText(tick.Mm.ToString("0.##", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 9, ink, dpi);
            if (IsVertical)
            {
                dc.PushTransform(new RotateTransform(-90, 2, at - 2));
                dc.DrawText(label, new Point(2, at - 2));
                dc.Pop();
            }
            else dc.DrawText(label, new Point(at + 2, 0));
        }

        foreach (var guide in _guides) DrawMark(dc, ScreenAt(guide), depth, GuideBrush);
        if (_cursor is { } cursor)
        {
            double at = ScreenAt(cursor);
            var pen = new Pen(CursorBrush, 1);
            if (IsVertical) dc.DrawLine(pen, new Point(0, at), new Point(depth, at));
            else dc.DrawLine(pen, new Point(at, 0), new Point(at, depth));
        }
    }

    /// <summary>A small triangle pointing at the sheet, where a guide crosses the ruler.</summary>
    void DrawMark(DrawingContext dc, double at, double depth, Brush brush)
    {
        const double Half = 4;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (IsVertical)
            {
                context.BeginFigure(new Point(depth - 2 * Half, at - Half), true, true);
                context.LineTo(new Point(depth, at), true, false);
                context.LineTo(new Point(depth - 2 * Half, at + Half), true, false);
            }
            else
            {
                context.BeginFigure(new Point(at - Half, depth - 2 * Half), true, true);
                context.LineTo(new Point(at, depth), true, false);
                context.LineTo(new Point(at + Half, depth - 2 * Half), true, false);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }
}
