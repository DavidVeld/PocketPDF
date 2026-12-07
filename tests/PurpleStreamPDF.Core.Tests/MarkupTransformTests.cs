namespace PurpleStreamPDF.Core.Tests;

public class MarkupTransformTests
{
    static ViewPoint At(double degrees, double length = 10) =>
        new(length * Math.Cos(degrees * Math.PI / 180), length * Math.Sin(degrees * Math.PI / 180));

    static double Degrees(ViewPoint point) => Math.Atan2(point.Y, point.X) * 180 / Math.PI;

    [Theory]
    [InlineData(3, 0)]
    [InlineData(22, 20)]
    [InlineData(26, 30)]
    [InlineData(52, 45)]
    [InlineData(66, 70)]
    [InlineData(84, 90)]
    [InlineData(112, 110)] // 90 + 20
    [InlineData(-35, -30)] // -90 + 60
    [InlineData(-178, 180)]
    public void Shift_holds_a_move_to_the_nearest_step_direction_at_the_same_distance(double cursor, double expected)
    {
        var stepped = MarkupTransform.SteppedDirection(new(0, 0), At(cursor));
        Assert.Equal(expected, Math.Abs(expected) == 180 ? Math.Abs(Degrees(stepped)) : Degrees(stepped), 6);
        Assert.Equal(10, Math.Sqrt(stepped.X * stepped.X + stepped.Y * stepped.Y), 6);
    }

    [Fact]
    public void Turns_are_anticlockwise_as_seen_from_the_reference_direction()
    {
        // y runs down the screen: (0, -10) is straight up.
        Assert.Equal(90, MarkupTransform.TurnDegrees(new(0, 0), new(10, 0), new(0, -10)), 9);
        Assert.Equal(-90, MarkupTransform.TurnDegrees(new(0, 0), new(10, 0), new(0, 10)), 9);
        Assert.Equal(45, MarkupTransform.TurnDegrees(new(5, 5), new(5, -5), new(-5, -5)), 9); // from up to up-left
        Assert.Equal(180, MarkupTransform.TurnDegrees(new(0, 0), new(10, 0), new(-10, 0)), 9);
        Assert.Equal(90, MarkupTransform.TurnDegrees(new(0, 0), new(0, 0), new(0, -10)), 9); // reference on the centre: from the right
    }

    [Fact]
    public void Ctrl_rounds_to_5_degrees_and_a_typed_angle_turns_the_way_the_cursor_does()
    {
        Assert.Equal(40, MarkupTransform.Rounded(42.4, 5));
        Assert.Equal(-45, MarkupTransform.Rounded(-42.6, 5));
        Assert.Equal(30, MarkupTransform.TypedTurn(30, 12));
        Assert.Equal(-30, MarkupTransform.TypedTurn(30, -12));
        Assert.Equal(-30, MarkupTransform.TypedTurn(-30, 12));
        Assert.Equal(30, MarkupTransform.TypedTurn(30, 0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Rotation_turns_as_seen_on_screen_whatever_the_page_rotation(int pageRotation)
    {
        var page = new PageGeometry(0, 0, 595, 842, pageRotation);
        var center = new ViewPoint(100, 200);
        var line = new CadLineMarkup { Points = [page.ToPdf(center), page.ToPdf(new ViewPoint(150, 200))] };
        line.Map(MarkupTransform.Rotation(page, center, 90));
        var end = page.ToView(line.Points[1]);
        Assert.Equal(100, end.X, 9); // a quarter turn anticlockwise: from the right to straight up, exactly
        Assert.Equal(150, end.Y, 9);

        line.Map(MarkupTransform.Rotation(page, center, 30));
        end = page.ToView(line.Points[1]);
        Assert.Equal(120, MarkupTransform.TurnDegrees(center, new(150, 200), end), 9);
        Assert.Equal(50, CloudGeometry.Distance(center, end), 9);
    }

    [Fact]
    public void Translation_moves_by_the_step_as_seen_on_a_turned_page()
    {
        var page = new PageGeometry(0, 0, 595, 842, 90);
        var circle = new CadCircleMarkup { Center = page.ToPdf(new ViewPoint(10, 20)), Radius = 5 };
        circle.Map(MarkupTransform.Translation(page, new(0, 0), new(30, -40)));
        var center = page.ToView(circle.Center);
        Assert.Equal(40, center.X, 9);
        Assert.Equal(-20, center.Y, 9);
        Assert.Equal(5, circle.Radius, 9);
    }

    [Fact]
    public void Shapes_kept_square_to_the_page_turn_only_in_quarter_turns()
    {
        Assert.True(MarkupTransform.Turns(new CadLineMarkup(), 33));
        Assert.True(MarkupTransform.Turns(new CloudMarkup { Shape = AreaShape.Polygon }, 33));
        Assert.False(MarkupTransform.Turns(new CloudMarkup { Shape = AreaShape.Box }, 33));
        Assert.True(MarkupTransform.Turns(new CloudMarkup { Shape = AreaShape.Box }, -90));
        Assert.False(MarkupTransform.Turns(new RectangleMarkup(), 45));
        Assert.True(MarkupTransform.Turns(new RectangleMarkup(), 180));
        Assert.False(MarkupTransform.Turns(new PlacedSheetMarkup(), 90));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Reflection_mirrors_in_the_line_as_seen_and_text_stays_readable(int pageRotation)
    {
        var page = new PageGeometry(0, 0, 595, 842, pageRotation);
        ViewPoint a = new(100, 0), b = new(100, 50); // a vertical mirror line at x = 100
        var line = new CadLineMarkup { Points = [page.ToPdf(new ViewPoint(90, 10)), page.ToPdf(new ViewPoint(80, 30))] };
        line.Map(MarkupTransform.Reflection(page, a, b));
        Assert.Equal(new ViewPoint(110, 10), Rounded(page.ToView(line.Points[0])));
        Assert.Equal(new ViewPoint(120, 30), Rounded(page.ToView(line.Points[1])));

        var text = new TextMarkup { TextPosition = page.ToPdf(new ViewPoint(40, 10)), Text = "Wall", BoxWidth = 30, BoxHeight = 10 };
        text.Map(MarkupTransform.Reflection(page, a, b));
        MarkupTransform.AfterMirror(text, page, a, b);
        Assert.Equal(new ViewPoint(130, 10), Rounded(page.ToView(text.TextPosition))); // box 40-70 lands on 130-160, not 110-140

        var dimension = new CadDimensionMarkup { Offset = 5 };
        MarkupTransform.AfterMirror(dimension, page, a, b);
        Assert.Equal(-5, dimension.Offset);
    }

    [Theory]
    [InlineData(0, 180, 7)]
    [InlineData(90, 180, 7)]
    [InlineData(0, 90, 1)]
    public void Turned_text_stays_level_where_its_middle_turns_to_and_its_leader_starts_on_the_turned_side(int pageRotation, double degrees, int expectedStart)
    {
        var page = new PageGeometry(0, 0, 595, 842, pageRotation);
        var text = new TextMarkup { TextPosition = page.ToPdf(new ViewPoint(40, 10)), Text = "Wall", BoxWidth = 60, Leaders = [new(page.ToPdf(new ViewPoint(200, 15)), null, 3)] };
        var before = LabelGeometry.Frame(text, page);
        var middle = new ViewPoint((before.Left + before.Right) / 2, (before.Top + before.Bottom) / 2);
        text.Map(MarkupTransform.Rotation(page, middle, degrees));
        MarkupTransform.AfterTurn(text, page, degrees);
        var after = LabelGeometry.Frame(text, page);
        Assert.Equal(Rounded(middle), Rounded(new ViewPoint((after.Left + after.Right) / 2, (after.Top + after.Bottom) / 2))); // turned about its middle: stays put
        Assert.Equal(expectedStart, text.Leaders[0].Start); // right side → left (half turn) or top (quarter turn), towards the tip
    }

    static ViewPoint Rounded(ViewPoint point) => new(Math.Round(point.X, 6), Math.Round(point.Y, 6));

    [Fact]
    public void Shapes_kept_square_to_the_page_mirror_only_in_lines_at_45_degree_steps()
    {
        Assert.True(MarkupTransform.Mirrors(new RectangleMarkup(), new(0, 0), new(10, 10)));
        Assert.False(MarkupTransform.Mirrors(new RectangleMarkup(), new(0, 0), new(10, 3)));
        Assert.True(MarkupTransform.Mirrors(new CadLineMarkup(), new(0, 0), new(10, 3)));
        Assert.False(MarkupTransform.Mirrors(new PlacedSheetMarkup(), new(0, 0), new(0, 10)));
    }

    [Fact]
    public void Align_lines_boxes_up_on_the_edges_or_middle_of_them_all()
    {
        ViewRect[] boxes = [new(0, 0, 10, 10), new(20, 5, 40, 25)];
        Assert.Equal([(0, 0), (-20, 0)], MarkupTransform.AlignSteps(boxes, Alignment.Left));
        Assert.Equal([(30, 0), (0, 0)], MarkupTransform.AlignSteps(boxes, Alignment.Right));
        Assert.Equal([(15, 0), (-10, 0)], MarkupTransform.AlignSteps(boxes, Alignment.Centre)); // middle of all: 20
        Assert.Equal([(0, 15), (0, 0)], MarkupTransform.AlignSteps(boxes, Alignment.Bottom));
        Assert.Equal([(0, 7.5), (0, -2.5)], MarkupTransform.AlignSteps(boxes, Alignment.Middle)); // middle of all: 12.5
    }

    [Fact]
    public void Spreading_leaves_equal_gaps_and_the_outermost_two_where_they_are()
    {
        // Given out of order: the middle one (by its middle) is last. Span 0..100, sizes 10 + 20 + 10: gaps of 30.
        ViewRect[] boxes = [new(0, 0, 10, 5), new(90, 0, 100, 5), new(15, 0, 35, 5)];
        Assert.Equal([(0, 0), (0, 0), (25, 0)], MarkupTransform.AlignSteps(boxes, Alignment.SpreadAcross));
        Assert.Equal([(0, 0), (0, 0), (0, 0)], MarkupTransform.AlignSteps(boxes, Alignment.SpreadDown)); // all in one row: stay
    }
}
