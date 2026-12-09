namespace PurpleStreamPDF.Core.Tests;

public class LabelAndCloudGeometryTests
{
    [Fact]
    public void Text_is_measured_with_helvetica_widths()
    {
        // A and B are both 667/1000 em wide in Helvetica.
        Assert.Equal(13.34, TextLayout.LineWidth("AB", 10), 6);
        var (width, height) = TextLayout.Measure("AB\nA", 10);
        Assert.Equal(13.34, width, 6);
        Assert.Equal(24, height, 6);
    }

    [Fact]
    public void Centred_text_in_a_dragged_box_is_centred_in_the_box()
    {
        var page = new PageGeometry(0, 0, 595, 842, 0);
        var text = new TextMarkup { Text = "AB", FontSize = 10, Align = TextAlign.Center, TextPosition = new(100, 500), BoxWidth = 100 };
        Assert.Equal((100 - 13.34) / 2, TextLayout.AlignOffset(text.Text, "AB", 10, null, text.Align, LabelGeometry.AlignWidth(text, page)), 6);
        text.BoxWidth = null; // a box that fits the text: lines up with its widest line, as before
        Assert.Null(LabelGeometry.AlignWidth(text, page));
    }

    [Fact]
    public void Callout_box_adds_padding_and_border_around_the_text()
    {
        var box = LabelGeometry.Box(new ViewPoint(10, 20), "AB", 10, hasBorder: true, lineWidth: 1);
        Assert.Equal(new ViewRect(10, 20, 10 + 13.34 + 8, 20 + 12 + 8), box);
    }

    [Theory]
    [InlineData(60, 0, 1)]     // straight above the box: the middle of its top
    [InlineData(500, 500, 4)]  // below-right: its bottom-right corner
    [InlineData(-50, 120, 7)]  // level, to its left: the middle of its left side
    public void The_nearest_of_the_eight_box_points(double x, double y, int expected)
    {
        var box = new ViewRect(10, 100, 110, 140);
        Assert.Equal(expected, LabelGeometry.NearestBoxPoint(box, new ViewPoint(x, y)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void View_to_pdf_matrix_matches_point_conversion(int rotation)
    {
        var page = new PageGeometry(100, 50, 500, 350, rotation);
        var m = page.ViewToPdfMatrix();
        var viewPoint = new ViewPoint(37, 81);
        var expected = page.ToPdf(viewPoint);
        Assert.Equal(expected.X, m[0] * viewPoint.X + m[2] * viewPoint.Y + m[4], 9);
        Assert.Equal(expected.Y, m[1] * viewPoint.X + m[3] * viewPoint.Y + m[5], 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cloud_bumps_bulge_outward_whichever_way_it_was_drawn(bool reversed)
    {
        List<ViewPoint> rectangle = [new(0, 0), new(100, 0), new(100, 50), new(0, 50)];
        if (reversed) rectangle.Reverse();

        var arcs = CloudGeometry.Arcs(rectangle, arcLength: 10);

        Assert.Equal(CloudGeometry.ArcEndPoints(rectangle, 10), arcs.Select(arc => arc.End).ToList());
        foreach (var arc in arcs)
        {
            // The middle of a bump lies outside the rectangle.
            var middle = new ViewPoint((arc.Control1.X + arc.Control2.X) / 2, (arc.Control1.Y + arc.Control2.Y) / 2);
            bool inside = middle.X > 0 && middle.X < 100 && middle.Y > 0 && middle.Y < 50;
            Assert.False(inside, $"Bump ending at {arc.End} bulges inward");
        }
    }

    [Fact]
    public void Nearest_point_on_edges_finds_the_edge_including_the_closing_one()
    {
        ViewPoint[] square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];
        Assert.Equal((0, new ViewPoint(4, 0)), CloudGeometry.NearestPointOnEdges(square, new(4, -3)));
        Assert.Equal((1, new ViewPoint(10, 7)), CloudGeometry.NearestPointOnEdges(square, new(12, 7)));
        Assert.Equal((3, new ViewPoint(0, 2)), CloudGeometry.NearestPointOnEdges(square, new(1, 2))); // closing edge, from the inside
        Assert.Equal((1, new ViewPoint(10, 10)), CloudGeometry.NearestPointOnEdges(square, new(15, 15))); // past a corner: clamped to it
    }

    [Fact]
    public void A_turned_box_turns_about_its_top_left_corner_anticlockwise_as_seen()
    {
        var box = new ViewRect(10, 20, 50, 40);
        var corners = LabelGeometry.Corners(box, 90);
        Assert.Equal(new ViewPoint(10, 20), corners[0]); // the corner it turns about stays
        Assert.Equal(10, corners[1].X, 9); // the top-right corner swings up, as y runs down
        Assert.Equal(-20, corners[1].Y, 9);
        var centre = LabelGeometry.Centre(box, 90);
        Assert.Equal((20, 0), (Math.Round(centre.X, 9), Math.Round(centre.Y, 9)));
        Assert.Equal(1, LabelGeometry.NearestBoxPoint(box, new ViewPoint(0, 0), 90)); // the top's middle, now on the left
        var back = LabelGeometry.Turned(LabelGeometry.Turned(new ViewPoint(33, 7), box, 37), box, -37);
        Assert.Equal((33, 7), (Math.Round(back.X, 9), Math.Round(back.Y, 9)));
    }
}
