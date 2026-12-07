namespace PurpleStreamPDF.Core;

/// <summary>Puts DXF line work on a page as CAD markups, at the sheet's scale.</summary>
public static class DxfPlacement
{
    /// <summary>How far centre lines run past a symbol, as a share of its larger side.</summary>
    const double CentreLineOverrun = 0.1;

    /// <summary>The line weight of a symbol's centre lines, in points: thinner than any weight on offer, so they never compete with the outline.</summary>
    public const double CentreLineWidth = 0.25;

    /// <summary>A mask's fill and outline: white, like the Mask tool's, so nothing of it shows but the blank.</summary>
    const string MaskColor = "#FFFFFF";

    /// <summary>
    /// The drawing as CAD lines, circles and hatches with its 0,0 at <paramref name="at"/>, real millimetres turned into points at
    /// <paramref name="mmPerPoint"/> and turned anticlockwise by <paramref name="quarterTurns"/> × 90°. The DXF's up is up on the
    /// page as the user sees it, whatever the page's rotation.
    /// </summary>
    public static List<CadMarkup> ToMarkups(DxfDrawing drawing, PageGeometry page, PdfPoint at, double mmPerPoint, int quarterTurns,
        string color, double lineWidth)
    {
        PdfPoint Place(DxfPoint point) => PlacePoint(point, page, at, mmPerPoint, quarterTurns);
        // Dashes sized for the scale the line work is placed at; paper symbols' as on paper.
        double? dashScale = mmPerPoint == DrawingScale.PaperMmPerPoint ? null : mmPerPoint;
        List<PdfPoint> Ring(List<DxfPoint> ring, bool anticlockwise)
        {
            var placed = ring.Select(Place).ToList();
            if (CadGeometry.SignedArea(placed) > 0 != anticlockwise) placed.Reverse();
            return placed;
        }

        var markups = new List<CadMarkup>();
        foreach (var polyline in drawing.Polylines)
            markups.Add(new CadLineMarkup
            {
                Points = [.. polyline.Points.Select(Place)], Closed = polyline.Closed,
                FillColor = polyline.Mask ? MaskColor : polyline.Filled ? color : null, Color = polyline.Mask ? MaskColor : color,
                LineWidth = polyline.CentreLine ? CentreLineWidth : lineWidth,
                Style = polyline.CentreLine ? AreaLineStyle.DashDot : polyline.Style, DashMmPerPoint = dashScale, // centre lines dash-dot, as gridlines
            });
        foreach (var circle in drawing.Circles)
            markups.Add(new CadCircleMarkup { Center = Place(circle.Center), Radius = circle.Radius / mmPerPoint, Color = color, LineWidth = lineWidth });
        foreach (var rings in drawing.Hatches)
        {
            var outline = Ring(rings[0], true);
            double side = Math.Max(outline.Max(p => p.X) - outline.Min(p => p.X), outline.Max(p => p.Y) - outline.Min(p => p.Y));
            markups.Add(new CadHatchMarkup
            {
                Boundary = CadGeometry.WithHoles(outline, rings.Skip(1).Select(hole => Ring(hole, false))),
                Pattern = HatchPattern.Lines,
                Spacing = Math.Min(CadHatchMarkup.DefaultSpacing, side / 8), // small sections at small scales still get a few lines
                Color = color,
                LineWidth = IFillable.PatternLineWidth,
            });
        }
        return markups;
    }

    /// <summary>
    /// Where a point of the drawing lands on the page, the drawing's 0,0 at <paramref name="at"/>, real millimetres turned into
    /// points at <paramref name="mmPerPoint"/> and turned anticlockwise by <paramref name="quarterTurns"/> × 90°.
    /// </summary>
    public static PdfPoint PlacePoint(DxfPoint point, PageGeometry page, PdfPoint at, double mmPerPoint, int quarterTurns)
    {
        var origin = page.ToView(at);
        var (x, y) = (((quarterTurns % 4) + 4) % 4) switch
        {
            1 => (-point.Y, point.X),
            2 => (-point.X, -point.Y),
            3 => (point.Y, -point.X),
            _ => (point.X, point.Y),
        };
        return page.ToPdf(new ViewPoint(origin.X + x / mmPerPoint, origin.Y - y / mmPerPoint)); // view y runs down
    }

    /// <summary>
    /// A symbol as it is placed from the tool palette: its line work, a centre line each way through the middle of its extents
    /// (running a little past them, so the middle is easy to snap to), and its largest closed shape hatched with the closed
    /// shapes inside it left as holes. The extras are separate markups, so they can be deleted after placing.
    /// A paper symbol (a section mark, a grid bubble) gets neither: it is placed as drawn.
    /// </summary>
    public static DxfDrawing AsSymbol(DxfDrawing drawing)
    {
        if (drawing.Paper || drawing.AsDrawn) return drawing;
        var extents = drawing.Polylines.SelectMany(polyline => polyline.Points)
            .Concat(drawing.Circles.SelectMany(c => new DxfPoint[] { new(c.Center.X - c.Radius, c.Center.Y - c.Radius), new(c.Center.X + c.Radius, c.Center.Y + c.Radius) }))
            .ToList();
        if (extents.Count == 0) return drawing;
        double minX = extents.Min(p => p.X), maxX = extents.Max(p => p.X), minY = extents.Min(p => p.Y), maxY = extents.Max(p => p.Y);
        double midX = (minX + maxX) / 2, midY = (minY + maxY) / 2, overrun = Math.Max(maxX - minX, maxY - minY) * CentreLineOverrun;

        var symbol = new DxfDrawing { LineWidth = drawing.LineWidth };
        symbol.Polylines.AddRange(drawing.Polylines);
        symbol.Circles.AddRange(drawing.Circles);
        symbol.Texts.AddRange(drawing.Texts);

        static List<PdfPoint> AsPdf(List<DxfPoint> ring) => ring.Select(p => new PdfPoint(p.X, p.Y)).ToList();
        var rings = drawing.Polylines.Where(polyline => polyline.Closed && polyline.Points.Count >= 3).Select(polyline => polyline.Points)
            .Concat(drawing.Circles.Select(circle => DxfReader.ArcPoints(circle.Center, circle.Radius, 0, 360)[..^1]))
            .ToList();
        // shortcut: only the largest closed shape is hatched; hatch every outermost shape if symbols with separate parts turn up.
        if (!drawing.NoHatch && rings.MaxBy(ring => Math.Abs(CadGeometry.SignedArea(AsPdf(ring)))) is { } outline)
        {
            var asPdf = AsPdf(outline);
            List<List<DxfPoint>> hatch = [outline, .. rings.Where(ring => ring != outline && CadGeometry.Contains(asPdf, new(ring[0].X, ring[0].Y)))];
            symbol.Hatches.Add(hatch);
            (midX, midY) = Centroid(hatch); // an angle's or a channel's centre lines go through its centroid, not the middle of its extents
        }
        symbol.Polylines.Add(new([new(minX - overrun, midY), new(maxX + overrun, midY)], false, CentreLine: true));
        symbol.Polylines.Add(new([new(midX, minY - overrun), new(midX, maxY + overrun)], false, CentreLine: true));
        return symbol;
    }

    /// <summary>The centroid of a hatched shape: its outline (first) less the holes inside it.</summary>
    public static (double X, double Y) Centroid(List<List<DxfPoint>> rings)
    {
        double area = 0, x = 0, y = 0;
        foreach (var (ring, i) in rings.Select((ring, i) => (ring, i)))
        {
            // The shoelace sums, each ring's sign set so the outline adds and the holes take away.
            double a = 0, cx = 0, cy = 0;
            for (int j = 0; j < ring.Count; j++)
            {
                var (p, q) = (ring[j], ring[(j + 1) % ring.Count]);
                double cross = p.X * q.Y - q.X * p.Y;
                (a, cx, cy) = (a + cross, cx + (p.X + q.X) * cross, cy + (p.Y + q.Y) * cross);
            }
            double sign = Math.Sign(a) * (i == 0 ? 1 : -1);
            (area, x, y) = (area + sign * a / 2, x + sign * cx / 6, y + sign * cy / 6);
        }
        return (Math.Round(x / area, 9), Math.Round(y / area, 9)); // a symmetric section's centroid exactly on its middle, not 1e-14 off
    }
}
