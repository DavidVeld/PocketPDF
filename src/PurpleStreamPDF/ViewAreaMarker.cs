using System.Windows;
using System.Windows.Media;

namespace PurpleStreamPDF;

/// <summary>A box over a page thumbnail around the part of the page that the main view shows.</summary>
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
        if (Area is not { IsEmpty: false } area || ActualWidth <= 0 || ActualHeight <= 0) return;
        var box = new Rect(area.X * ActualWidth, area.Y * ActualHeight, area.Width * ActualWidth, area.Height * ActualHeight);
        // The line sits just inside the picture, so no part of it is cut off at the page's edge.
        var inside = new Rect(LineWidth / 2, LineWidth / 2, Math.Max(0, ActualWidth - LineWidth), Math.Max(0, ActualHeight - LineWidth));
        box.Intersect(inside);
        if (box.IsEmpty) return;
        box = Grow(box, MinSize, inside);
        drawing.DrawRectangle(Tint, Outline, box);
    }

    /// <summary>The box, widened about its centre to at least the given size each way, then moved back inside the bounds.</summary>
    static Rect Grow(Rect box, double minSize, Rect bounds)
    {
        double width = Math.Min(Math.Max(box.Width, minSize), bounds.Width), height = Math.Min(Math.Max(box.Height, minSize), bounds.Height);
        double x = Math.Clamp(box.X + box.Width / 2 - width / 2, bounds.Left, bounds.Right - width);
        double y = Math.Clamp(box.Y + box.Height / 2 - height / 2, bounds.Top, bounds.Bottom - height);
        return new Rect(x, y, width, height);
    }
}
