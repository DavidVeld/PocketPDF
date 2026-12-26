namespace PurpleStreamPDF.Core.Tests;

public class DxfTests
{
    /// <summary>A DXF from group codes and values, one pair per two lines.</summary>
    static DxfDrawing Read(params object[] pairs) =>
        DxfReader.Read(new StringReader(string.Join("\r\n", pairs.Select(item => Convert.ToString(item, System.Globalization.CultureInfo.InvariantCulture)))));

    static object[] Line(double x1, double y1, double x2, double y2) => [0, "LINE", 8, "0", 10, x1, 20, y1, 30, 0, 11, x2, 21, y2, 31, 0];

    static void Near(DxfPoint point, double x, double y) =>
        Assert.True(Math.Abs(point.X - x) < 0.01 && Math.Abs(point.Y - y) < 0.01, $"({point.X:0.###}, {point.Y:0.###}) is not ({x}, {y})");

    static double Distance(DxfPoint a, DxfPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    [Fact]
    public void Reads_lines_polylines_bulges_circles_arcs_and_blocks_in_metres_as_millimetres()
    {
        object[] file =
        [
            0, "SECTION", 2, "HEADER", 9, "$INSUNITS", 70, 6, 0, "ENDSEC",
            0, "SECTION", 2, "BLOCKS",
            0, "BLOCK", 8, "0", 2, "B", 70, 0, 10, 1, 20, 0, 30, 0, .. Line(1, 0, 1.1, 0), 0, "ENDBLK",
            0, "BLOCK", 8, "0", 2, "N", 70, 0, 10, 0, 20, 0, 30, 0, 0, "INSERT", 8, "0", 2, "B", 10, 1, 20, 0, 30, 0, 0, "ENDBLK",
            0, "ENDSEC",
            0, "SECTION", 2, "ENTITIES",
            .. Line(0, 0, 1, 0),
            // A unit square, its bottom edge bulged out into a half circle below it.
            0, "LWPOLYLINE", 8, "0", 90, 4, 70, 1, 10, 0, 20, 0, 42, 1, 10, 1, 20, 0, 10, 1, 20, 1, 10, 0, 20, 1,
            0, "CIRCLE", 8, "0", 10, 2, 20, 0, 30, 0, 40, 0.25,
            0, "ARC", 8, "0", 10, 0, 20, 0, 30, 0, 40, 0.1, 50, 0, 51, 90,
            0, "INSERT", 8, "0", 2, "B", 10, 5, 20, 5, 30, 0, 50, 90, // base point 1,0: the line starts at the insert point
            0, "INSERT", 8, "0", 2, "B", 10, 10, 20, 0, 30, 0, 41, 2, 42, 2,
            0, "INSERT", 8, "0", 2, "N", 10, 0, 20, 10, 30, 0,
            0, "TEXT", 8, "0", 10, 0, 20, 0, 30, 0, 40, 0.1, 1, "Skipped",
            0, "ENDSEC", 0, "EOF",
        ];
        var drawing = Read(file);

        var line = drawing.Polylines[0];
        Near(line.Points[0], 0, 0);
        Near(line.Points[1], 1000, 0);

        var square = drawing.Polylines[1];
        Assert.True(square.Closed);
        var arc = square.Points.TakeWhile(point => point.Y < 0.01 || point.X < 999.99).ToList(); // from 0,0 round the half circle to 1000,0
        Assert.Equal(36 + 1, arc.Count); // a segment every 5°
        Assert.All(arc, point => Assert.Equal(500, Distance(point, new(500, 0)), 2));
        Assert.Contains(arc, point => Math.Abs(point.X - 500) < 0.01 && Math.Abs(point.Y + 500) < 0.01); // below: anticlockwise from 0,0
        Near(square.Points[^1], 0, 1000);

        Assert.Equal(250, Assert.Single(drawing.Circles).Radius, 2);
        Near(drawing.Circles[0].Center, 2000, 0);

        var quarter = drawing.Polylines[2];
        Assert.Equal(19, quarter.Points.Count);
        Near(quarter.Points[0], 100, 0);
        Near(quarter.Points[^1], 0, 100);

        Near(drawing.Polylines[3].Points[0], 5000, 5000); // turned 90°
        Near(drawing.Polylines[3].Points[1], 5000, 5100);
        Near(drawing.Polylines[4].Points[0], 10000, 0); // scaled 2×
        Near(drawing.Polylines[4].Points[1], 10200, 0);
        Near(drawing.Polylines[5].Points[0], 1000, 10000); // a block inside a block
        Near(drawing.Polylines[5].Points[1], 1100, 10000);

        Assert.Equal(6, drawing.Polylines.Count);
        Assert.Equal(1, drawing.Skipped["TEXT"]);
    }

    [Fact]
    public void Reads_old_style_polylines_and_mirrored_entities_and_treats_missing_units_as_millimetres()
    {
        var drawing = Read(
            0, "SECTION", 2, "ENTITIES",
            0, "POLYLINE", 8, "0", 66, 1, 10, 0, 20, 0, 30, 0, 70, 1,
            0, "VERTEX", 8, "0", 10, 0, 20, 0, 30, 0, 0, "VERTEX", 8, "0", 10, 10, 20, 0, 30, 0, 0, "VERTEX", 8, "0", 10, 10, 20, 5, 30, 0,
            0, "SEQEND", 8, "0",
            0, "CIRCLE", 8, "0", 10, 3, 20, 4, 30, 0, 40, 1, 210, 0, 220, 0, 230, -1, // extruded down z: x mirrored
            0, "ENDSEC", 0, "EOF");

        var triangle = Assert.Single(drawing.Polylines);
        Assert.True(triangle.Closed);
        Assert.Equal(3, triangle.Points.Count);
        Near(triangle.Points[2], 10, 5);
        Near(Assert.Single(drawing.Circles).Center, -3, 4);
        Assert.Empty(drawing.Skipped);
    }

    /// <summary>A drawing of one INSERT of a block with a line from 1,0 to 2,0, its base point at 1,0.</summary>
    static DxfDrawing ReadInsert(params object[] insert) => Read(
        [0, "SECTION", 2, "BLOCKS", 0, "BLOCK", 2, "B", 10, 1, 20, 0, .. Line(1, 0, 2, 0), 0, "ENDBLK", 0, "ENDSEC",
        0, "SECTION", 2, "ENTITIES", 0, "INSERT", 2, "B", 10, 100, 20, 200, .. insert, 0, "ENDSEC", 0, "EOF"]);

    [Fact]
    public void Reads_every_copy_of_a_block_in_rows_and_columns()
    {
        var lines = ReadInsert(70, 3, 71, 2, 44, 10, 45, 20).Polylines;
        Assert.Equal(6, lines.Count);
        for (int i = 0; i < 6; i++)
        {
            Near(lines[i].Points[0], 100 + i % 3 * 10, 200 + i / 3 * 20);
            Near(lines[i].Points[1], 101 + i % 3 * 10, 200 + i / 3 * 20);
        }
    }

    [Fact]
    public void Turns_the_rows_and_columns_with_the_block_but_does_not_scale_their_spacing()
    {
        var lines = ReadInsert(41, 2, 42, 2, 50, 90, 70, 2, 71, 2, 44, 10, 45, 20).Polylines;
        Assert.Equal(4, lines.Count);
        Near(lines[1].Points[0], 100, 210); // the next column: up
        Near(lines[1].Points[1], 100, 212); // the line itself twice as long
        Near(lines[2].Points[0], 80, 200); // the next row: to the left
    }

    [Theory]
    [InlineData(0, 0, 1, 0)] // some programs write no rows and columns as 0
    [InlineData(30000, 30000, 1, 1)]
    public void An_odd_number_of_copies_gives_one(int columns, int rows, int expectedLines, int expectedSkipped)
    {
        var drawing = ReadInsert(70, columns, 71, rows, 44, 10, 45, 20);
        Assert.Equal(expectedLines, drawing.Polylines.Count);
        Assert.Equal(expectedSkipped, drawing.Skipped.Count);
    }

    [Fact]
    public void Leaves_out_the_control_points_of_a_smoothed_polyline()
    {
        static object[] Vertex(double x, double y, int flags) => [0, "VERTEX", 10, x, 20, y, 70, flags];
        var drawing = Read(
            [0, "SECTION", 2, "ENTITIES",
            0, "POLYLINE", 66, 1, 70, 4, .. Vertex(0, 0, 16), .. Vertex(5, 10, 16), .. Vertex(10, 0, 16),
            .. Vertex(0, 0, 8), .. Vertex(5, 5, 8), .. Vertex(10, 0, 8), 0, "SEQEND",
            0, "POLYLINE", 66, 1, 70, 0, .. Vertex(0, 0, 16), .. Vertex(5, 10, 16), 0, "SEQEND", // nothing but control points: better than nothing
            0, "ENDSEC", 0, "EOF"]);

        Assert.Equal(2, drawing.Polylines.Count);
        Assert.Equal(3, drawing.Polylines[0].Points.Count);
        Near(drawing.Polylines[0].Points[1], 5, 5);
        Assert.Equal(2, drawing.Polylines[1].Points.Count);
    }

    [Fact]
    public void Gives_a_clear_error_for_binary_or_broken_files()
    {
        var binary = Assert.Throws<InvalidDataException>(() => DxfReader.Read(new StringReader("Example Binary DXF\r\n\u001a\0")));
        Assert.Contains("binary", binary.Message);
        Assert.Throws<InvalidDataException>(() => DxfReader.Read(new StringReader("%PDF-1.7\r\nnot a dxf")));
        Assert.Throws<InvalidDataException>(() => Read(0, "SECTION", 2, "ENTITIES", 0, "CIRCLE", 10, "x", 20, 0, 40, 1, 0, "ENDSEC"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Places_millimetres_at_the_sheet_scale_up_the_page_as_seen(int pageRotation)
    {
        var page = new PageGeometry(0, 0, 842, 595, pageRotation);
        double mmPerPoint = DrawingScale.FromRatio(50);
        var drawing = new DxfDrawing();
        drawing.Polylines.Add(new([new(0, 0), new(100, 0)], false));
        drawing.Circles.Add(new(new(0, 50), 25));
        var at = page.ToPdf(new ViewPoint(200, 300));
        double length = 100 / mmPerPoint; // 4.08 pt at 1:50

        var flat = DxfPlacement.ToMarkups(drawing, page, at, mmPerPoint, 0, "#000000", 0.5);
        var line = (CadLineMarkup)flat[0];
        Assert.Equal(new ViewPoint(200, 300), page.ToView(line.Points[0]));
        Assert.Equal(200 + length, page.ToView(line.Points[1]).X, 6);
        var circle = (CadCircleMarkup)flat[1];
        Assert.Equal(25 / mmPerPoint, circle.Radius, 6);
        Assert.Equal(300 - 50 / mmPerPoint, page.ToView(circle.Center).Y, 6); // DXF up is up on screen

        var turned = (CadLineMarkup)DxfPlacement.ToMarkups(drawing, page, at, mmPerPoint, 1, "#000000", 0.5)[0];
        var end = page.ToView(turned.Points[1]);
        Assert.Equal(200, end.X, 6);
        Assert.Equal(300 - length, end.Y, 6); // a quarter turn anticlockwise: pointing up
    }

    [Fact]
    public void Writes_an_R12_dxf_that_reads_back_the_same_in_millimetres()
    {
        var page = new PageGeometry(0, 0, 842, 595, 90);
        double mmPerPoint = DrawingScale.FromRatio(20);
        var drawing = new DxfDrawing();
        drawing.Polylines.Add(new([new(0, 0), new(1000, 0)], false));
        drawing.Polylines.Add(new([new(0, 0), new(2000, 0), new(2000, 500), new(0, 500)], true));
        drawing.Polylines.Add(new([new(0, 0), new(300, 300), new(600, 0)], false));
        drawing.Circles.Add(new(new(1000, 250), 150));
        var markups = DxfPlacement.ToMarkups(drawing, page, page.ToPdf(new ViewPoint(100, 400)), mmPerPoint, 0, "#000000", 0.5)
            .Cast<Markup>().Append(new CadHatchMarkup()).ToList();

        var text = new StringWriter();
        var (written, skipped) = DxfWriter.Write(text, markups, page, mmPerPoint);
        Assert.Equal((4, 1), (written, skipped));
        Assert.Contains("AC1009", text.ToString());
        var back = DxfReader.Read(new StringReader(text.ToString()));

        // Written from the sheet's bottom-left corner: the placing point 100, 400 is (100, viewHeight - 400) pt from there.
        var offset = new DxfPoint(100 * mmPerPoint, (page.ViewHeight - 400) * mmPerPoint);
        Assert.Equal(3, back.Polylines.Count);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(drawing.Polylines[i].Closed, back.Polylines[i].Closed);
            Assert.Equal(drawing.Polylines[i].Points.Count, back.Polylines[i].Points.Count);
            for (int j = 0; j < drawing.Polylines[i].Points.Count; j++)
                Near(back.Polylines[i].Points[j], drawing.Polylines[i].Points[j].X + offset.X, drawing.Polylines[i].Points[j].Y + offset.Y);
        }
        var circle = Assert.Single(back.Circles);
        Near(circle.Center, 1000 + offset.X, 250 + offset.Y);
        Assert.Equal(150, circle.Radius, 2);
    }
}
