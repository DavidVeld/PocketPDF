namespace PurpleStreamPDF.Core;

/// <summary>
/// The geometry of the Move, Copy and Rotate commands, in view space (the page the way up the user sees it, y down).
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

    static bool IsQuarterTurn(double degrees) => Math.Abs(degrees / 90 - Math.Round(degrees / 90)) < 1e-9;
}
