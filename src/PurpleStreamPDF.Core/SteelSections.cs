namespace PurpleStreamPDF.Core;

/// <summary>
/// Outlines of standard UK steel sections, 1:1 in millimetres and centred on 0,0, for the tool palette's symbols.
/// Root and corner radii are drawn as arcs (short segments, as the DXF reader makes them).
/// </summary>
public static class SteelSections
{
    /// <summary>An I section (UB, UC): depth <paramref name="h"/>, flange width <paramref name="b"/>, web and flange thickness, and the root radius between them.</summary>
    public static DxfDrawing ISection(double h, double b, double tw, double tf, double r)
    {
        double x = b / 2, y = h / 2, web = tw / 2, inner = y - tf; // inner: the flanges' inside faces
        // Anticlockwise from the bottom left corner; each root radius turns clockwise into the web.
        List<DxfPoint> outline = [new(-x, -y), new(x, -y), new(x, -inner)];
        outline.AddRange(DxfReader.ArcPoints(new(web + r, -inner + r), r, -90, -90));
        outline.AddRange(DxfReader.ArcPoints(new(web + r, inner - r), r, 180, -90));
        outline.AddRange([new(x, inner), new(x, y), new(-x, y), new(-x, inner)]);
        outline.AddRange(DxfReader.ArcPoints(new(-web - r, inner - r), r, 90, -90));
        outline.AddRange(DxfReader.ArcPoints(new(-web - r, -inner + r), r, 0, -90));
        outline.Add(new(-x, -inner));
        return With(new DxfPolyline(outline, true));
    }

    /// <summary>A hot-finished square hollow section: size and wall thickness, corners rounded 1.5t outside and 1.0t inside.</summary>
    public static DxfDrawing Shs(double size, double t) => With(RoundedSquare(size / 2, 1.5 * t), RoundedSquare(size / 2 - t, t));

    /// <summary>A circular hollow section: outside diameter and wall thickness.</summary>
    public static DxfDrawing Chs(double diameter, double t)
    {
        var drawing = new DxfDrawing();
        drawing.Circles.Add(new(new(0, 0), diameter / 2));
        drawing.Circles.Add(new(new(0, 0), diameter / 2 - t));
        return drawing;
    }

    static DxfPolyline RoundedSquare(double half, double radius)
    {
        double c = half - radius; // the corner arcs' centres
        var points = new List<DxfPoint>();
        points.AddRange(DxfReader.ArcPoints(new(c, -c), radius, -90, 90));
        points.AddRange(DxfReader.ArcPoints(new(c, c), radius, 0, 90));
        points.AddRange(DxfReader.ArcPoints(new(-c, c), radius, 90, 90));
        points.AddRange(DxfReader.ArcPoints(new(-c, -c), radius, 180, 90));
        return new(points, true);
    }

    static DxfDrawing With(params DxfPolyline[] polylines)
    {
        var drawing = new DxfDrawing();
        drawing.Polylines.AddRange(polylines);
        return drawing;
    }
}
