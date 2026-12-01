namespace PurpleStreamPDF.Core;

/// <summary>
/// Outlines of standard UK steel sections, 1:1 in millimetres and centred on 0,0: the reference the shipped steel scripts
/// (Symbols\Steel) are tested against.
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

    /// <summary>
    /// A parallel flange channel (PFC), web on the left: depth <paramref name="h"/>, flange width <paramref name="b"/>, web and
    /// flange thickness, and the root radius between them. Square toes, as BS 4-1 draws them.
    /// </summary>
    public static DxfDrawing Channel(double h, double b, double tw, double tf, double r)
    {
        double x = b / 2, y = h / 2, web = -x + tw; // web: its inside face
        List<DxfPoint> outline = [new(-x, -y), new(x, -y), new(x, -y + tf)];
        outline.AddRange(DxfReader.ArcPoints(new(web + r, -y + tf + r), r, -90, -90));
        outline.AddRange(DxfReader.ArcPoints(new(web + r, y - tf - r), r, 180, -90));
        outline.AddRange([new(x, y - tf), new(x, y), new(-x, y)]);
        return With(new DxfPolyline(outline, true));
    }

    /// <summary>
    /// An angle (equal or unequal), heel at the bottom left: leg lengths <paramref name="h"/> up and <paramref name="b"/> across,
    /// thickness <paramref name="t"/>, root radius <paramref name="r1"/> and the toes' inside corners rounded <paramref name="r2"/>.
    /// </summary>
    public static DxfDrawing Angle(double h, double b, double t, double r1, double r2)
    {
        double x = b / 2, y = h / 2;
        List<DxfPoint> outline = [new(-x, -y), new(x, -y)];
        outline.AddRange(DxfReader.ArcPoints(new(x - r2, -y + t - r2), r2, 0, 90)); // the horizontal leg's toe
        outline.AddRange(DxfReader.ArcPoints(new(-x + t + r1, -y + t + r1), r1, -90, -90)); // the root, turning up the vertical leg
        outline.AddRange(DxfReader.ArcPoints(new(-x + t - r2, y - r2), r2, 0, 90)); // the vertical leg's toe
        outline.Add(new(-x, y));
        return With(new DxfPolyline(outline, true));
    }

    /// <summary>A hot-finished square hollow section: size and wall thickness, corners rounded 1.5t outside and 1.0t inside.</summary>
    public static DxfDrawing Shs(double size, double t) => Rhs(size, size, t);

    /// <summary>A hot-finished rectangular hollow section: depth, width and wall thickness, corners rounded 1.5t outside and 1.0t inside.</summary>
    public static DxfDrawing Rhs(double h, double b, double t) => With(RoundedRectangle(b / 2, h / 2, 1.5 * t), RoundedRectangle(b / 2 - t, h / 2 - t, t));

    /// <summary>A circular hollow section: outside diameter and wall thickness.</summary>
    public static DxfDrawing Chs(double diameter, double t)
    {
        var drawing = new DxfDrawing();
        drawing.Circles.Add(new(new(0, 0), diameter / 2));
        drawing.Circles.Add(new(new(0, 0), diameter / 2 - t));
        return drawing;
    }

    static DxfPolyline RoundedRectangle(double halfWidth, double halfHeight, double radius)
    {
        double cx = halfWidth - radius, cy = halfHeight - radius; // the corner arcs' centres
        var points = new List<DxfPoint>();
        points.AddRange(DxfReader.ArcPoints(new(cx, -cy), radius, -90, 90));
        points.AddRange(DxfReader.ArcPoints(new(cx, cy), radius, 0, 90));
        points.AddRange(DxfReader.ArcPoints(new(-cx, cy), radius, 90, 90));
        points.AddRange(DxfReader.ArcPoints(new(-cx, -cy), radius, 180, 90));
        return new(points, true);
    }

    static DxfDrawing With(params DxfPolyline[] polylines)
    {
        var drawing = new DxfDrawing();
        drawing.Polylines.AddRange(polylines);
        return drawing;
    }
}
