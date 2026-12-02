namespace PurpleStreamPDF.Core;

/// <summary>
/// The geometry of the Move, Copy, Rotate and Mirror commands, in view space (the page the way up the user sees it, y down).
/// Angles are in degrees, anticlockwise as seen on screen.
/// </summary>
public static class MarkupTransform
{
    /// <summary>The directions Shift holds a move to, in each quarter: 0, 20, 30, 45, 60, 70 and 90°.</summary>
    static readonly double[] StepAngles = [0, 20, 30, 45, 60, 70, 90];

    /// <summary><paramref name="point"/> turned about <paramref name="origin"/> onto the nearest step direction, at the same distance.</summary>
    public static ViewPoint SteppedDirection(ViewPoint origin, ViewPoint point)
    {
        double dx = point.X - origin.X, dy = point.Y - origin.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-9) return point;
        double angle = Math.Atan2(dy, dx) * 180 / Math.PI;
        double quarter = Math.Floor(angle / 90) * 90, within = angle - quarter; // within: 0 to 90
        double step = StepAngles.MinBy(candidate => Math.Abs(candidate - within));
        double rounded = (quarter + step) * Math.PI / 180;
        return new(origin.X + length * Math.Cos(rounded), origin.Y + length * Math.Sin(rounded));
    }

    /// <summary>
    /// The turn from the direction <paramref name="center"/> → <paramref name="reference"/> to <paramref name="center"/> →
    /// <paramref name="toward"/>, from -180 to 180. A reference on the centre counts as pointing right.
    /// </summary>
    public static double TurnDegrees(ViewPoint center, ViewPoint reference, ViewPoint toward)
    {
        double from = Math.Atan2(reference.Y - center.Y, reference.X - center.X);
        double to = Math.Atan2(toward.Y - center.Y, toward.X - center.X);
        return Normalized(-(to - from) * 180 / Math.PI); // y runs down the screen: anticlockwise is the negative way
    }

    /// <summary>The angle in steps of <paramref name="step"/> degrees.</summary>
    public static double Rounded(double degrees, double step) => Normalized(Math.Round(degrees / step) * step);

    /// <summary>
    /// A typed angle turns the way the cursor does: anticlockwise if it is turning anticlockwise (or not at all),
    /// clockwise if clockwise. A negative typed angle turns the other way.
    /// </summary>
    public static double TypedTurn(double typedDegrees, double cursorDegrees) => cursorDegrees < 0 ? -typedDegrees : typedDegrees;

    static double Normalized(double degrees)
    {
        degrees %= 360;
        return degrees > 180 ? degrees - 360 : degrees <= -180 ? degrees + 360 : degrees;
    }

    /// <summary>Moves page points by the view-space step from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static Func<PdfPoint, PdfPoint> Translation(PageGeometry page, ViewPoint from, ViewPoint to) => point =>
    {
        var view = page.ToView(point);
        return page.ToPdf(new ViewPoint(view.X + to.X - from.X, view.Y + to.Y - from.Y));
    };

    /// <summary>Turns page points <paramref name="degrees"/> anticlockwise, as seen, about <paramref name="center"/>.</summary>
    public static Func<PdfPoint, PdfPoint> Rotation(PageGeometry page, ViewPoint center, double degrees)
    {
        double radians = -degrees * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians);
        if (IsQuarterTurn(degrees)) (cos, sin) = (Math.Round(cos), Math.Round(sin)); // exactly, so a quarter turn keeps lines straight
        return point =>
        {
            var view = page.ToView(point);
            double dx = view.X - center.X, dy = view.Y - center.Y;
            return page.ToPdf(new ViewPoint(center.X + dx * cos - dy * sin, center.Y + dx * sin + dy * cos));
        };
    }

    /// <summary>
    /// Whether turning the markup by <paramref name="degrees"/> keeps its shape. Rectangles and box or round clouds are
    /// kept square to the page, so they turn only in quarter turns; placed sheets don't turn. Text turns where it sits but
    /// stays level.
    /// </summary>
    public static bool Turns(Markup markup, double degrees) =>
        markup is not PlacedSheetMarkup && (IsQuarterTurn(degrees) || markup is not (RectangleMarkup or CloudMarkup { Shape: not AreaShape.Polygon }));

    /// <summary>Mirrors page points in the line through <paramref name="a"/> and <paramref name="b"/> (view space).</summary>
    public static Func<PdfPoint, PdfPoint> Reflection(PageGeometry page, ViewPoint a, ViewPoint b)
    {
        var (cos, sin) = Doubled(a, b);
        return point =>
        {
            var view = page.ToView(point);
            double dx = view.X - a.X, dy = view.Y - a.Y;
            return page.ToPdf(new ViewPoint(a.X + dx * cos + dy * sin, a.Y + dx * sin - dy * cos));
        };
    }

    /// <summary>The cosine and sine of twice the mirror line's angle: the reflection's matrix. Exact for lines at steps of 45°, so they keep lines straight.</summary>
    static (double Cos, double Sin) Doubled(ViewPoint a, ViewPoint b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = Math.Max(dx * dx + dy * dy, 1e-18);
        double cos = (dx * dx - dy * dy) / lengthSquared, sin = 2 * dx * dy / lengthSquared;
        return IsQuarterTurn(AxisDegrees(a, b) * 2) ? (Math.Round(cos), Math.Round(sin)) : (cos, sin);
    }

    static double AxisDegrees(ViewPoint a, ViewPoint b) => Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;

    /// <summary>
    /// Whether mirroring the markup in the line through <paramref name="a"/> and <paramref name="b"/> keeps its shape: rectangles
    /// and box or round clouds stay square to the page, so only on lines at steps of 45°; placed sheets don't mirror.
    /// </summary>
    public static bool Mirrors(Markup markup, ViewPoint a, ViewPoint b) =>
        markup is not PlacedSheetMarkup && (IsQuarterTurn(AxisDegrees(a, b) * 2) || markup is not (RectangleMarkup or CloudMarkup { Shape: not AreaShape.Polygon }));

    /// <summary>
    /// Puts right what mapping a markup's points with <see cref="Reflection"/> leaves wrong: text stays readable, so its box
    /// (held by its top-left corner) goes where the mirror takes the box's middle; a dimension line stays on its side.
    /// </summary>
    public static void AfterMirror(Markup markup, PageGeometry page, ViewPoint a, ViewPoint b)
    {
        var (cos, sin) = Doubled(a, b);
        PdfPoint Readable(PdfPoint mirroredTopLeft, double width, double height)
        {
            var view = page.ToView(mirroredTopLeft); // where the mirror took the old top-left: half the box further, mirrored
            double halfX = width / 2, halfY = height / 2;
            return page.ToPdf(new ViewPoint(view.X + halfX * cos + halfY * sin - halfX, view.Y + halfX * sin - halfY * cos - halfY));
        }
        switch (markup)
        {
            case TextMarkup text:
                var (width, height) = TextLayout.Measure(text.Text, text.FontSize, text.Font);
                text.TextPosition = Readable(text.TextPosition, text.BoxWidth ?? width, Math.Max(text.BoxHeight ?? 0, height));
                break;
            case CalloutMarkup callout:
                var box = LabelGeometry.Box(default, callout.Text, callout.FontSize, callout.HasBorder, callout.LineWidth, callout.Font);
                callout.TextPosition = Readable(callout.TextPosition, box.Width, box.Height);
                break;
            case CloudMarkup { TextPosition: { } tag } cloud:
                var label = LabelGeometry.Box(default, cloud.Text, cloud.FontSize, hasBorder: false, cloud.LineWidth, cloud.Font);
                cloud.TextPosition = Readable(tag, label.Width, label.Height);
                break;
            case CadDimensionMarkup dimension:
                dimension.Offset = -dimension.Offset; // left of start → end turns into right in a mirror
                break;
        }
    }

    static bool IsQuarterTurn(double degrees) => Math.Abs(degrees / 90 - Math.Round(degrees / 90)) < 1e-9;
}
