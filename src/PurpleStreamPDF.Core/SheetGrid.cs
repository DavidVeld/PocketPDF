namespace PurpleStreamPDF.Core;

/// <summary>
/// The grid drawn over the sheet like technical graph paper: major lines every <see cref="MajorMm"/>, minor lines every
/// <see cref="MinorMm"/> (0 for none), stopping <see cref="BorderMm"/> in from the sheet's edges. All in mm on paper.
/// </summary>
public sealed record GridSpacing(double MajorMm = 10, double MinorMm = 1, double BorderMm = 10)
{
    /// <summary>The spacings offered in the settings, in mm; any other can be typed.</summary>
    public static readonly double[] UsualSpacings = [1, 5, 10];

    /// <summary>Minor lines only when they fall between the major ones.</summary>
    public bool HasMinor => MinorMm > 0 && MinorMm < MajorMm;
}

/// <summary>Which way a guide line runs: a vertical one stands at an X, a horizontal one at a Y.</summary>
public enum GuideAxis { Vertical, Horizontal }

/// <summary>A guide line dragged out of a ruler, at <see cref="At"/> view points from the sheet's left (vertical) or top (horizontal).</summary>
public readonly record struct Guide(GuideAxis Axis, double At)
{
    /// <summary>The guide on the same line of the drawing once its sheet, now <paramref name="width"/> by <paramref name="height"/>, is turned by <paramref name="degrees"/> (a multiple of 90, positive clockwise).</summary>
    public Guide Turned(int degrees, double width, double height) => (PageGeometry.NormalizeRotation(degrees), Axis) switch
    {
        (90, GuideAxis.Vertical) => new(GuideAxis.Horizontal, At),
        (90, _) => new(GuideAxis.Vertical, height - At),
        (180, GuideAxis.Vertical) => new(Axis, width - At),
        (180, _) => new(Axis, height - At),
        (270, GuideAxis.Vertical) => new(GuideAxis.Horizontal, width - At),
        (270, _) => new(GuideAxis.Vertical, At),
        _ => this,
    };
}

/// <summary>A mark on a ruler: where it is in view points, its value in mm, and how long (0 labelled, 1 half way, 2 small).</summary>
public readonly record struct RulerTick(double At, double Mm, int Level);

/// <summary>
/// The grid and guide lines over one sheet of <see cref="Width"/> by <see cref="Height"/> view points: where the lines
/// fall, which of them are fine enough to show at a zoom, and the point they snap to. Only a view: never saved in the PDF.
/// </summary>
public sealed class SheetGrid(GridSpacing spacing, double width, double height, IReadOnlyList<Guide>? guides = null)
{
    public const double PointsPerMm = 72 / 25.4;

    /// <summary>Lines closer together on screen than this, in screen units, are left out: they would grey the sheet over.</summary>
    public const double MinScreenGap = 5;

    public GridSpacing Spacing { get; } = spacing;
    public double Width { get; } = width;
    public double Height { get; } = height;
    public IReadOnlyList<Guide> Guides { get; } = guides ?? [];

    /// <summary>The part of the sheet inside the border, where the grid is drawn, in view points; null when the border leaves nothing.</summary>
    public ViewRect? Area
    {
        get
        {
            double border = Math.Max(0, Spacing.BorderMm) * PointsPerMm;
            return border * 2 >= Width || border * 2 >= Height ? null : new ViewRect(border, border, Width - border, Height - border);
        }
    }

    /// <summary>Where lines <paramref name="spacingMm"/> apart fall from <paramref name="start"/> to <paramref name="end"/> (both included when on the step), in view points.</summary>
    public static List<double> Lines(double start, double end, double spacingMm)
    {
        var lines = new List<double>();
        if (spacingMm <= 0 || end < start) return lines;
        double step = spacingMm * PointsPerMm;
        int count = (int)Math.Floor((end - start) / step + 1e-6);
        for (int i = 0; i <= count; i++) lines.Add(start + i * step);
        return lines;
    }

    /// <summary>Whether lines <paramref name="spacingMm"/> apart are far enough apart on screen to draw at this zoom.</summary>
    public static bool Shows(double spacingMm, double screenUnitsPerPoint) =>
        spacingMm > 0 && spacingMm * PointsPerMm * screenUnitsPerPoint >= MinScreenGap;

    /// <summary>The finest lines drawn at this zoom, in mm: the minor ones if they show, else the major ones; null when neither does.</summary>
    public double? FinestShown(double screenUnitsPerPoint) =>
        Spacing.HasMinor && Shows(Spacing.MinorMm, screenUnitsPerPoint) ? Spacing.MinorMm
        : Shows(Spacing.MajorMm, screenUnitsPerPoint) ? Spacing.MajorMm : null;

    /// <summary>
    /// The point <paramref name="point"/> snaps to within <paramref name="radius"/>: on each axis the nearest of the grid lines
    /// drawn at this zoom, the border and the guides. A guide wins a tie with a grid line. Null when nothing is in reach.
    /// </summary>
    public SnapPoint? Snap(ViewPoint point, double radius, double screenUnitsPerPoint)
    {
        double? x = null, y = null;
        if (Area is { } area)
        {
            var finest = FinestShown(screenUnitsPerPoint);
            x = NearestLine(point.X, area.Left, area.Right, finest, radius);
            y = NearestLine(point.Y, area.Top, area.Bottom, finest, radius);
        }
        x = NearestGuide(point.X, GuideAxis.Vertical, x, radius);
        y = NearestGuide(point.Y, GuideAxis.Horizontal, y, radius);
        if (x == null && y == null) return null;
        return new SnapPoint(new ViewPoint(x ?? point.X, y ?? point.Y), SnapKind.Grid);
    }

    /// <summary>The grid line or border edge nearest <paramref name="value"/> within <paramref name="radius"/>; the grid stops at the border.</summary>
    static double? NearestLine(double value, double start, double end, double? spacingMm, double radius)
    {
        var candidates = new List<double> { start, end };
        if (spacingMm is { } mm && value >= start - radius && value <= end + radius)
        {
            double step = mm * PointsPerMm;
            double below = start + Math.Floor((value - start) / step) * step;
            foreach (var line in new[] { below, below + step })
                if (line >= start && line <= end) candidates.Add(line);
        }
        var nearest = candidates.MinBy(line => Math.Abs(line - value));
        return Math.Abs(nearest - value) <= radius ? nearest : null;
    }

    double? NearestGuide(double value, GuideAxis axis, double? onGrid, double radius)
    {
        double? best = onGrid;
        foreach (var guide in Guides)
            if (guide.Axis == axis && Math.Abs(guide.At - value) <= radius && (best is not { } b || Math.Abs(guide.At - value) <= Math.Abs(b - value)))
                best = guide.At;
        return best;
    }

    static readonly double[] LabelSteps = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000];

    /// <summary>
    /// The marks on a ruler running from <paramref name="from"/> to <paramref name="to"/> view points (measured from the sheet's
    /// left or top edge), in mm: numbers far enough apart to read, at least <paramref name="minLabelGap"/> screen units, and
    /// smaller marks between them as close as the zoom allows.
    /// </summary>
    public static List<RulerTick> RulerTicks(double from, double to, double screenUnitsPerPoint, double minLabelGap = 50)
    {
        var ticks = new List<RulerTick>();
        if (to <= from || screenUnitsPerPoint <= 0) return ticks;
        var (label, parts) = RulerSteps(screenUnitsPerPoint, minLabelGap);
        double step = label / parts;
        long first = (long)Math.Ceiling(from / PointsPerMm / step - 1e-9), last = (long)Math.Floor(to / PointsPerMm / step + 1e-9);
        for (long i = first; i <= last; i++)
        {
            double mm = Math.Round(i * step, 6);
            int level = i % parts == 0 ? 0 : parts % 2 == 0 && i % (parts / 2) == 0 ? 1 : 2;
            ticks.Add(new RulerTick(mm * PointsPerMm, mm, level));
        }
        return ticks;
    }

    /// <summary>The mm between a ruler's numbers at this zoom, and how many parts its marks cut that into.</summary>
    static (double Label, int Parts) RulerSteps(double screenUnitsPerPoint, double minLabelGap)
    {
        double screenPerMm = PointsPerMm * screenUnitsPerPoint;
        double label = LabelSteps.FirstOrDefault(step => step * screenPerMm >= minLabelGap, LabelSteps[^1]);
        return (label, new[] { 10, 5, 2 }.FirstOrDefault(n => label / n * screenPerMm >= MinScreenGap, 1));
    }

    /// <summary>
    /// A guide dragged out of a ruler to <paramref name="at"/> view points, put on the ruler's nearest mark at this zoom, so it
    /// lands on a round size (whole mm zoomed in, tens zoomed out).
    /// </summary>
    public static double RoundToRuler(double at, double screenUnitsPerPoint)
    {
        var (label, parts) = RulerSteps(screenUnitsPerPoint, 50);
        double step = label / parts * PointsPerMm;
        return Math.Round(at / step) * step;
    }

    /// <summary>A spacing or border typed in the settings ("2.5", "2,5 mm"), in mm; null unless it is a number from 0 to 1000.</summary>
    public static double? ParseMm(string text)
    {
        var trimmed = text.Trim().ToLowerInvariant();
        if (trimmed.EndsWith("mm")) trimmed = trimmed[..^2].TrimEnd();
        return double.TryParse(trimmed.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mm)
            && mm >= 0 && mm <= 1000 ? mm : null;
    }
}
