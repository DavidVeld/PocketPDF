using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PurpleStreamPDF;

/// <summary>A drag on a page thumbnail's box. The view keeps the scroll it had at <see cref="Starting"/> and adds <see cref="Moved"/>.</summary>
public sealed class ViewAreaMovedEventArgs(RoutedEvent routedEvent, bool starting, Point? centreOn, Vector moved) : RoutedEventArgs(routedEvent)
{
    /// <summary>The mouse went down; the drag goes on only if a handler sets <see cref="Accepted"/>.</summary>
    public bool Starting { get; } = starting;

    /// <summary>On a click off the box: the point to centre the view on before dragging, as fractions of the page.</summary>
    public Point? CentreOn { get; } = centreOn;

    /// <summary>How far the mouse has moved since the drag started, as fractions of the page's width and height.</summary>
    public Vector Moved { get; } = moved;

    public bool Accepted { get; set; }
}

public delegate void ViewAreaMovedEventHandler(object sender, ViewAreaMovedEventArgs e);

/// <summary>A box over a page thumbnail around the part of the page that the main view shows.
/// Drag the box to move the view; click elsewhere on the thumbnail to centre the view there, and keep dragging from there.</summary>
public sealed class ViewAreaMarker : FrameworkElement
{
    /// <summary>The part in view, as fractions of the page's width and height; null draws nothing.</summary>
    public static readonly DependencyProperty AreaProperty = DependencyProperty.Register(
        nameof(Area), typeof(Rect?), typeof(ViewAreaMarker), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Rect? Area
    {
        get => (Rect?)GetValue(AreaProperty);
        set => SetValue(AreaProperty, value);
    }

    /// <summary>Raised as the box is grabbed, or the thumbnail clicked off it, and then as the mouse moves.</summary>
    public static readonly RoutedEvent MovedEvent = EventManager.RegisterRoutedEvent(
        nameof(Moved), RoutingStrategy.Bubble, typeof(ViewAreaMovedEventHandler), typeof(ViewAreaMarker));

    public event ViewAreaMovedEventHandler Moved
    {
        add => AddHandler(MovedEvent, value);
        remove => RemoveHandler(MovedEvent, value);
    }

    /// <summary>The box as last drawn, in this element's units; empty when none is drawn.</summary>
    Rect _drawnBox = Rect.Empty;

    /// <summary>While dragging: where the mouse went down, as fractions of the page. The view moves by how far the mouse has moved
    /// from there, not to the box's middle: the box drawn is cut to the page and kept a few pixels big, so its middle isn't the view's.</summary>
    Point? _grab;

    const double LineWidth = 2;
    const double MinSize = 6; // zoomed far in, the box stays big enough to spot

    static readonly Pen Outline = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xE0, 0x00, 0xE0)), LineWidth));
    static readonly Brush Tint = Frozen(new SolidColorBrush(Color.FromArgb(0x26, 0xE0, 0x00, 0xE0)));

    static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        _drawnBox = Rect.Empty;
        if (Area is not { IsEmpty: false } area || ActualWidth <= 0 || ActualHeight <= 0) return;
        var box = new Rect(area.X * ActualWidth, area.Y * ActualHeight, area.Width * ActualWidth, area.Height * ActualHeight);
        // The line sits just inside the picture, so no part of it is cut off at the page's edge.
        var inside = new Rect(LineWidth / 2, LineWidth / 2, Math.Max(0, ActualWidth - LineWidth), Math.Max(0, ActualHeight - LineWidth));
        box.Intersect(inside);
        if (box.IsEmpty) return;
        box = Grow(box, MinSize, inside);
        drawing.DrawRectangle(Tint, Outline, box);
        _drawnBox = box;
    }

    /// <summary>Only the thumbnail of the page in view takes the mouse; on the others, clicks go through to pick the page.</summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) =>
        Area != null && new Rect(RenderSize).Contains(hitTestParameters.HitPoint) ? new PointHitTestResult(this, hitTestParameters.HitPoint) : null;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        // Ctrl- and Shift-click still pick pages.
        if (Area == null || ActualWidth <= 0 || ActualHeight <= 0 || Keyboard.Modifiers != ModifierKeys.None) return;
        var mouse = Fraction(e.GetPosition(this));
        // Off the box, the view first jumps to centre on the click.
        var start = new ViewAreaMovedEventArgs(MovedEvent, true, _drawnBox.Contains(e.GetPosition(this)) ? null : mouse, new Vector());
        RaiseEvent(start);
        if (!start.Accepted) return; // say, several pages picked: the click picks just this one
        _grab = mouse;
        CaptureMouse();
        e.Handled = true; // not a pick in the page list
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var mouse = e.GetPosition(this);
        if (_grab is not { } grab)
        {
            Cursor = _drawnBox.Contains(mouse) ? Cursors.SizeAll : Cursors.Hand;
            return;
        }
        RaiseEvent(new ViewAreaMovedEventArgs(MovedEvent, false, null, Fraction(mouse) - grab));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_grab == null) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (_grab != null) e.Handled = true; // scrolling the page list would move the thumbnail out from under the drag
        base.OnPreviewMouseWheel(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _grab = null;
        base.OnLostMouseCapture(e);
    }

    Point Fraction(Point point) => new(point.X / ActualWidth, point.Y / ActualHeight);

    /// <summary>The box, widened about its centre to at least the given size each way, then moved back inside the bounds.</summary>
    static Rect Grow(Rect box, double minSize, Rect bounds)
    {
        double width = Math.Min(Math.Max(box.Width, minSize), bounds.Width), height = Math.Min(Math.Max(box.Height, minSize), bounds.Height);
        double x = Math.Clamp(box.X + box.Width / 2 - width / 2, bounds.Left, bounds.Right - width);
        double y = Math.Clamp(box.Y + box.Height / 2 - height / 2, bounds.Top, bounds.Bottom - height);
        return new Rect(x, y, width, height);
    }
}
