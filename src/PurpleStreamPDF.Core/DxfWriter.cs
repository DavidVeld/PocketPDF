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
        void Pair(int code, string value)
        {
            writer.Write(code.ToString(CultureInfo.InvariantCulture));
            writer.Write("\r\n");
            writer.Write(value);
            writer.Write("\r\n");
        }
        void Number(int code, double value) => Pair(code, value.ToString("0.######", CultureInfo.InvariantCulture));
        void Point(int code, PdfPoint point)
        {
            var view = page.ToView(point);
            Number(code, view.X * mmPerPoint);
            Number(code + 10, (page.ViewHeight - view.Y) * mmPerPoint);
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
        int written = 0, skipped = 0;
        foreach (var markup in markups)
        {
            switch (markup)
            {
                case CadLineMarkup { Points.Count: 2, Closed: false } line:
                    Start("LINE");
                    Point(10, line.Points[0]);
                    Point(11, line.Points[1]);
                    break;
                case CadLineMarkup { Points.Count: >= 2 } polyline:
                    Start("POLYLINE");
                    Pair(66, "1"); // vertices follow
                    Number(10, 0); // a dummy point, which R12 readers expect
                    Number(20, 0);
                    Number(30, 0);
                    Pair(70, polyline.Closed ? "1" : "0");
                    foreach (var point in polyline.Points)
                    {
                        Start("VERTEX");
                        Point(10, point);
                    }
                    Start("SEQEND");
                    break;
                case CadCircleMarkup circle:
                    Start("CIRCLE");
                    Point(10, circle.Center);
                    Number(40, circle.Radius * mmPerPoint);
                    break;
                default:
                    skipped++;
                    continue;
            }
            written++;
        }
        Pair(0, "ENDSEC");
        Pair(0, "EOF");
        return (written, skipped);
    }
}
