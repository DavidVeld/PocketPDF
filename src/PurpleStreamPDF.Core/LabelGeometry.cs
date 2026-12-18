namespace PurpleStreamPDF.Core;

/// <summary>Layout of text labels and callout leaders, shared by the screen and the PDF writer so both look the same.</summary>
public static class LabelGeometry
{
    /// <summary>Line weight a new leader starts at, in points, whatever weight is picked for other markups.</summary>
    public const double LeaderWidth = 0.5;

    /// <summary>Space between a callout's border and its text, in points.</summary>
    public const double CalloutPadding = 3;

    /// <summary>Distance from the outer edge of the box to the text. Plain text has no border or padding.</summary>
    public static double TextInset(bool hasBorder, double lineWidth) => hasBorder ? CalloutPadding + lineWidth : 0;

    /// <summary>Outer box of a label, border included.</summary>
    public static ViewRect Box(ViewPoint topLeft, string text, double fontSize, bool hasBorder, double lineWidth, string? font = null)
    {
        var (textWidth, textHeight) = TextLayout.Measure(text, fontSize, font);
        double inset = TextInset(hasBorder, lineWidth);
        return new(topLeft.X, topLeft.Y, topLeft.X + textWidth + 2 * inset, topLeft.Y + textHeight + 2 * inset);
    }

    /// <summary>A text's box as seen: its dragged size, grown to fit the text and its padding if that is bigger.</summary>
    public static ViewRect Frame(TextMarkup text, PageGeometry page)
    {
        var topLeft = page.ToView(text.TextPosition);
        var fit = Box(topLeft, text.Text, text.FontSize, text.HasBorder, text.LineWidth, text.Font);
        return fit with { Right = Math.Max(fit.Right, topLeft.X + (text.BoxWidth ?? 0)), Bottom = Math.Max(fit.Bottom, topLeft.Y + (text.BoxHeight ?? 0)) };
    }

    /// <summary>The width a dragged text box's lines are centred or right-aligned in, inside its padding; null for a box that fits the text, whose lines line up with the widest.</summary>
    public static double? AlignWidth(TextMarkup text, PageGeometry page) =>
        text.BoxWidth == null ? null : Frame(text, page).Width - 2 * TextInset(text.HasBorder, text.LineWidth);

    /// <summary>
    /// How far below the top of a text's box, inside its padding, its lines start: nothing when top-aligned or when the box
    /// fits the text; half the room to spare when in the middle; all of it at the bottom.
    /// </summary>
    public static double TextDrop(TextMarkup text, PageGeometry page) =>
        Drop(Frame(text, page).Height - 2 * TextInset(text.HasBorder, text.LineWidth), text.Text, text.FontSize, text.Font, text.VerticalAlign);

    /// <summary>How far below the top of a callout's box its lines start, as <see cref="TextDrop(TextMarkup, PageGeometry)"/>.</summary>
    public static double TextDrop(CloudMarkup cloud, PageGeometry page) => Drop(TagBox(cloud, page).Height, cloud.Text, cloud.FontSize, cloud.Font, cloud.VerticalAlign);

    static double Drop(double room, string text, double fontSize, string? font, TextVerticalAlign align) =>
        Math.Max(0, room - TextLayout.Measure(text, fontSize, font).Height) * align switch { TextVerticalAlign.Middle => 0.5, TextVerticalAlign.Bottom => 1, _ => 0 };

    /// <summary>The width a callout's lines are centred or right-aligned in: its box's, when set; null when it fits the text.</summary>
    public static double? AlignWidth(CloudMarkup cloud, PageGeometry page) => cloud.TagWidth == null ? null : TagBox(cloud, page).Width;

    /// <summary>How far a text's or callout's box is turned (see <see cref="TextMarkup.Rotation"/>); 0 for other markups.</summary>
    public static double Rotation(Markup markup) => markup switch { TextMarkup text => text.Rotation, CloudMarkup cloud => cloud.TagRotation, _ => 0 };

    /// <summary><paramref name="point"/> of <paramref name="box"/> where it is seen with the box turned <paramref name="degrees"/> anticlockwise about its top-left corner.</summary>
    public static ViewPoint Turned(ViewPoint point, ViewRect box, double degrees)
    {
        if (degrees == 0) return point;
        double radians = degrees * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians), dx = point.X - box.Left, dy = point.Y - box.Top;
        return new(box.Left + dx * cos + dy * sin, box.Top - dx * sin + dy * cos); // y runs down the screen
    }

    /// <summary>The box's corners as seen, turned <paramref name="degrees"/>, clockwise from the top left.</summary>
    public static ViewPoint[] Corners(ViewRect box, double degrees) => [.. box.Corners().Select(corner => Turned(corner, box, degrees))];

    /// <summary>
    /// The line a text box's border is drawn along, unturned: for a solid, dashed or dash-dot border the middle of its stroke,
    /// so the stroke's outer edge sits on the box, as a solid one always has; for a cloud the box itself, its bumps bulging out.
    /// </summary>
    public static ViewPoint[] BorderLine(ViewRect frame, AreaLineStyle style, double lineWidth) =>
        style == AreaLineStyle.Cloud ? frame.Corners() : frame.Inflate(-lineWidth / 2).Corners();

    /// <summary>The box's middle as seen, turned <paramref name="degrees"/>.</summary>
    public static ViewPoint Centre(ViewRect box, double degrees) => Turned(new((box.Left + box.Right) / 2, (box.Top + box.Bottom) / 2), box, degrees);

    /// <summary>The eight points a leader can start at: the corners and side middles, clockwise from the top left, the box turned <paramref name="degrees"/>.</summary>
    public static ViewPoint[] BoxPoints(ViewRect box, double degrees = 0)
    {
        double midX = (box.Left + box.Right) / 2, midY = (box.Top + box.Bottom) / 2;
        return [.. new ViewPoint[] { new(box.Left, box.Top), new(midX, box.Top), new(box.Right, box.Top), new(box.Right, midY),
            new(box.Right, box.Bottom), new(midX, box.Bottom), new(box.Left, box.Bottom), new(box.Left, midY) }.Select(point => Turned(point, box, degrees))];
    }

    /// <summary>Which of <see cref="BoxPoints"/> is closest to <paramref name="point"/>.</summary>
    public static int NearestBoxPoint(ViewRect box, ViewPoint point, double degrees = 0) =>
        BoxPoints(box, degrees).Select((corner, index) => (CloudGeometry.Distance(corner, point), index)).Min().index;

    /// <summary>
    /// A leader's break point pulled level with or plumb over its start or tip when within <paramref name="reach"/> (the nearer
    /// of the two on each axis), so its legs run square. Both at once land it on the corner of an L.
    /// </summary>
    public static ViewPoint SquaredKnee(ViewPoint at, ViewPoint start, ViewPoint tip, double reach)
    {
        static double Pull(double value, double a, double b, double reach) =>
            Math.Abs(value - a) <= Math.Min(reach, Math.Abs(value - b)) ? a : Math.Abs(value - b) <= reach ? b : value;
        return new(Pull(at.X, start.X, tip.X, reach), Pull(at.Y, start.Y, tip.Y, reach));
    }

    /// <summary>A leader from a point of <paramref name="box"/> through its break point (if bent) to its tip.</summary>
    public static ViewPoint[] Leader(ViewRect box, TextLeader leader, PageGeometry page, double degrees = 0) =>
        [BoxPoints(box, degrees)[Math.Clamp(leader.Start, 0, 7)], .. leader.Knee is { } knee ? [page.ToView(knee)] : Array.Empty<ViewPoint>(), page.ToView(leader.Tip)];

    /// <summary>One of a text's leaders, as <see cref="Leader(ViewRect, TextLeader, PageGeometry)"/> from its box.</summary>
    public static ViewPoint[] Leader(TextMarkup text, TextLeader leader, PageGeometry page) => Leader(Frame(text, page), leader, page, text.Rotation);

    /// <summary>All of a text's leaders, each as <see cref="Leader(TextMarkup, TextLeader, PageGeometry)"/>.</summary>
    public static List<ViewPoint[]> Leaders(TextMarkup text, PageGeometry page) => [.. text.Leaders.Select(leader => Leader(text, leader, page))];

    /// <summary>A cloud tag's box round its text, as wide and tall as its set size if that is bigger.</summary>
    public static ViewRect TagBox(CloudMarkup cloud, PageGeometry page)
    {
        var fit = Box(page.ToView(cloud.TextPosition ?? default), cloud.Text, cloud.FontSize, hasBorder: false, cloud.LineWidth, cloud.Font);
        return fit with { Right = Math.Max(fit.Right, fit.Left + (cloud.TagWidth ?? 0)), Bottom = Math.Max(fit.Bottom, fit.Top + (cloud.TagHeight ?? 0)) };
    }

    /// <summary>All of a callout's leaders: the one to its area (<see cref="CloudLeader"/>) first, then its further ones from its box.</summary>
    public static List<ViewPoint[]> CloudLeaders(CloudMarkup cloud, PageGeometry page, IReadOnlyList<ViewPoint> outline) =>
        [CloudLeader(cloud, page, outline), .. cloud.Leaders.Select(leader => Leader(TagBox(cloud, page), leader, page, cloud.TagRotation))];

    /// <summary>
    /// A cloud tag's leader: from the box point picked (or the one nearest the area), through its break point if bent, to
    /// the point on the area's <paramref name="outline"/> nearest its dragged tip, else the break point (or the start; unpicked, the box's middle).
    /// </summary>
    public static ViewPoint[] CloudLeader(CloudMarkup cloud, PageGeometry page, IReadOnlyList<ViewPoint> outline)
    {
        var box = TagBox(cloud, page);
        var points = BoxPoints(box, cloud.TagRotation);
        ViewPoint? knee = cloud.Knee is { } bend ? page.ToView(bend) : null;
        var aim = cloud.Tip is { } tip ? page.ToView(tip) : knee ?? (cloud.LeaderStart is { } picked ? points[Math.Clamp(picked, 0, 7)] : Centre(box, cloud.TagRotation));
        var (_, onCloud) = CloudGeometry.NearestPointOnEdges(outline, aim);
        var start = points[cloud.LeaderStart is { } index ? Math.Clamp(index, 0, 7) : NearestBoxPoint(box, knee ?? onCloud, cloud.TagRotation)];
        return knee is { } k ? [start, k, onCloud] : [start, onCloud];
    }

    /// <summary>Radius of the filled dot a leader can end in: about as big as an arrow head is wide.</summary>
    public static double DotRadius(double lineWidth) => 1.5 + lineWidth;

    /// <summary>
    /// The oblique stroke a line can end in at <paramref name="tip"/>, 45° to the line: "/" on a level line, from either side,
    /// so both ends of a dimension line slant the same way.
    /// </summary>
    public static (ViewPoint A, ViewPoint B) Tick(ViewPoint from, ViewPoint tip, double lineWidth)
    {
        double distance = CloudGeometry.Distance(from, tip), half = 2 + 1.5 * lineWidth; // 3.5 at 1 pt, as the dimension ticks were
        if (distance < 0.001) return (tip, tip);
        double dx = (tip.X - from.X) / distance, dy = (tip.Y - from.Y) / distance;
        double tx = (dx + dy) / Math.Sqrt(2) * half, ty = (dy - dx) / Math.Sqrt(2) * half;
        return (new(tip.X - tx, tip.Y - ty), new(tip.X + tx, tip.Y + ty));
    }

    /// <summary>The three corners of a filled arrow head at the tip of a leader.</summary>
    static double ArrowLength(double lineWidth) => 4 + 3 * lineWidth;

    /// <summary>
    /// Where a line ending in an arrow at <paramref name="tip"/> stops: inside the head, where it is wider than the line,
    /// so the line's square end can't stick out past the point.
    /// </summary>
    public static ViewPoint ArrowLineEnd(ViewPoint leaderStart, ViewPoint tip, double lineWidth)
    {
        double distance = CloudGeometry.Distance(leaderStart, tip);
        if (distance < 0.001) return tip;
        double back = Math.Min(0.8 * ArrowLength(lineWidth), distance);
        return new(tip.X - (tip.X - leaderStart.X) / distance * back, tip.Y - (tip.Y - leaderStart.Y) / distance * back);
    }

    public static ViewPoint[] ArrowHead(ViewPoint leaderStart, ViewPoint tip, double lineWidth)
    {
        double length = ArrowLength(lineWidth), halfWidth = length / 3;
        double distance = CloudGeometry.Distance(leaderStart, tip);
        if (distance < 0.001) distance = 1;
        double directionX = (tip.X - leaderStart.X) / distance, directionY = (tip.Y - leaderStart.Y) / distance;
        double baseX = tip.X - directionX * length, baseY = tip.Y - directionY * length;
        return
        [
            tip,
            new(baseX - directionY * halfWidth, baseY + directionX * halfWidth),
            new(baseX + directionY * halfWidth, baseY - directionX * halfWidth),
        ];
    }
}
