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
        var (cos, sin) = Turn(degrees);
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

    /// <summary>The cosine and sine of a turn as seen (view space runs down the page): exact for quarter turns, so they keep lines straight.</summary>
    static (double Cos, double Sin) Turn(double degrees)
    {
        double radians = -degrees * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians);
        return IsQuarterTurn(degrees) ? (Math.Round(cos), Math.Round(sin)) : (cos, sin);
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
        KeepLabelsLevel(markup, page, (cos, sin, sin, -cos));
        if (markup is CadDimensionMarkup dimension) dimension.Offset = -dimension.Offset; // left of start → end turns into right in a mirror
    }

    /// <summary>Puts right what turning a markup's points with <see cref="Rotation"/> leaves wrong: text stays level, as after a mirror.</summary>
    public static void AfterTurn(Markup markup, PageGeometry page, double degrees)
    {
        var (cos, sin) = Turn(degrees);
        KeepLabelsLevel(markup, page, (cos, -sin, sin, cos));
    }

    /// <summary>
    /// Text and tags whose points went through the view-space matrix <paramref name="m"/> (about any point): the box,
    /// held by its top-left corner, goes where the matrix takes its middle, and its leader starts at the box point the
    /// matrix takes the old one to.
    /// </summary>
    static void KeepLabelsLevel(Markup markup, PageGeometry page, (double XX, double XY, double YX, double YY) m)
    {
        ViewPoint Apply(double x, double y) => new(m.XX * x + m.XY * y, m.YX * x + m.YY * y);
        PdfPoint Level(PdfPoint movedTopLeft, ViewRect box, double degrees) // a turned box keeps its turn, so its middle is off its corner the turned way
        {
            var view = page.ToView(movedTopLeft);
            var centre = LabelGeometry.Centre(box, degrees);
            double halfX = centre.X - box.Left, halfY = centre.Y - box.Top;
            var half = Apply(halfX, halfY);
            return page.ToPdf(new ViewPoint(view.X + half.X - halfX, view.Y + half.Y - halfY));
        }
        int MovedBoxPoint(ViewRect box, int index)
        {
            var centred = new ViewRect(-box.Width / 2, -box.Height / 2, box.Width / 2, box.Height / 2);
            var start = LabelGeometry.BoxPoints(centred)[Math.Clamp(index, 0, 7)];
            return LabelGeometry.NearestBoxPoint(centred, Apply(start.X, start.Y));
        }
        switch (markup)
        {
            case TextMarkup text:
                var box = LabelGeometry.Frame(text, page);
                text.TextPosition = Level(text.TextPosition, box, text.Rotation);
                text.Leaders = [.. text.Leaders.Select(leader => leader with { Start = MovedBoxPoint(box, leader.Start) })];
                break;
            case CloudMarkup { TextPosition: { } tag } cloud:
                var label = LabelGeometry.TagBox(cloud, page);
                cloud.TextPosition = Level(tag, label, cloud.TagRotation);
                if (cloud.LeaderStart is { } picked) cloud.LeaderStart = MovedBoxPoint(label, picked);
                cloud.Leaders = [.. cloud.Leaders.Select(leader => leader with { Start = MovedBoxPoint(label, leader.Start) })];
                break;
        }
    }

    static bool IsQuarterTurn(double degrees) => Math.Abs(degrees / 90 - Math.Round(degrees / 90)) < 1e-9;

    /// <summary>
    /// The markup's extent as seen, for lining markups up: its points, with the text's box, a circle's round and a placed
    /// sheet's visible part.
    /// </summary>
    // shortcut: line widths, arrow heads and a dimension's offset line aren't counted; add them if aligned edges look off.
    public static ViewRect Extent(Markup markup, PageGeometry page)
    {
        switch (markup)
        {
            case CadCircleMarkup circle:
                var center = page.ToView(circle.Center);
                return new(center.X - circle.Radius, center.Y - circle.Radius, center.X + circle.Radius, center.Y + circle.Radius);
            case PlacedSheetMarkup sheet:
                return sheet.Visible(page);
        }
        if (markup is TextMarkup text) return ViewRect.Around(LabelGeometry.Corners(LabelGeometry.Frame(text, page), text.Rotation)); // its box only: lined up, the text moves and its leader stays on what it points at
        var points = new List<ViewPoint>();
        markup.Map(point => { points.Add(page.ToView(point)); return point; }); // every point the markup has, left where it is
        switch (markup)
        {
            case CloudMarkup { TextPosition: { } tag } cloud:
                points.AddRange(LabelGeometry.Corners(LabelGeometry.TagBox(cloud, page), cloud.TagRotation));
                break;
        }
        return ViewRect.Around(points);
    }

    /// <summary>
    /// How far each box moves (view space) to line up: on the left, middle or right of them all together (top, middle or
    /// bottom), or spread with equal gaps between, the outermost two staying put. In the order given.
    /// </summary>
    public static (double X, double Y)[] AlignSteps(IReadOnlyList<ViewRect> boxes, Alignment how)
    {
        var steps = new (double X, double Y)[boxes.Count];
        if (boxes.Count < 2) return steps;
        if (how is Alignment.SpreadAcross or Alignment.SpreadDown)
        {
            bool across = how == Alignment.SpreadAcross;
            double Start(ViewRect box) => across ? box.Left : box.Top;
            double Size(ViewRect box) => across ? box.Width : box.Height;
            var order = Enumerable.Range(0, boxes.Count).OrderBy(i => Start(boxes[i]) + Size(boxes[i]) / 2).ToList();
            var (first, last) = (boxes[order[0]], boxes[order[^1]]);
            double gap = (Start(last) + Size(last) - Start(first) - boxes.Sum(Size)) / (boxes.Count - 1);
            double at = Start(first);
            foreach (int i in order)
            {
                double step = at - Start(boxes[i]);
                steps[i] = across ? (step, 0) : (0, step);
                at += Size(boxes[i]) + gap;
            }
            return steps;
        }
        var all = ViewRect.Around(boxes.SelectMany(box => box.Corners()));
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            steps[i] = how switch
            {
                Alignment.Left => (all.Left - box.Left, 0),
                Alignment.Centre => ((all.Left + all.Right - box.Left - box.Right) / 2, 0),
                Alignment.Right => (all.Right - box.Right, 0),
                Alignment.Top => (0, all.Top - box.Top),
                Alignment.Middle => (0, (all.Top + all.Bottom - box.Top - box.Bottom) / 2),
                _ => (0, all.Bottom - box.Bottom),
            };
        }
        return steps;
    }
}

/// <summary>How the align commands line the selected markups up. The two spreads leave equal gaps between them.</summary>
public enum Alignment { Left, Centre, Right, Top, Middle, Bottom, SpreadAcross, SpreadDown }
