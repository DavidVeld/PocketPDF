namespace PurpleStreamPDF.Core;

/// <summary>Where a markup came from: the annotation's place in the original file, the markup's values when read, and the annotation's /Rect.</summary>
internal sealed record AnnotationOrigin(string AnnotationKey, string Fingerprint, PdfRect Bounds);

/// <summary>A markup on a page. All positions are stored in PDF space so they don't depend on zoom or rotation.</summary>
public abstract class Markup
{
    /// <summary>Colour as "#RRGGBB".</summary>
    public string Color { get; set; } = "#E53935";

    /// <summary>Line weight in points.</summary>
    public double LineWidth { get; set; } = 1;

    /// <summary>Font family of the text of text, callouts, tags and measurements; null for the default (Arial on screen, Helvetica in the file).</summary>
    public string? Font { get; set; }

    /// <summary>What the markup means (for example "Delete"), from the tool template it was drawn with; the annotation's /Subj. Null for none.</summary>
    public string? Subject { get; set; }

    /// <summary>The name of the layer it is on (the annotation's /OC), or null for none. CAD entities with none are on the CAD layer.</summary>
    public string? Layer { get; set; }

    // Who did what and when, kept in the file for tracking work (and later, for working on one file together).
    // Not part of the fingerprint: stamping them is not a change to the markup.

    /// <summary>Who drew the markup: the annotation's /T. Null until it is drawn or saved.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Author { get; set; }

    /// <summary>When it was drawn: /CreationDate.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? Created { get; set; }

    /// <summary>Who last changed it, if not its author's first draft: /PocketPDFModifiedBy.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ModifiedBy { get; set; }

    /// <summary>When it was last changed: /M.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public DateTime? Modified { get; set; }

    /// <summary>The markup as it was when <see cref="Modified"/> was last stamped, so saving again without a change keeps the time.</summary>
    internal string? StampedFingerprint { get; set; }

    /// <summary>Its annotation's /NM in the files it is saved in, so saving again keeps it. Null until first saved, and for one read from a file, whose annotation has its own.</summary>
    internal string? Id { get; set; }

    /// <summary>Makes it the current user's, drawn now: a new markup, or a copy that counts as a new one.</summary>
    public void StampNew()
    {
        Author = Environment.UserName;
        Created = DateTime.Now;
        ModifiedBy = null;
        Modified = null;
        StampedFingerprint = null;
    }

    /// <summary>
    /// Placed sheets lie under everything, hatches under the other markups, so markups on them stay clickable. Within
    /// a band, markups stack in list order: later ones on top, on screen and in the saved file.
    /// </summary>
    public static int StackingBand(Markup markup) => markup is PlacedSheetMarkup ? 0 : markup is CadHatchMarkup ? 1 : 2;

    /// <summary>Moves every point of the markup through <paramref name="map"/>.</summary>
    public abstract void Map(Func<PdfPoint, PdfPoint> map);

    public void MoveBy(double deltaX, double deltaY) => Map(point => new(point.X + deltaX, point.Y + deltaY));

    /// <summary>
    /// A copy with every point mapped (for example onto another page), as a new markup: not linked to any annotation in a file.
    /// It is the current user's, drawn now, unless <paramref name="keepAuthor"/> (the same markup moved, not a copy made).
    /// </summary>
    public Markup CopyMapped(Func<PdfPoint, PdfPoint> map, bool keepAuthor = false)
    {
        var copy = Clone();
        copy.Origin = null;
        copy.Id = null;
        if (!keepAuthor) copy.StampNew();
        copy.Map(map);
        return copy;
    }

    /// <summary>The annotation this markup was read from, so saving can leave it untouched if nothing changed. Null for new markups.</summary>
    internal AnnotationOrigin? Origin { get; set; }

    /// <summary>
    /// True while the markup is exactly as read from the file. The page then shows it with the file's own appearance
    /// (as the viewer that wrote it drew it), and the markup layer only needs <see cref="FileBounds"/> to let the user select it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsUnchangedFromFile => Origin != null && Fingerprint() == Origin.Fingerprint;

    /// <summary>The area the annotation covers in the file, or null for new markups.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PdfRect? FileBounds => Origin?.Bounds;

    /// <summary>All public values of the markup as text. If it still matches <see cref="AnnotationOrigin.Fingerprint"/>, nothing was changed.</summary>
    internal string Fingerprint() => System.Text.Json.JsonSerializer.Serialize(this, GetType());

    /// <summary>An independent copy, still linked to the same file annotation, so an undone change counts as unchanged again.</summary>
    public Markup Clone()
    {
        var copy = (Markup)MemberwiseClone();
        copy.CopyLists();
        return copy;
    }

    /// <summary>Gives a fresh copy its own point lists, so changing one markup never changes the other.</summary>
    protected virtual void CopyLists() { }
}

/// <summary>
/// A text's leader: from one of its box's eight points (<see cref="Start"/>, see <see cref="LabelGeometry.BoxPoints"/>)
/// through a break point (<see cref="Knee"/>, null for a straight leader, which stays put when the text moves) to <see cref="Tip"/>.
/// </summary>
public sealed record TextLeader(PdfPoint Tip, PdfPoint? Knee, int Start)
{
    /// <summary>The leader with its break point and tip moved by <paramref name="map"/>.</summary>
    public TextLeader Mapped(Func<PdfPoint, PdfPoint> map) => this with { Knee = Knee is { } knee ? map(knee) : null, Tip = map(Tip) };
}

/// <summary>A markup with text whose box can have leaders (see <see cref="TextLeader"/>), all ending alike: text and callouts.</summary>
public interface ILeadered
{
    List<TextLeader> Leaders { get; set; }
    LineEnding Ending { get; set; }
}

/// <summary>
/// Text in a box, its border shown or not. Text can have any number of leaders (see <see cref="TextLeader"/>), all ending
/// alike. Text with a leader and no border is a tag. The box can be filled, as callouts from other viewers often are.
/// </summary>
public sealed class TextMarkup : Markup, IFillable, ILeadered
{
    public string? FillColor { get; set; }
    public HatchPattern FillPattern { get; set; } = HatchPattern.Solid;
    public double FillOpacity { get; set; } = 1;
    public double FillScale { get; set; } = 1;
    public List<PdfPoint> FillOutline(PageGeometry page) => [.. LabelGeometry.Corners(LabelGeometry.Frame(this, page), Rotation).Select(page.ToPdf)];

    /// <summary>Top-left corner of the box as the user sees it.</summary>
    public PdfPoint TextPosition { get; set; }
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 12;
    /// <summary>
    /// The box's size, dragged with the Text tool or its resize grip, in points; null for a box that fits the text. The text
    /// wraps to its width (as line breaks).
    /// </summary>
    public double? BoxWidth { get; set; }
    public double? BoxHeight { get; set; }
    /// <summary>How its lines line up: on their left ends, their right ends or their middles.</summary>
    public TextAlign Align { get; set; }
    /// <summary>Where its lines sit in a box dragged taller than them: at the top, in the middle or at the bottom.</summary>
    public TextVerticalAlign VerticalAlign { get; set; }
    /// <summary>A border round the box, padded off the text.</summary>
    public bool HasBorder { get; set; }
    /// <summary>How the border is drawn when there is one: solid, dashed, dash-dot or clouded, in the text's colour and weight.</summary>
    public AreaLineStyle BorderStyle { get; set; } = AreaLineStyle.Solid;
    /// <summary>The border as the line style picker shows it: <see cref="AreaLineStyle.None"/> without one.</summary>
    public AreaLineStyle Outline => HasBorder ? BorderStyle : AreaLineStyle.None;

    /// <summary>Gives the box a border drawn in <paramref name="style"/>, or none for <see cref="AreaLineStyle.None"/>. True if that changed it.</summary>
    public bool SetOutline(AreaLineStyle style)
    {
        if (style == Outline) return false;
        HasBorder = style != AreaLineStyle.None;
        if (HasBorder) BorderStyle = style;
        return true;
    }
    /// <summary>How far the box is turned, in degrees anticlockwise as seen, about its top-left corner (<see cref="TextPosition"/>).</summary>
    public double Rotation { get; set; }

    /// <summary>Its leaders, in the order drawn; none for plain text.</summary>
    public List<TextLeader> Leaders { get; set; } = [];
    public LineEnding Ending { get; set; } = LineEnding.Arrow;

    protected override void CopyLists() => Leaders = [.. Leaders];

    // Each leader's break point before its tip: the order add_markups takes a text's points in.
    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        TextPosition = map(TextPosition);
        Leaders = [.. Leaders.Select(leader => leader.Mapped(map))];
    }
}

public enum TextAlign { Left, Right, Center }

public enum TextVerticalAlign { Top, Middle, Bottom }

/// <summary>How a leader or line ends: a filled arrow head, a filled dot, plainly, or an oblique drafting tick.</summary>
public enum LineEnding { Arrow, Dot, None, Tick }

/// <summary>A freehand highlighter stroke, see-through so the drawing underneath stays readable.</summary>
public sealed class HighlightMarkup : Markup
{
    public const string DefaultColor = "#FFFF00";
    public const double DefaultThickness = 12;
    /// <summary>How opaque the stroke is. Anything below 1 marks an ink annotation as a highlight when reading a file.</summary>
    public const double Opacity = 0.4;

    public HighlightMarkup() => Color = DefaultColor;

    public List<PdfPoint> Points { get; set; } = [];

    /// <summary>Stroke width in points. Separate from <see cref="Markup.LineWidth"/>, which is far too thin for a highlighter.</summary>
    public double Thickness { get; set; } = DefaultThickness;

    protected override void CopyLists() => Points = [.. Points];

    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        for (int i = 0; i < Points.Count; i++) Points[i] = map(Points[i]);
    }
}

public enum MeasureKind { Distance, Length, Area }

/// <summary>
/// A measurement: a distance (two points), a length along several points, or an area. It keeps the scale it was
/// measured at, so changing the page's scale later doesn't change measurements already made.
/// </summary>
public sealed class MeasureMarkup : Markup
{
    public const double LabelFontSize = 10;
    public const double LabelPadding = 2;

    public MeasureKind Kind { get; set; }
    public List<PdfPoint> Points { get; set; } = [];

    /// <summary>Real millimetres per PDF point, see <see cref="DrawingScale"/>.</summary>
    public double MmPerPoint { get; set; } = DrawingScale.PaperMmPerPoint;

    /// <summary>Millimetres for a distance or length, square millimetres for an area.</summary>
    public double Value => Kind == MeasureKind.Area ? Math.Abs(SignedArea(Points)) * MmPerPoint * MmPerPoint : PathLength(Points) * MmPerPoint;

    public string ValueText => Kind == MeasureKind.Area ? DrawingScale.FormatArea(Value) : DrawingScale.FormatLength(Value);

    /// <summary>Where the value's label is centred: the middle of a distance, the middle piece of a length, the middle of an area.</summary>
    public ViewPoint LabelCenter(PageGeometry page)
    {
        var points = Points.Select(page.ToView).ToList();
        if (Kind == MeasureKind.Area) return new(points.Average(point => point.X), points.Average(point => point.Y));
        int middle = (points.Count - 1) / 2;
        return new((points[middle].X + points[middle + 1].X) / 2, (points[middle].Y + points[middle + 1].Y) / 2);
    }

    /// <summary>The white box behind the value, centred on <see cref="LabelCenter"/>. The screen and the saved file both use it.</summary>
    public ViewRect LabelBox(PageGeometry page)
    {
        var center = LabelCenter(page);
        var (width, height) = TextLayout.Measure(ValueText, LabelFontSize, Font);
        return new ViewRect(center.X - width / 2 - LabelPadding, center.Y - height / 2 - 1, center.X + width / 2 + LabelPadding, center.Y + height / 2 + 1);
    }

    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        for (int i = 0; i < Points.Count; i++) Points[i] = map(Points[i]);
    }

    protected override void CopyLists() => Points = [.. Points];

    public static double PathLength(IReadOnlyList<PdfPoint> points) =>
        points.Zip(points.Skip(1), (from, to) => Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2))).Sum();

    /// <summary>Shoelace formula; the sign depends on the direction the points go round.</summary>
    public static double SignedArea(IReadOnlyList<PdfPoint> points) =>
        points.Select((point, i) => point.X * points[(i + 1) % points.Count].Y - points[(i + 1) % points.Count].X * point.Y).Sum() / 2;
}

public enum AreaShape { Polygon, Box, Circle }

/// <summary>How a line or an area's outline is drawn. Lines take only Solid, Dashed and DashDot (as for gridlines).</summary>
public enum AreaLineStyle { Cloud, Dashed, Solid, None, DashDot }

/// <summary>
/// An area (polygon, box or circle) outlined as a revision cloud, dashes, a solid line or nothing, optionally with a
/// leader to a text tag. The callout, tag and cloud tools all draw one; they only start with a different outline.
/// </summary>
public sealed class CloudMarkup : Markup, IFillable, ILeadered
{
    /// <summary>Dash and gap lengths of a dashed outline, in line widths of at least a point.</summary>
    public static readonly double[] Dashes = [6, 3];
    /// <summary>Long dash, gap, dot, gap: a gridline's, in line widths of at least a point.</summary>
    public static readonly double[] DashDots = [16, 3, 2, 3];

    /// <summary>The drawing scale (1:20) at which a line's dashes are as long as <see cref="Dashes"/> and <see cref="DashDots"/> say.</summary>
    public const double DashReferenceScale = 20;

    /// <summary>
    /// Dash and gap lengths in points for a stroke of <paramref name="lineWidth"/>, or null for an unbroken one. Thin lines
    /// get the dashes of a 1 pt line, so a hairline gridline still reads as dash-dot. A line drawn at a drawing scale
    /// (<paramref name="mmPerPoint"/>) gets dashes closer together at smaller scales: half as long at 1:40 as at 1:20,
    /// between a quarter and twice as long, so they stay readable.
    /// </summary>
    public static double[]? DashLengths(AreaLineStyle style, double lineWidth, double? mmPerPoint = null)
    {
        double size = Math.Max(lineWidth, 1) * (mmPerPoint is { } scale ? Math.Clamp(DashReferenceScale * DrawingScale.PaperMmPerPoint / scale, 0.25, 2) : 1);
        return style switch
        {
            AreaLineStyle.Dashed => [.. Dashes.Select(dash => dash * size)],
            AreaLineStyle.DashDot => [.. DashDots.Select(dash => dash * size)],
            _ => null,
        };
    }

    /// <summary>
    /// The dash phase that centres <paramref name="dashes"/> on the middle of a line <paramref name="length"/> long: the dot of
    /// a dash-dot (the middle of a dash of a dashed line) sits on the middle, so both halves match and gridlines cross on
    /// their dots. A length of 0 gives the phase for a stroke that starts at the middle.
    /// </summary>
    public static double DashPhase(double[] dashes, double length)
    {
        double period = dashes.Sum(), middle = dashes.Length >= 4 ? dashes[0] + dashes[1] + dashes[2] / 2 : dashes[0] / 2;
        return ((middle - length / 2) % period + period) % period;
    }

    /// <summary>A polygon's corners, or two opposite corners of a box or of the box round a circle.</summary>
    public List<PdfPoint> Vertices { get; set; } = [];
    public AreaShape Shape { get; set; }
    public AreaLineStyle Style { get; set; }

    /// <summary>The outline as a closed polygon in view space. A circle gets one corner per cloud bump, so the bumps come out even.</summary>
    public List<ViewPoint> Outline(PageGeometry page)
    {
        var points = Vertices.Select(page.ToView).ToList();
        if (Shape == AreaShape.Polygon) return points;
        var box = ViewRect.Around(points);
        if (Shape == AreaShape.Box) return [.. box.Corners()];
        double radiusX = box.Width / 2, radiusY = box.Height / 2;
        double perimeter = Math.PI * (3 * (radiusX + radiusY) - Math.Sqrt((3 * radiusX + radiusY) * (radiusX + 3 * radiusY))); // Ramanujan
        int count = Style == AreaLineStyle.Cloud ? Math.Max(8, (int)Math.Round(perimeter / CloudGeometry.ArcLength(page))) : 96;
        return Enumerable.Range(0, count).Select(i => 2 * Math.PI * i / count)
            .Select(angle => new ViewPoint(box.Left + radiusX + radiusX * Math.Cos(angle), box.Top + radiusY + radiusY * Math.Sin(angle))).ToList();
    }

    /// <summary>Top-left corner of the tag's text, or null for a cloud without a tag.</summary>
    public PdfPoint? TextPosition { get; set; }
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 12;
    /// <summary>How the tag's leader ends on the area.</summary>
    public LineEnding Ending { get; set; } = LineEnding.None;
    /// <summary>Which of the tag box's points its leader starts at (see <see cref="LabelGeometry.BoxPoints"/>); null for the one nearest the area.</summary>
    public int? LeaderStart { get; set; }
    /// <summary>The tag leader's break point; null for a straight leader.</summary>
    public PdfPoint? Knee { get; set; }
    /// <summary>Where the tag leader's end was dragged to: it ends on the area's outline nearest this; null for nearest its break point or start.</summary>
    public PdfPoint? Tip { get; set; }
    /// <summary>The tag leader's line weight in points; null for the outline's (callouts saved before leaders had their own).</summary>
    public double? LeaderWidth { get; set; }
    /// <summary>The tag box's width when set wider than its text (Align text box widths, or its resize grip), in points; null to fit the text.</summary>
    public double? TagWidth { get; set; }
    /// <summary>How the tag's lines line up, as a text's: in its set width, else on the widest line.</summary>
    public TextAlign Align { get; set; }
    /// <summary>Where the tag's lines sit in a box dragged taller than them, as a text's.</summary>
    public TextVerticalAlign VerticalAlign { get; set; }
    /// <summary>The tag box's height when dragged taller than its text, in points; null to fit the text.</summary>
    public double? TagHeight { get; set; }
    /// <summary>How far the tag box is turned, as a text's <see cref="TextMarkup.Rotation"/>.</summary>
    public double TagRotation { get; set; }
    /// <summary>The tag's further leaders, from its box's points to wherever they point, as a text's; the leader to the area is not among them.</summary>
    public List<TextLeader> Leaders { get; set; } = [];

    public string? FillColor { get; set; }
    public HatchPattern FillPattern { get; set; } = HatchPattern.Solid;
    public double FillOpacity { get; set; } = 1;
    public double FillScale { get; set; } = 1;
    public List<PdfPoint> FillOutline(PageGeometry page) => [.. Outline(page).Select(page.ToPdf)];

    protected override void CopyLists() => (Vertices, Leaders) = ([.. Vertices], [.. Leaders]);

    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        for (int i = 0; i < Vertices.Count; i++) Vertices[i] = map(Vertices[i]);
        Leaders = [.. Leaders.Select(leader => leader.Mapped(map))];
        if (TextPosition is { } position) TextPosition = map(position);
        if (Knee is { } knee) Knee = map(knee);
        if (Tip is { } tip) Tip = map(tip);
    }
}

/// <summary>An opaque freehand pen stroke, as wide as the line weight.</summary>
public sealed class PenMarkup : Markup
{
    public List<PdfPoint> Points { get; set; } = [];

    protected override void CopyLists() => Points = [.. Points];

    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        for (int i = 0; i < Points.Count; i++) Points[i] = map(Points[i]);
    }
}

/// <summary>A straight line, optionally with an arrow or dot at <see cref="Start"/>.</summary>
public sealed class LineMarkup : Markup
{
    public PdfPoint Start { get; set; }
    public PdfPoint End { get; set; }
    /// <summary>How it ends at <see cref="End"/>, the second click: an arrow's head.</summary>
    public LineEnding Ending { get; set; } = LineEnding.None;
    /// <summary>How it ends at <see cref="Start"/>, the first click: its tail.</summary>
    public LineEnding StartEnding { get; set; } = LineEnding.None;
    /// <summary>Solid, Dashed or DashDot.</summary>
    public AreaLineStyle Style { get; set; } = AreaLineStyle.Solid;
    /// <summary>The drawing scale its dashes are sized for (real mm per PDF point, see <see cref="CloudMarkup.DashLengths"/>); null for paper-sized dashes.</summary>
    public double? DashMmPerPoint { get; set; }

    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        Start = map(Start);
        End = map(End);
    }
}

/// <summary>
/// A rectangle between two opposite corners, on the middle of its stroke. The rectangle tool draws an outline without fill;
/// the mask tool a white fill without outline, to blank out part of the drawing.
/// </summary>
public sealed class RectangleMarkup : Markup, IFillable
{
    public const string MaskFill = "#FFFFFF";
    /// <summary>The subject (/Subj) of the boxes the QA checks draw, so they can be cleared all at once.</summary>
    public const string QaSubject = "QA check";

    public static bool IsQaMarker(Markup markup) => markup is RectangleMarkup { Subject: QaSubject };

    public PdfPoint Corner1 { get; set; }
    public PdfPoint Corner2 { get; set; }
    /// <summary>Fill as "#RRGGBB", or null for none.</summary>
    public string? FillColor { get; set; }
    public HatchPattern FillPattern { get; set; } = HatchPattern.Solid;
    public double FillOpacity { get; set; } = 1;
    public double FillScale { get; set; } = 1;
    public List<PdfPoint> FillOutline(PageGeometry page) => [Corner1, new(Corner2.X, Corner1.Y), Corner2, new(Corner1.X, Corner2.Y)];
    /// <summary>False for a mask: the corners are then the edge of the fill.</summary>
    public bool HasOutline { get; set; } = true;

    public override void Map(Func<PdfPoint, PdfPoint> map)
    {
        Corner1 = map(Corner1);
        Corner2 = map(Corner2);
    }
}

/// <summary>A closed shape that can be filled: solid, or with hatch lines in the fill colour.</summary>
public interface IFillable
{
    /// <summary>Weight of the hatch lines of a patterned fill, in points.</summary>
    const double PatternLineWidth = 0.5;

    /// <summary>Fill as "#RRGGBB", or null for none.</summary>
    string? FillColor { get; set; }
    HatchPattern FillPattern { get; set; }
    /// <summary>How solid the fill is, 0 to 1: under 1 the drawing shows through it.</summary>
    double FillOpacity { get; set; }
    /// <summary>How far apart a patterned fill's lines are, as a multiple of the pattern's own spacing.</summary>
    double FillScale { get; set; }
    /// <summary>The hatch lines of a patterned fill, at <see cref="FillScale"/>.</summary>
    List<(PdfPoint A, PdfPoint B)> FillStrokes(List<PdfPoint> outline) => CadGeometry.HatchStrokes(outline, FillPattern, CadHatchMarkup.DefaultSpacing * FillScale);
    /// <summary>False for a shape that is open just now (an open CAD polyline).</summary>
    bool CanFill => true;
    /// <summary>The edge of the fill, in PDF points.</summary>
    List<PdfPoint> FillOutline(PageGeometry page);
}
