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
}
