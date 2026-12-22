namespace PurpleStreamPDF.Core;

/// <summary>
/// Offset, trim, region finding and hatching for the CAD tools, in PDF space (the page's own units, so lengths are
/// true whatever the page rotation). Lines and circles are edges; hatches are not.
/// </summary>
public static class CadGeometry
{
    /// <summary>A circle is handled as this many-sided polygon: under 0.1% off its radius.</summary>
    public const int CircleSides = 96;

    const double Epsilon = 1e-6;
    const int MaxHatchLines = 20_000;

    /// <summary>The entity as a path of points, or null for a hatch (not an edge).</summary>
    public static (List<PdfPoint> Points, bool Closed)? PathOf(CadMarkup markup) => markup switch
    {
        CadLineMarkup line => (line.Points, line.Closed),
        CadCircleMarkup circle => (Enumerable.Range(0, CircleSides)
            .Select(i => 2 * Math.PI * i / CircleSides)
            .Select(angle => new PdfPoint(circle.Center.X + circle.Radius * Math.Cos(angle), circle.Center.Y + circle.Radius * Math.Sin(angle)))
            .ToList(), true),
        _ => null,
    };

    /// <summary>How far a point is from the entity's line work; infinite for a hatch.</summary>
    public static double DistanceTo(CadMarkup markup, PdfPoint point)
    {
        if (markup is CadCircleMarkup circle) return Math.Abs(Distance(circle.Center, point) - circle.Radius);
        if (PathOf(markup) is not var (points, closed)) return double.PositiveInfinity;
        return Segments(points, closed).Select(segment => Distance(point, Nearest(segment.A, segment.B, point))).DefaultIfEmpty(double.PositiveInfinity).Min();
    }

    // ---- Offset -------------------------------------------------------------------------------

    /// <summary>
    /// A copy <paramref name="distance"/> away on the side of <paramref name="side"/>: a parallel line or polyline
    /// (corners mitred), or a bigger or smaller circle. Null if there's no such copy (a circle shrunk to nothing).
    /// </summary>
    public static CadMarkup? Offset(CadMarkup markup, double distance, PdfPoint side)
    {
        if (markup is CadCircleMarkup circle)
        {
            double radius = Distance(circle.Center, side) >= circle.Radius ? circle.Radius + distance : circle.Radius - distance;
            if (radius <= Epsilon) return null;
            var bigger = (CadCircleMarkup)circle.CopyMapped(point => point);
            bigger.Radius = radius;
            return bigger;
        }
        if (markup is not CadLineMarkup line) return null;
        var points = WithoutRepeats(line.Points, line.Closed);
        if (points.Count < 2) return null;
        var segments = Segments(points, line.Closed).ToList();

        // Every segment runs the same way along the path, so "left of the nearest segment" is the side for all of them.
        var nearest = segments.MinBy(segment => Distance(side, Nearest(segment.A, segment.B, side)));
        double sign = Math.Sign(Cross(nearest.A, nearest.B, side));
        if (sign == 0) return null;
        var shifted = segments.Select(segment =>
        {
            double length = Distance(segment.A, segment.B);
            double nx = -(segment.B.Y - segment.A.Y) / length * sign * distance, ny = (segment.B.X - segment.A.X) / length * sign * distance;
            return (A: new PdfPoint(segment.A.X + nx, segment.A.Y + ny), B: new PdfPoint(segment.B.X + nx, segment.B.Y + ny));
        }).ToList();

        var corners = new List<PdfPoint>();
        int count = shifted.Count;
        for (int i = 0; i < count; i++)
        {
            if (i == 0 && !line.Closed)
            {
                corners.Add(shifted[0].A);
                continue;
            }
            var (before, after) = (shifted[(i - 1 + count) % count], shifted[i]);
            corners.Add(LineCrossing(before.A, before.B, after.A, after.B) ?? after.A); // in line: the corner is just the start
        }
        if (!line.Closed) corners.Add(shifted[^1].B);
        var copy = (CadLineMarkup)line.CopyMapped(point => point);
        copy.Points = corners;
        return copy;
    }

    // ---- Trim ---------------------------------------------------------------------------------

    /// <summary>
    /// Cuts out the part of <paramref name="target"/> around <paramref name="pick"/> up to the nearest crossings with
    /// <paramref name="cutters"/> on either side, or for a polyline its own corners and self-crossings. Returns what is
    /// left of it (empty: a line or circle that nothing crosses is deleted), or null when it can't be trimmed there (a
    /// circle crossed once).
    /// A trimmed circle comes back as an open polyline arc.
    /// </summary>
    public static List<CadMarkup>? Trim(CadMarkup target, IEnumerable<CadMarkup> cutters, PdfPoint pick)
    {
        if (PathOf(target) == null) return null;
        if (TrimCuts(target, cutters) is not var (path, cuts, closed) || cuts.Count == 0) return [];
        double at = path.Project(pick);

        var pieces = new List<List<PdfPoint>>();
        if (closed)
        {
            if (cuts.Count < 2) return null;
            double after = cuts.FirstOrDefault(cut => cut > at, cuts[0]);
            double before = cuts.LastOrDefault(cut => cut < at, cuts[^1]);
            pieces.Add(path.Between(after, before));
        }
        else
        {
            if (cuts.LastOrDefault(cut => cut < at, -1) is var before and >= 0) pieces.Add(path.Between(0, before));
            if (cuts.FirstOrDefault(cut => cut > at, -1) is var after and >= 0) pieces.Add(path.Between(after, path.Length));
        }
        return pieces.Where(piece => piece.Count >= 2).Select(CadMarkup (piece) =>
        {
            // What is left of a line is still that line: the same style, layer and so on, and its author's.
            var rest = target is CadLineMarkup line ? (CadLineMarkup)line.CopyMapped(point => point, keepAuthor: true) : new CadLineMarkup
            {
                Color = target.Color, LineWidth = target.LineWidth, Layer = target.Layer, Subject = target.Subject, Author = target.Author, Created = target.Created,
            };
            (rest.Points, rest.Closed) = (piece, false);
            return rest;
        }).ToList();
    }

    /// <summary>
    /// The piece <see cref="Trim"/> would cut away at <paramref name="pick"/>, to show before the click: the whole line or
    /// circle when nothing crosses it. Null when it can't be trimmed there.
    /// </summary>
    public static List<PdfPoint>? TrimmedAway(CadMarkup target, IEnumerable<CadMarkup> cutters, PdfPoint pick)
    {
        if (TrimCuts(target, cutters) is not var (path, cuts, closed)) return null;
        if (cuts.Count == 0) return path.Between(0, path.Length);
        double at = path.Project(pick);
        if (closed && cuts.Count < 2) return null;
        return closed
            ? path.Between(cuts.LastOrDefault(cut => cut < at, cuts[^1]), cuts.FirstOrDefault(cut => cut > at, cuts[0]))
            : path.Between(cuts.LastOrDefault(cut => cut < at, 0), cuts.FirstOrDefault(cut => cut > at, path.Length));
    }

    /// <summary>Where <paramref name="target"/> is cut, as distances along its path, in order: see <see cref="Trim"/>. Null for a hatch or a line of one point.</summary>
    static (PathMeasure Path, List<double> Cuts, bool Closed)? TrimCuts(CadMarkup target, IEnumerable<CadMarkup> cutters)
    {
        if (PathOf(target) is not var (rawPoints, closed)) return null;
        var points = WithoutRepeats(rawPoints, closed);
        if (points.Count < 2) return null;
        var path = new PathMeasure(points, closed);

        var cuts = new List<double>();
        var targetSegments = Segments(points, closed).ToList();
        foreach (var cutter in cutters)
        {
            if (cutter == target || PathOf(cutter) is not var (cutterPoints, cutterClosed)) continue;
            foreach (var other in Segments(cutterPoints, cutterClosed))
                for (int i = 0; i < targetSegments.Count; i++)
                    if (SegmentCrossing(targetSegments[i].A, targetSegments[i].B, other.A, other.B) is (double t, _))
                        cuts.Add(path.Start[i] + t * (path.Start[i + 1] - path.Start[i]));
        }
        if (target is CadLineMarkup)
        {
            // A polyline is also cut at its own corners and where it crosses itself, so a click takes out one side of a rectangle.
            cuts.AddRange(path.Start);
            for (int i = 0; i < targetSegments.Count; i++)
                for (int j = i + 2; j < targetSegments.Count; j++) // neighbours only meet at a corner, already a cut
                    if (SegmentCrossing(targetSegments[i].A, targetSegments[i].B, targetSegments[j].A, targetSegments[j].B) is var (t, u))
                    {
                        cuts.Add(path.Start[i] + t * (path.Start[i + 1] - path.Start[i]));
                        cuts.Add(path.Start[j] + u * (path.Start[j + 1] - path.Start[j]));
                    }
        }
        if (!closed) cuts.RemoveAll(cut => cut < Epsilon || cut > path.Length - Epsilon); // a line ending on another isn't cut there
        else cuts = cuts.Select(cut => cut > path.Length - Epsilon ? 0 : cut).ToList(); // the end of a closed path is its start
        cuts = cuts.Order().Aggregate(new List<double>(), (unique, cut) =>
        {
            if (unique.Count == 0 || cut - unique[^1] > Epsilon) unique.Add(cut);
            return unique;
        });
        return (path, cuts, closed);
    }

    // ---- Fillet and chamfer -------------------------------------------------------------------

    /// <summary>The two lines' new points after <see cref="Corner"/>, and the arc or bevel it adds between them (none for a sharp corner).</summary>
    public sealed record CornerResult(List<PdfPoint> First, List<PdfPoint> Second, CadLineMarkup? Joint);

    /// <summary>
    /// Joins two open CAD lines at a corner: each is cut back or run on to where they meet, keeping the side
    /// <paramref name="pickFirst"/> and <paramref name="pickSecond"/> are on, then the corner is rounded off with an arc of
    /// radius <paramref name="distance"/>, or with <paramref name="chamfer"/> cut off <paramref name="distance"/> along each
    /// line. A distance of 0 leaves a sharp corner. On a polyline the pick must be on its first or last segment. Null when
    /// the lines are parallel, not open lines, picked on a middle segment, or too short for the distance.
    /// Two neighbouring segments of one polyline (open or closed) round off the corner between them instead: see <see cref="InnerCorner"/>.
    /// </summary>
    public static CornerResult? Corner(CadMarkup first, PdfPoint pickFirst, CadMarkup second, PdfPoint pickSecond, double distance, bool chamfer)
    {
        if (first == second) return first is CadLineMarkup line && distance >= 0 ? InnerCorner(line, pickFirst, pickSecond, distance, chamfer) : null;
        if (first is not CadLineMarkup { Closed: false } a || second is not CadLineMarkup { Closed: false } b || distance < 0) return null;
        var (pointsA, pointsB) = (WithoutRepeats(a.Points, closed: false), WithoutRepeats(b.Points, closed: false));
        if (pointsA.Count < 2 || pointsB.Count < 2) return null;
        int segmentA = NearestSegment(pointsA, pickFirst), segmentB = NearestSegment(pointsB, pickSecond);
        if (LineCrossing(pointsA[segmentA], pointsA[segmentA + 1], pointsB[segmentB], pointsB[segmentB + 1]) is not { } corner) return null;

        // Each line's direction away from the corner, towards its pick: the side kept.
        (double X, double Y)? Away(List<PdfPoint> points, int segment, PdfPoint pick)
        {
            var (from, to) = (points[segment], points[segment + 1]);
            double length = Distance(from, to), ux = (to.X - from.X) / length, uy = (to.Y - from.Y) / length;
            double along = (pick.X - corner.X) * ux + (pick.Y - corner.Y) * uy;
            return Math.Abs(along) < Epsilon ? null : along > 0 ? (ux, uy) : (-ux, -uy);
        }
        if (Away(pointsA, segmentA, pickFirst) is not var (ax, ay) || Away(pointsB, segmentB, pickSecond) is not var (bx, by)) return null;
        double angle = Math.Acos(Math.Clamp(ax * bx + ay * by, -1, 1));
        if (angle < 1e-6 || angle > Math.PI - 1e-6) return null; // in line: no corner

        double reach = distance == 0 ? 0 : chamfer ? distance : distance / Math.Tan(angle / 2); // from the corner along each line
        var ends = (A: new PdfPoint(corner.X + ax * reach, corner.Y + ay * reach), B: new PdfPoint(corner.X + bx * reach, corner.Y + by * reach));
        if (Ended(pointsA, segmentA, ax, ay, ends.A) is not { } newA || Ended(pointsB, segmentB, bx, by, ends.B) is not { } newB) return null;

        CadLineMarkup? joint = null;
        if (reach > Epsilon)
        {
            joint = (CadLineMarkup)a.CopyMapped(point => point);
            joint.Points = chamfer ? [ends.A, ends.B] : Arc(corner, (ax, ay), (bx, by), angle, distance, ends.A, ends.B);
        }
        return new(newA, newB, joint);

        // The line's points with its end on the corner's side moved to `end`; null if that would leave nothing on the kept side.
        List<PdfPoint>? Ended(List<PdfPoint> points, int segment, double ux, double uy, PdfPoint end)
        {
            double Along(PdfPoint point) => (point.X - corner.X) * ux + (point.Y - corner.Y) * uy;
            int last = points.Count - 1;
            // The end of the line the picked segment holds; a two-point line's end nearer the corner, or past it.
            int moved = segment == 0 && segment == last - 1 ? (Along(points[0]) <= Along(points[last]) ? 0 : last)
                : segment == 0 ? 0 : segment == last - 1 ? last : -1;
            if (moved < 0) return null;
            int kept = moved == 0 ? 1 : last - 1;
            if (Along(points[kept]) <= reach + Epsilon) return null;
            return new List<PdfPoint>(points) { [moved] = end };
        }
    }

    /// <summary>The fillet's arc from where it meets the first line to the second, round the corner's inside.</summary>
    static List<PdfPoint> Arc(PdfPoint corner, (double X, double Y) first, (double X, double Y) second, double angle, double radius, PdfPoint from, PdfPoint to)
    {
        double bx = first.X + second.X, by = first.Y + second.Y, length = Math.Sqrt(bx * bx + by * by);
        double toCenter = radius / Math.Sin(angle / 2);
        var center = new PdfPoint(corner.X + bx / length * toCenter, corner.Y + by / length * toCenter);
        double start = Math.Atan2(from.Y - center.Y, from.X - center.X), end = Math.Atan2(to.Y - center.Y, to.X - center.X);
        double sweep = Math.IEEERemainder(end - start, 2 * Math.PI); // the short way: a fillet's arc is under a half turn
        int pieces = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (2 * Math.PI / CircleSides)));
        var points = Enumerable.Range(0, pieces + 1)
            .Select(i => new PdfPoint(center.X + radius * Math.Cos(start + sweep * i / pieces), center.Y + radius * Math.Sin(start + sweep * i / pieces))).ToList();
        (points[0], points[^1]) = (from, to); // exactly on the lines' new ends
        return points;
    }

    /// <summary>
    /// The corner between the two neighbouring segments of <paramref name="line"/> picked, rounded or cut off: the arc
    /// (as short straight pieces, the way trimmed circles and fillets between lines are kept) or bevel goes into the
    /// polyline's points in place of the corner point, so it stays one polyline. Both of the result's lists are its new
    /// points; no joint. Null when the segments aren't neighbours, run in line, or are too short for the distance.
    /// </summary>
    static CornerResult? InnerCorner(CadLineMarkup line, PdfPoint pickFirst, PdfPoint pickSecond, double distance, bool chamfer)
    {
        var points = WithoutRepeats(line.Points, line.Closed);
        int count = points.Count;
        if (count < 3) return null;
        int segmentA = NearestSegment(points, pickFirst, line.Closed), segmentB = NearestSegment(points, pickSecond, line.Closed);
        // Segment i runs from point i to point i + 1 (on a closed polyline the last runs back to point 0).
        int vertex = (segmentA + 1) % count == segmentB ? segmentB : (segmentB + 1) % count == segmentA ? segmentA : -1;
        if (vertex < 0) return null;
        var (before, corner, after) = (points[(vertex - 1 + count) % count], points[vertex], points[(vertex + 1) % count]);
        var (lengthA, lengthB) = (Distance(corner, before), Distance(corner, after));
        var (ax, ay, bx, by) = ((before.X - corner.X) / lengthA, (before.Y - corner.Y) / lengthA, (after.X - corner.X) / lengthB, (after.Y - corner.Y) / lengthB);
        double angle = Math.Acos(Math.Clamp(ax * bx + ay * by, -1, 1));
        if (angle < 1e-6 || angle > Math.PI - 1e-6) return null; // in line: no corner

        double reach = distance == 0 ? 0 : chamfer ? distance : distance / Math.Tan(angle / 2);
        if (reach + Epsilon >= Math.Min(lengthA, lengthB)) return null;
        if (reach <= Epsilon) return new(points, points, null); // already sharp
        var (endA, endB) = (new PdfPoint(corner.X + ax * reach, corner.Y + ay * reach), new PdfPoint(corner.X + bx * reach, corner.Y + by * reach));
        List<PdfPoint> joint = chamfer ? [endA, endB] : Arc(corner, (ax, ay), (bx, by), angle, distance, endA, endB);
        var result = new List<PdfPoint>(points);
        result.RemoveAt(vertex);
        result.InsertRange(vertex, joint);
        return new(result, result, null);
    }

    static int NearestSegment(List<PdfPoint> points, PdfPoint pick, bool closed = false) =>
        Enumerable.Range(0, closed ? points.Count : points.Count - 1)
            .MinBy(i => Distance(pick, Nearest(points[i], points[(i + 1) % points.Count], pick)));

    // ---- Explode ------------------------------------------------------------------------------

    /// <summary>
    /// A polyline's segments as separate lines, in order, each keeping its colour, weight, line style, layer and author
    /// (a closed one's closing segment too). Null for a single line, which has nothing to break up.
    /// </summary>
    public static List<CadLineMarkup>? Explode(CadLineMarkup line)
    {
        var points = WithoutRepeats(line.Points, line.Closed);
        int segments = line.Closed ? points.Count : points.Count - 1;
        if (segments < 2) return null;
        return Enumerable.Range(0, segments).Select(i =>
        {
            var piece = (CadLineMarkup)line.CopyMapped(point => point, keepAuthor: true);
            (piece.Points, piece.Closed) = ([points[i], points[(i + 1) % points.Count]], false);
            return piece;
        }).ToList();
    }

    // ---- Extend -------------------------------------------------------------------------------

    /// <summary>
    /// Lengthens the end of an open CAD line nearest <paramref name="pick"/>, straight on, to the first of
    /// <paramref name="boundaries"/> it meets, or to the edge of <paramref name="page"/> if it meets none.
    /// Returns the line's new points; null for a closed shape or circle, or a line already pointing off the page.
    /// </summary>
    public static List<PdfPoint>? Extend(CadMarkup target, IEnumerable<CadMarkup> boundaries, PdfPoint pick, PdfRect page)
    {
        if (target is not CadLineMarkup { Closed: false } line) return null;
        var points = WithoutRepeats(line.Points, closed: false);
        if (points.Count < 2) return null;
        bool atStart = Distance(pick, points[0]) < Distance(pick, points[^1]);
        var (end, before) = atStart ? (points[0], points[1]) : (points[^1], points[^2]);
        double length = Distance(before, end);
        double reach = 4 * (page.Right - page.Left + page.Top - page.Bottom); // past the page from anywhere on it
        var far = new PdfPoint(end.X + (end.X - before.X) / length * reach, end.Y + (end.Y - before.Y) / length * reach);
        var edges = boundaries.Where(boundary => boundary != target).Select(PathOf).OfType<(List<PdfPoint> Points, bool Closed)>()
            .SelectMany(path => Segments(path.Points, path.Closed))
            .Concat(Segments([new(page.Left, page.Bottom), new(page.Right, page.Bottom), new(page.Right, page.Top), new(page.Left, page.Top)], closed: true));
        double nearest = double.PositiveInfinity;
        foreach (var (c, d) in edges)
            if (SegmentCrossing(end, far, c, d) is (double t, _) && t * reach > Epsilon && t < nearest) nearest = t; // not the boundary it ends on
        if (double.IsPositiveInfinity(nearest)) return null;
        var newEnd = new PdfPoint(end.X + (far.X - end.X) * nearest, end.Y + (far.Y - end.Y) * nearest);
        if (atStart) points[0] = newEnd;
        else points[^1] = newEnd;
        return points;
    }

    /// <summary>Where a CAD line or circle crosses the edge of <paramref name="window"/>.</summary>
    public static List<PdfPoint> Crossings(CadMarkup target, PdfRect window)
    {
        if (PathOf(target) is not var (points, closed)) return [];
        var edges = Segments([new(window.Left, window.Bottom), new(window.Right, window.Bottom), new(window.Right, window.Top), new(window.Left, window.Top)], closed: true).ToList();
        var crossings = new List<PdfPoint>();
        foreach (var (a, b) in Segments(points, closed))
            foreach (var (c, d) in edges)
                if (SegmentCrossing(a, b, c, d) is (double t, _)) crossings.Add(new(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y)));
        return crossings;
    }

    /// <summary>Distances along a path, to find points by how far along they are.</summary>
    sealed class PathMeasure
    {
        readonly List<PdfPoint> _points; // closed paths repeat the first point at the end
        readonly bool _closed;
        public readonly List<double> Start = [0];
        public double Length => Start[^1];

        public PathMeasure(List<PdfPoint> points, bool closed)
        {
            _points = closed ? [.. points, points[0]] : points;
            _closed = closed;
            for (int i = 1; i < _points.Count; i++) Start.Add(Start[^1] + Distance(_points[i - 1], _points[i]));
        }

        public PdfPoint PointAt(double along)
        {
            if (_closed) along = ((along % Length) + Length) % Length;
            int i = Math.Clamp(Start.FindLastIndex(start => start <= along), 0, _points.Count - 2);
            double t = Start[i + 1] > Start[i] ? (along - Start[i]) / (Start[i + 1] - Start[i]) : 0;
            return new(_points[i].X + t * (_points[i + 1].X - _points[i].X), _points[i].Y + t * (_points[i + 1].Y - _points[i].Y));
        }

        public double Project(PdfPoint point)
        {
            int best = 0;
            double bestDistance = double.PositiveInfinity, bestAlong = 0;
            for (; best < _points.Count - 1; best++)
            {
                var onSegment = Nearest(_points[best], _points[best + 1], point);
                double distance = Distance(point, onSegment);
                if (distance < bestDistance) (bestDistance, bestAlong) = (distance, Start[best] + Distance(_points[best], onSegment));
            }
            return bestAlong;
        }

        /// <summary>The path from <paramref name="from"/> to <paramref name="to"/>; on a closed path it goes on round past the start if needed.</summary>
        public List<PdfPoint> Between(double from, double to)
        {
            if (_closed && to <= from) to += Length;
            var piece = new List<PdfPoint> { PointAt(from) };
            for (int lap = 0; lap < (_closed ? 2 : 1); lap++)
                for (int i = 0; i < _points.Count - 1; i++)
                    if (Start[i] + lap * Length is var along && along > from + Epsilon && along < to - Epsilon) piece.Add(_points[i]);
            piece.Add(PointAt(to));
            return to - from > Epsilon ? piece : [];
        }
    }

    // ---- Regions and hatching -----------------------------------------------------------------

    /// <summary>
    /// The smallest closed region formed by the edges that holds <paramref name="inside"/>, as a polygon; null if the
    /// point isn't enclosed. Edges are split where they cross, so lines that overshoot still close a region. Separate
    /// shapes inside it (a smaller circle in a circle) are cut out, so a hatch between two rings fills only the ring.
    /// </summary>
    public static List<PdfPoint>? RegionAround(IEnumerable<CadMarkup> edges, PdfPoint inside)
    {
        var segments = edges.Select(PathOf).OfType<(List<PdfPoint> Points, bool Closed)>()
            .SelectMany(path => Segments(path.Points, path.Closed)).Where(segment => Distance(segment.A, segment.B) > Epsilon).ToList();

        // Split every segment where others cross it.
        var splits = segments.Select(segment => new List<(double T, PdfPoint Point)> { (0, segment.A), (1, segment.B) }).ToList();
        for (int i = 0; i < segments.Count; i++)
            for (int j = i + 1; j < segments.Count; j++)
                if (SegmentCrossing(segments[i].A, segments[i].B, segments[j].A, segments[j].B) is var (t, u))
                {
                    var point = new PdfPoint(segments[i].A.X + t * (segments[i].B.X - segments[i].A.X), segments[i].A.Y + t * (segments[i].B.Y - segments[i].A.Y));
                    splits[i].Add((t, point));
                    splits[j].Add((u, point));
                }

        // A graph of the pieces, with nearby points merged into one vertex.
        var vertexOf = new Dictionary<(long, long), int>();
        var vertices = new List<PdfPoint>();
        int VertexAt(PdfPoint point)
        {
            var key = ((long)Math.Round(point.X * 1000), (long)Math.Round(point.Y * 1000));
            if (!vertexOf.TryGetValue(key, out int index))
            {
                vertexOf[key] = index = vertices.Count;
                vertices.Add(point);
            }
            return index;
        }
        var neighbours = new Dictionary<int, HashSet<int>>();
        foreach (var split in splits)
        {
            var ordered = split.OrderBy(item => item.T).Select(item => VertexAt(item.Point)).ToList();
            for (int k = 0; k + 1 < ordered.Count; k++)
            {
                if (ordered[k] == ordered[k + 1]) continue;
                (neighbours.TryGetValue(ordered[k], out var a) ? a : neighbours[ordered[k]] = []).Add(ordered[k + 1]);
                (neighbours.TryGetValue(ordered[k + 1], out var b) ? b : neighbours[ordered[k + 1]] = []).Add(ordered[k]);
            }
        }
        var outgoing = neighbours.ToDictionary(pair => pair.Key, pair => pair.Value
            .OrderBy(to => Math.Atan2(vertices[to].Y - vertices[pair.Key].Y, vertices[to].X - vertices[pair.Key].X)).ToList());

        // Which separate shape (connected group of edges) each vertex belongs to.
        var shapeOf = new Dictionary<int, int>();
        foreach (int seed in neighbours.Keys)
        {
            if (!shapeOf.TryAdd(seed, seed)) continue;
            var stack = new Stack<int>([seed]);
            while (stack.TryPop(out int vertex))
                foreach (int next in neighbours[vertex])
                    if (shapeOf.TryAdd(next, seed)) stack.Push(next);
        }

        // Walk every face, turning as far right as possible at each vertex: bounded faces come out anticlockwise,
        // and each shape's outline as seen from outside comes out clockwise.
        var visited = new HashSet<(int, int)>();
        var faces = new List<(List<PdfPoint> Points, int Shape, double Area)>();
        foreach (var (start, ends) in outgoing)
            foreach (int firstEnd in ends)
            {
                if (visited.Contains((start, firstEnd))) continue;
                var face = new List<PdfPoint>();
                var (from, to) = (start, firstEnd);
                while (visited.Add((from, to)) && face.Count <= vertices.Count * 2)
                {
                    face.Add(vertices[from]);
                    var around = outgoing[to];
                    int back = around.IndexOf(from);
                    (from, to) = (to, around[(back - 1 + around.Count) % around.Count]);
                }
                faces.Add((face, shapeOf[start], SignedArea(face)));
            }

        var best = faces.Where(face => face.Area > Epsilon && Contains(face.Points, inside)).DefaultIfEmpty().MinBy(face => face.Area);
        if (best.Points == null) return null;
        // Islands: other shapes inside the region, cut out as holes. One inside another island already sits in its hole.
        var islands = faces.Where(face => face.Area < -Epsilon && face.Shape != best.Shape && Contains(best.Points, face.Points[0])).ToList();
        islands.RemoveAll(island => islands.Any(other => other.Shape != island.Shape && Contains(other.Points, island.Points[0])));
        return WithHoles(best.Points, islands.Select(island => island.Points));
    }

    /// <summary>
    /// One polygon for an anticlockwise outline with clockwise holes: each hole is joined to the outline by a slit there and
    /// back, so even-odd and non-zero fills both leave it empty. Holes go rightmost first, each slit running right from the
    /// hole to the first edge it meets, which is always one already in the polygon (the outline or a hole joined before).
    /// </summary>
    internal static List<PdfPoint> WithHoles(List<PdfPoint> outline, IEnumerable<List<PdfPoint>> holes)
    {
        var polygon = outline.ToList();
        foreach (var hole in holes.OrderByDescending(hole => hole.Max(point => point.X)))
        {
            int start = hole.IndexOf(hole.MaxBy(point => point.X));
            var from = hole[start];
            int edge = -1;
            double hitX = double.PositiveInfinity;
            for (int i = 0; i < polygon.Count; i++)
            {
                var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Count]);
                if ((a.Y <= from.Y) == (b.Y <= from.Y)) continue;
                double x = a.X + (from.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                if (x >= from.X && x < hitX) (edge, hitX) = (i, x);
            }
            if (edge < 0) continue; // not inside after all: leave it filled rather than break the outline
            var hit = new PdfPoint(hitX, from.Y);
            polygon.InsertRange(edge + 1, [hit, .. hole.Skip(start), .. hole.Take(start), from, hit]);
        }
        return polygon;
    }

    /// <summary>
    /// The lines a hatch is drawn with: one set for lines, a second set square to it for a crosshatch, the line families of
    /// an ANSI pattern (dashed where the pattern is), none for solid.
    /// </summary>
    public static List<(PdfPoint A, PdfPoint B)> HatchStrokes(CadHatchMarkup hatch) => HatchStrokes(hatch.Boundary, hatch.Pattern, hatch.Spacing, hatch.AngleDegrees);

    /// <summary>
    /// For an ANSI pattern <paramref name="spacing"/> scales it (<see cref="CadHatchMarkup.DefaultSpacing"/> is its own size)
    /// and <paramref name="angleDegrees"/> turns it (45 is as the standard draws it).
    /// </summary>
    public static List<(PdfPoint A, PdfPoint B)> HatchStrokes(IReadOnlyList<PdfPoint> boundary, HatchPattern pattern,
        double spacing = CadHatchMarkup.DefaultSpacing, double angleDegrees = 45) => pattern switch
    {
        HatchPattern.Lines => HatchLines(boundary, spacing, angleDegrees),
        HatchPattern.Crosshatch => [.. HatchLines(boundary, spacing, angleDegrees), .. HatchLines(boundary, spacing, angleDegrees + 90)],
        _ when AnsiHatches.TryGetValue(pattern, out var ansi) => [.. ansi.Families.SelectMany(family =>
            PatternLines(boundary, family, spacing / CadHatchMarkup.DefaultSpacing, angleDegrees - 45))],
        _ => [],
    };

    /// <summary>
    /// One family of parallel lines of a hatch pattern, in PDF points at the pattern's own size: the angle of the lines,
    /// a point one of them passes through (where its dashes start), how far each next line's dashes are shifted along it,
    /// the spacing between lines, and the dashes (a dash, a gap as a negative length, 0 a dot), or none for unbroken lines.
    /// </summary>
    public sealed record HatchFamily(double AngleDegrees, double X, double Y, double Shift, double Spacing, double[]? Dashes = null);

    /// <summary>The basic ANSI patterns, by their name and the materials they stand for, as the standard defines them (in inches, 72 points each).</summary>
    public static readonly Dictionary<HatchPattern, (string Name, HatchFamily[] Families)> AnsiHatches = new()
    {
        [HatchPattern.Ansi31] = ("ANSI31 Iron, general", [Family(45, 0, 0, 0, .125)]),
        [HatchPattern.Ansi32] = ("ANSI32 Steel", [Family(45, 0, 0, 0, .375), Family(45, .176776695, 0, 0, .375)]),
        [HatchPattern.Ansi33] = ("ANSI33 Bronze, brass, copper", [Family(45, 0, 0, 0, .25), Family(45, .176776695, 0, 0, .25, .125, -.0625)]),
        [HatchPattern.Ansi34] = ("ANSI34 Rubber, plastic", [Family(45, 0, 0, 0, .75), Family(45, .176776695, 0, 0, .75),
            Family(45, .353553391, 0, 0, .75), Family(45, .530330086, 0, 0, .75)]),
        [HatchPattern.Ansi35] = ("ANSI35 Fire brick", [Family(45, 0, 0, 0, .25), Family(45, .176776695, 0, 0, .25, .3125, -.0625, 0, -.0625)]),
        [HatchPattern.Ansi36] = ("ANSI36 Marble, slate, glass", [Family(45, 0, 0, .21875, .125, .3125, -.0625, 0, -.0625)]),
        [HatchPattern.Ansi37] = ("ANSI37 Lead, zinc, alloys", [Family(45, 0, 0, 0, .125), Family(135, 0, 0, 0, .125)]),
        [HatchPattern.Ansi38] = ("ANSI38 Aluminium", [Family(45, 0, 0, 0, .125), Family(135, 0, 0, .25, .125, .3125, -.1875)]),
    };

    static HatchFamily Family(double angle, double x, double y, double shift, double spacing, params double[] dashes) =>
        new(angle, x * 72, y * 72, shift * 72, spacing * 72, dashes.Length == 0 ? null : [.. dashes.Select(dash => dash * 72)]);

    /// <summary>Parallel lines <paramref name="spacing"/> apart across the polygon, at <paramref name="angleDegrees"/>. Lines sit on a fixed grid, so neighbouring hatches line up.</summary>
    public static List<(PdfPoint A, PdfPoint B)> HatchLines(IReadOnlyList<PdfPoint> boundary, double spacing, double angleDegrees) =>
        PatternLines(boundary, new HatchFamily(angleDegrees, 0, 0, 0, spacing), 1, 0);

    /// <summary>
    /// The lines of one <paramref name="family"/> across the polygon, the pattern <paramref name="scale"/>d and turned by
    /// <paramref name="turnDegrees"/> about the page's origin, so neighbouring hatches line up, dashes too.
    /// </summary>
    public static List<(PdfPoint A, PdfPoint B)> PatternLines(IReadOnlyList<PdfPoint> boundary, HatchFamily family, double scale, double turnDegrees)
    {
        var lines = new List<(PdfPoint, PdfPoint)>();
        double spacing = family.Spacing * scale;
        if (boundary.Count < 3 || spacing <= 0) return lines;
        double turn = turnDegrees * Math.PI / 180, angle = (family.AngleDegrees + turnDegrees) * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
        var origin = new PdfPoint(scale * (family.X * Math.Cos(turn) - family.Y * Math.Sin(turn)), scale * (family.X * Math.Sin(turn) + family.Y * Math.Cos(turn)));
        // Turned by -angle the lines run along x; each one is cut where it crosses the outline.
        var turned = boundary.Select(Turn).ToList();
        var (startX, startY) = Turn(origin);
        double minY = turned.Min(point => point.Y), maxY = turned.Max(point => point.Y);
        double[]? dashes = family.Dashes?.Select(dash => dash * scale).ToArray();
        double period = dashes?.Sum(Math.Abs) ?? 0;
        for (double k = Math.Ceiling((minY - startY) / spacing); startY + k * spacing <= maxY && lines.Count < MaxHatchLines; k++)
        {
            double y = startY + k * spacing;
            var crossings = new List<double>();
            for (int i = 0; i < turned.Count; i++)
            {
                var (a, b) = (turned[i], turned[(i + 1) % turned.Count]);
                if ((a.Y <= y) != (b.Y <= y)) crossings.Add(a.X + (y - a.Y) / (b.Y - a.Y) * (b.X - a.X));
            }
            crossings.Sort();
            for (int i = 0; i + 1 < crossings.Count; i += 2)
            {
                var (from, to) = (crossings[i], crossings[i + 1]);
                if (dashes == null || period <= Epsilon)
                {
                    lines.Add((Unturn(from, y), Unturn(to, y)));
                    continue;
                }
                double lineStart = startX + k * family.Shift * scale; // where this line's dashes start
                for (double x = lineStart + Math.Floor((from - lineStart) / period) * period; x < to && lines.Count < MaxHatchLines;)
                    foreach (double dash in dashes)
                    {
                        double length = dash == 0 ? 0.5 * scale : dash; // a dot, drawn as a short dash so it shows
                        if (length > 0 && Math.Max(x, from) < Math.Min(x + length, to)) lines.Add((Unturn(Math.Max(x, from), y), Unturn(Math.Min(x + length, to), y)));
                        x += Math.Abs(dash);
                    }
            }
        }
        return lines;

        PdfPoint Turn(PdfPoint point) => new(point.X * cos + point.Y * sin, -point.X * sin + point.Y * cos);
        PdfPoint Unturn(double x, double y) => new(x * cos - y * sin, x * sin + y * cos);
    }

    /// <summary>
    /// A CAD entity's length in PDF points (the whole way round a closed one: a closed line, a circle, a hatch's outline)
    /// and, when it's closed, its area in square points. Null for a dimension.
    /// </summary>
    public static (double Length, double? Area)? Size(CadMarkup markup)
    {
        if (markup is CadCircleMarkup circle) return (2 * Math.PI * circle.Radius, Math.PI * circle.Radius * circle.Radius);
        // shortcut: a hatch with holes counts the slits joining them to its outline into its length; strip them if that matters.
        var (points, closed) = markup is CadHatchMarkup hatch ? (hatch.Boundary, true) : PathOf(markup) ?? (new List<PdfPoint>(), false);
        if (points.Count < 2) return null;
        double length = MeasureMarkup.PathLength(points) + (closed ? Distance(points[^1], points[0]) : 0);
        return (length, closed ? Math.Abs(MeasureMarkup.SignedArea(points)) : null);
    }

    /// <summary>
    /// Chains open CAD lines end to end into one polyline. Where two meet, both are cut or stretched
    /// to where they cross, so trimmed ends that overshoot or fall short make a clean corner. The result is closed when
    /// its last end comes back to its first, within <paramref name="tolerance"/> or the widest gap it bridged.
    /// It keeps the first line's colour, weight, line style and layer. Null for fewer than two lines.
    /// </summary>
    public static CadLineMarkup? Join(IReadOnlyList<CadLineMarkup> lines, double tolerance)
    {
        var pieces = lines.Where(line => !line.Closed).Select(line => WithoutRepeats(line.Points.ToList(), false)).Where(points => points.Count >= 2).ToList();
        if (pieces.Count < 2) return null;
        var chain = pieces[0];
        pieces.RemoveAt(0);
        double widestGap = 0;
        while (pieces.Count > 0)
        {
            // The loose end nearest to either end of the chain. Joining at the start is joining at the end of the chain reversed.
            var (piece, atStart, reversed, gap) = pieces.SelectMany(p => new[]
            {
                (p, false, false, Distance(chain[^1], p[0])), (p, false, true, Distance(chain[^1], p[^1])),
                (p, true, false, Distance(chain[0], p[0])), (p, true, true, Distance(chain[0], p[^1])),
            }).MinBy(candidate => candidate.Item4);
            pieces.Remove(piece);
            if (atStart) chain.Reverse();
            if (reversed) piece.Reverse();
            widestGap = Math.Max(widestGap, gap);
            if (Corner(chain[^2], chain[^1], piece[0], piece[1]) is { } corner)
            {
                chain[^1] = corner;
                chain.AddRange(piece.Skip(1));
            }
            else chain.AddRange(piece); // in line: bridged straight
        }
        bool closed = chain.Count >= 3 && Distance(chain[^1], chain[0]) <= Math.Max(tolerance, widestGap) + Epsilon;
        if (closed && Corner(chain[^2], chain[^1], chain[0], chain[1]) is { } closingCorner)
        {
            chain[0] = closingCorner;
            chain.RemoveAt(chain.Count - 1);
        }
        var joined = (CadLineMarkup)lines[0].CopyMapped(point => point);
        (joined.Points, joined.Closed) = (WithoutRepeats(chain, closed), closed);
        return joined;

        // Where the segment ending at b and the one starting at c would meet; null if they run (nearly) in line,
        // which would put the corner far off.
        static PdfPoint? Corner(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d) =>
            LineCrossing(a, b, c, d) is { } point && Distance(point, b) <= Distance(a, b) && Distance(point, c) <= Distance(c, d) ? point : null;
    }

    // ---- Basics -------------------------------------------------------------------------------

    public static IEnumerable<(PdfPoint A, PdfPoint B)> Segments(IReadOnlyList<PdfPoint> points, bool closed)
    {
        for (int i = 0; i + 1 < points.Count; i++) yield return (points[i], points[i + 1]);
        if (closed && points.Count > 2) yield return (points[^1], points[0]);
    }

    static List<PdfPoint> WithoutRepeats(List<PdfPoint> points, bool closed)
    {
        var result = new List<PdfPoint>();
        foreach (var point in points)
            if (result.Count == 0 || Distance(result[^1], point) > Epsilon) result.Add(point);
        if (closed && result.Count > 1 && Distance(result[0], result[^1]) <= Epsilon) result.RemoveAt(result.Count - 1);
        return result;
    }

    public static double Distance(PdfPoint a, PdfPoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    /// <summary>Positive when <paramref name="point"/> is left of a→b (PDF space, y up).</summary>
    static double Cross(PdfPoint a, PdfPoint b, PdfPoint point) => (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);

    static PdfPoint Nearest(PdfPoint a, PdfPoint b, PdfPoint point)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, lengthSquared = dx * dx + dy * dy;
        double t = lengthSquared == 0 ? 0 : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / lengthSquared, 0, 1);
        return new(a.X + t * dx, a.Y + t * dy);
    }

    /// <summary>Where segments a→b and c→d cross, as fractions along each; null if they don't, or run parallel.</summary>
    static (double T, double U)? SegmentCrossing(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d)
    {
        double rx = b.X - a.X, ry = b.Y - a.Y, sx = d.X - c.X, sy = d.Y - c.Y;
        double denominator = rx * sy - ry * sx;
        if (Math.Abs(denominator) < 1e-12) return null;
        double qx = c.X - a.X, qy = c.Y - a.Y;
        double t = (qx * sy - qy * sx) / denominator, u = (qx * ry - qy * rx) / denominator;
        const double tolerance = 1e-9;
        return t >= -tolerance && t <= 1 + tolerance && u >= -tolerance && u <= 1 + tolerance ? (Math.Clamp(t, 0, 1), Math.Clamp(u, 0, 1)) : null;
    }

    /// <summary>Where the endless lines through a→b and c→d cross; null if parallel.</summary>
    static PdfPoint? LineCrossing(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d)
    {
        double rx = b.X - a.X, ry = b.Y - a.Y, sx = d.X - c.X, sy = d.Y - c.Y;
        double denominator = rx * sy - ry * sx;
        if (Math.Abs(denominator) < 1e-9 * Math.Sqrt((rx * rx + ry * ry) * (sx * sx + sy * sy))) return null;
        double t = ((c.X - a.X) * sy - (c.Y - a.Y) * sx) / denominator;
        return new(a.X + t * rx, a.Y + t * ry);
    }

    internal static double SignedArea(IReadOnlyList<PdfPoint> points) =>
        points.Select((point, i) => point.X * points[(i + 1) % points.Count].Y - points[(i + 1) % points.Count].X * point.Y).Sum() / 2;

    /// <summary>Even-odd test: a dead-end line walked out and back crosses twice, so it doesn't count.</summary>
    internal static bool Contains(IReadOnlyList<PdfPoint> polygon, PdfPoint point)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            if ((polygon[i].Y > point.Y) != (polygon[j].Y > point.Y)
                && point.X < (polygon[j].X - polygon[i].X) * (point.Y - polygon[i].Y) / (polygon[j].Y - polygon[i].Y) + polygon[i].X)
                inside = !inside;
        return inside;
    }

    /// <summary>The point at the same distance from <paramref name="origin"/>, turned to the nearest multiple of 30° or 45° (0, 30, 45, 60, 90…).</summary>
    public static ViewPoint RoundedAngle(ViewPoint origin, ViewPoint point)
    {
        double dx = point.X - origin.X, dy = point.Y - origin.Y, length = Math.Sqrt(dx * dx + dy * dy);
        double angle = Math.Atan2(dy, dx) * 180 / Math.PI;
        double by30 = Math.Round(angle / 30) * 30, by45 = Math.Round(angle / 45) * 45;
        double rounded = (Math.Abs(by30 - angle) <= Math.Abs(by45 - angle) ? by30 : by45) * Math.PI / 180;
        return new(origin.X + length * Math.Cos(rounded), origin.Y + length * Math.Sin(rounded));
    }

    /// <summary>The rectangle corner opposite <paramref name="corner"/> with its width and height rounded to whole <paramref name="step"/>s.</summary>
    public static ViewPoint RoundedCorner(ViewPoint corner, ViewPoint point, double step) => new(
        corner.X + Math.Round((point.X - corner.X) / step) * step,
        corner.Y + Math.Round((point.Y - corner.Y) / step) * step);
}
