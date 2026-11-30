namespace PurpleStreamPDF.Core;

/// <summary>Puts DXF line work on a page as CAD markups, at the sheet's scale.</summary>
public static class DxfPlacement
{
    /// <summary>
    /// The drawing as CAD lines and circles with its 0,0 at <paramref name="at"/>, real millimetres turned into points at
    /// <paramref name="mmPerPoint"/> and turned anticlockwise by <paramref name="quarterTurns"/> × 90°. The DXF's up is up on the
    /// page as the user sees it, whatever the page's rotation.
    /// </summary>
    public static List<CadMarkup> ToMarkups(DxfDrawing drawing, PageGeometry page, PdfPoint at, double mmPerPoint, int quarterTurns,
        string color, double lineWidth)
    {
        var origin = page.ToView(at);
        PdfPoint Place(DxfPoint point)
        {
            var (x, y) = (((quarterTurns % 4) + 4) % 4) switch
            {
                1 => (-point.Y, point.X),
                2 => (-point.X, -point.Y),
                3 => (point.Y, -point.X),
                _ => (point.X, point.Y),
            };
            return page.ToPdf(new ViewPoint(origin.X + x / mmPerPoint, origin.Y - y / mmPerPoint)); // view y runs down
        }

        var markups = new List<CadMarkup>();
        foreach (var polyline in drawing.Polylines)
            markups.Add(new CadLineMarkup { Points = [.. polyline.Points.Select(Place)], Closed = polyline.Closed, Color = color, LineWidth = lineWidth });
        foreach (var circle in drawing.Circles)
            markups.Add(new CadCircleMarkup { Center = Place(circle.Center), Radius = circle.Radius / mmPerPoint, Color = color, LineWidth = lineWidth });
        return markups;
    }
}
