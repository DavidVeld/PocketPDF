using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PurpleStreamPDF;

/// <summary>The middle of where the view should move to, as fractions of the page's width and height.</summary>
public sealed class ViewAreaMovedEventArgs(RoutedEvent routedEvent, Point centre) : RoutedEventArgs(routedEvent)
{
    public Point Centre { get; } = centre;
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

    /// <summary>Raised as the box is dragged or the thumbnail clicked: the view should move to centre on the given point.</summary>
    public static readonly RoutedEvent MovedEvent = EventManager.RegisterRoutedEvent(
        nameof(Moved), RoutingStrategy.Bubble, typeof(ViewAreaMovedEventHandler), typeof(ViewAreaMarker));

    public event ViewAreaMovedEventHandler Moved
    {
        add => AddHandler(MovedEvent, value);
        remove => RemoveHandler(MovedEvent, value);
    }

    /// <summary>The box as last drawn, in this element's units; empty when none is drawn.</summary>
    Rect _drawnBox = Rect.Empty;

    /// <summary>While dragging: the box's middle less the mouse, as fractions of the page, so the box doesn't jump to centre on the mouse.</summary>
    Vector? _grab;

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
        var mouse = e.GetPosition(this);
        // On the box it moves with the mouse from where it was grabbed; elsewhere the view jumps to centre on the click.
        _grab = _drawnBox.Contains(mouse) ? Fraction(new Point(_drawnBox.X + _drawnBox.Width / 2, _drawnBox.Y + _drawnBox.Height / 2)) - Fraction(mouse) : new Vector();
        CaptureMouse();
        Move(mouse);
        e.Handled = true; // not a pick in the page list
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var mouse = e.GetPosition(this);
        if (_grab == null)
        {
            Cursor = _drawnBox.Contains(mouse) ? Cursors.SizeAll : Cursors.Hand;
            return;
        }
        Move(mouse);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_grab == null) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _grab = null;
        base.OnLostMouseCapture(e);
    }

    void Move(Point mouse)
    {
        if (_grab is { } grab) RaiseEvent(new ViewAreaMovedEventArgs(MovedEvent, Fraction(mouse) + grab));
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
