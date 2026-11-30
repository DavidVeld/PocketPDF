namespace PurpleStreamPDF.Core;

/// <summary>
/// Cuts line work out of rectangles, for redaction: what lies inside a rectangle goes, what lies outside stays where it was.
/// </summary>
public static class MaskCutter
{
    /// <summary>The parts of the polylines outside every area, as open polylines.</summary>
    public static List<List<PdfPoint>> CutLines(IEnumerable<List<PdfPoint>> polylines, IReadOnlyList<PdfRect> areas)
    {
        var lines = polylines.ToList();
        foreach (var area in areas) lines = lines.SelectMany(line => CutLine(line, area)).ToList();
        return lines;
    }

    /// <summary>
    /// The parts of the filled rings (closed outlines, the last point not repeated) outside every area. A ring that
    /// reaches into an area is cut into the four bands round it: left, right, below and above. The bands don't overlap,
    /// so filled with the same rule (even-odd or nonzero) the pieces cover what the rings did, less the areas.
    /// </summary>
    public static List<List<PdfPoint>> CutRings(IEnumerable<List<PdfPoint>> rings, IReadOnlyList<PdfRect> areas)
    {
        var result = rings.ToList();
        foreach (var area in areas)
            result = result.SelectMany(ring => Overlaps(PdfRect.Around(ring), area)
                ? Bands(area).Select(band => band.Aggregate(ring, Clip)).Where(piece => piece.Count >= 3)
                : [ring]).ToList();
        return result;
    }

    public static bool Overlaps(PdfRect a, PdfRect b) => a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    public static bool Contains(PdfRect outer, PdfRect inner) =>
        outer.Left <= inner.Left && inner.Right <= outer.Right && outer.Bottom <= inner.Bottom && inner.Top <= outer.Top;

    static IEnumerable<List<PdfPoint>> CutLine(List<PdfPoint> line, PdfRect area)
    {
        var run = new List<PdfPoint>();
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var (a, b) = (line[i], line[i + 1]);
            if (run.Count == 0) run.Add(a);
            if (InsidePart(a, b, area) is not (var enter, var leave))
            {
                run.Add(b);
                continue;
            }
            if (enter > 0) run.Add(Along(a, b, enter));
            if (run.Count > 1) yield return run;
            run = leave < 1 ? [Along(a, b, leave), b] : [];
        }
        if (run.Count > 1) yield return run;
    }

    /// <summary>The stretch of a to b (0 at a, 1 at b) inside the area, by Liang-Barsky; null if it only touches or misses it.</summary>
    static (double Enter, double Leave)? InsidePart(PdfPoint a, PdfPoint b, PdfRect area)
    {
        double enter = 0, leave = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        bool Keep(double p, double q)
        {
            if (p == 0) return q >= 0;
            double t = q / p;
            if (p < 0)
            {
                if (t > leave) return false;
                enter = Math.Max(enter, t);
            }
            else
            {
                if (t < enter) return false;
                leave = Math.Min(leave, t);
            }
            return true;
        }
        return Keep(-dx, a.X - area.Left) && Keep(dx, area.Right - a.X) && Keep(-dy, a.Y - area.Bottom) && Keep(dy, area.Top - a.Y) && leave > enter
            ? (enter, leave) : null;
    }

    /// <summary>The four bands round the area, each as half-planes a x + b y &lt;= c.</summary>
    static (double A, double B, double C)[][] Bands(PdfRect r) =>
    [
        [(1, 0, r.Left)],
        [(-1, 0, -r.Right)],
        [(-1, 0, -r.Left), (1, 0, r.Right), (0, 1, r.Bottom)],
        [(-1, 0, -r.Left), (1, 0, r.Right), (0, -1, -r.Top)],
    ];

    /// <summary>The ring clipped to one half-plane (Sutherland-Hodgman).</summary>
    static List<PdfPoint> Clip(List<PdfPoint> ring, (double A, double B, double C) half)
    {
        var result = new List<PdfPoint>();
        for (int i = 0; i < ring.Count; i++)
        {
            var (p, q) = (ring[i], ring[(i + 1) % ring.Count]);
            double dp = half.A * p.X + half.B * p.Y - half.C, dq = half.A * q.X + half.B * q.Y - half.C;
            if (dp <= 0) result.Add(p);
            if (dp < 0 && dq > 0 || dp > 0 && dq < 0) result.Add(Along(p, q, dp / (dp - dq)));
        }
        return result;
    }

    static PdfPoint Along(PdfPoint a, PdfPoint b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}
