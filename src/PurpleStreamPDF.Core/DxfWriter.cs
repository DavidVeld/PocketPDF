using System.Globalization;

namespace PurpleStreamPDF.Core;

/// <summary>Writes CAD lines and circles as an R12 ASCII DXF in real millimetres: the basic reduced form, no handles or tables.</summary>
public static class DxfWriter
{
    /// <summary>Writes the CAD lines and circles among <paramref name="markups"/>; anything else is skipped.</summary>
    /// <returns>How many markups were written and how many skipped.</returns>
    public static (int Written, int Skipped) Write(string path, IEnumerable<Markup> markups, PageGeometry page, double mmPerPoint)
    {
        using var writer = new StreamWriter(path);
        return Write(writer, markups, page, mmPerPoint);
    }

    /// <summary>
    /// Millimetres from the sheet's bottom-left corner as the user sees it, at <paramref name="mmPerPoint"/>, y up, so the
    /// drawing comes out the way up it is on screen whatever the page's rotation.
    /// </summary>
    public static (int Written, int Skipped) Write(TextWriter writer, IEnumerable<Markup> markups, PageGeometry page, double mmPerPoint)
    {
        DxfPoint Mm(PdfPoint point)
        {
            var view = page.ToView(point);
            return new(view.X * mmPerPoint, (page.ViewHeight - view.Y) * mmPerPoint);
        }
        var drawing = new DxfDrawing();
        int skipped = 0;
        foreach (var markup in markups)
            switch (markup)
            {
                case CadLineMarkup { Points.Count: >= 2 } line:
                    drawing.Polylines.Add(new([.. line.Points.Select(Mm)], line.Closed));
                    break;
                case CadCircleMarkup circle:
                    drawing.Circles.Add(new(Mm(circle.Center), circle.Radius * mmPerPoint));
                    break;
                default:
                    skipped++;
                    break;
            }
        Write(writer, drawing);
        return (drawing.Polylines.Count + drawing.Circles.Count, skipped);
    }

    public static void Write(string path, DxfDrawing drawing)
    {
        using var writer = new StreamWriter(path);
        Write(writer, drawing);
    }

    /// <summary>Writes line work already in millimetres: two-point open polylines as LINE, others as POLYLINE, and circles.</summary>
    public static void Write(TextWriter writer, DxfDrawing drawing)
    {
        void Pair(int code, string value)
        {
            writer.Write(code.ToString(CultureInfo.InvariantCulture));
            writer.Write("\r\n");
            writer.Write(value);
            writer.Write("\r\n");
        }
        void Number(int code, double value) => Pair(code, value.ToString("0.######", CultureInfo.InvariantCulture));
        void Point(int code, DxfPoint point)
        {
            Number(code, point.X);
            Number(code + 10, point.Y);
            Number(code + 20, 0);
        }
        void Start(string type)
        {
            Pair(0, type);
            Pair(8, "0"); // layer
        }

        Pair(0, "SECTION");
        Pair(2, "HEADER");
        Pair(9, "$ACADVER");
        Pair(1, "AC1009"); // R12
        Pair(9, "$INSUNITS");
        Pair(70, "4"); // millimetres
        Pair(0, "ENDSEC");
        Pair(0, "SECTION");
        Pair(2, "ENTITIES");
        foreach (var polyline in drawing.Polylines)
        {
            if (polyline is { Points.Count: 2, Closed: false })
            {
                Start("LINE");
                Point(10, polyline.Points[0]);
                Point(11, polyline.Points[1]);
                continue;
            }
            Start("POLYLINE");
            Pair(66, "1"); // vertices follow
            Point(10, new(0, 0)); // a dummy point, which R12 readers expect
            Pair(70, polyline.Closed ? "1" : "0");
            foreach (var point in polyline.Points)
            {
                Start("VERTEX");
                Point(10, point);
            }
            Start("SEQEND");
        }
        foreach (var circle in drawing.Circles)
        {
            Start("CIRCLE");
            Point(10, circle.Center);
            Number(40, circle.Radius);
        }
        Pair(0, "ENDSEC");
        Pair(0, "EOF");
    }
}
