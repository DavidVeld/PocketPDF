namespace PurpleStreamPDF.Core.Tests;

public class MarkupTests
{
    [Fact]
    public void Moving_a_tag_moves_every_leader_and_its_box_together()
    {
        var tag = new TextMarkup { Leaders = [new(new(10, 20), new(30, 20), 0), new(new(70, 80), null, 3)], TextPosition = new(50, 60) };
        var copy = (TextMarkup)tag.Clone();
        tag.MoveBy(5, -5);
        Assert.Equal([new(new(15, 15), new(35, 15), 0), new(new(75, 75), null, 3)], tag.Leaders);
        Assert.Equal(new PdfPoint(55, 55), tag.TextPosition);
        Assert.Equal(new PdfPoint(10, 20), copy.Leaders[0].Tip); // a copy keeps its own leaders
    }

    [Fact]
    public void A_callout_leader_starts_at_the_box_point_picked_and_ends_on_the_area_nearest_its_break_point()
    {
        var page = new PageGeometry(0, 0, 600, 800, 0);
        var cloud = new CloudMarkup
        {
            Vertices = [page.ToPdf(new ViewPoint(100, 100)), page.ToPdf(new ViewPoint(200, 200))], Shape = AreaShape.Box, Style = AreaLineStyle.Solid,
            TextPosition = page.ToPdf(new ViewPoint(300, 50)), Text = "Note",
        };
        var outline = cloud.Outline(page);
        Assert.Equal(2, LabelGeometry.CloudLeader(cloud, page, outline).Length); // straight, from the box point nearest the area

        cloud.LeaderStart = 7;
        cloud.Knee = page.ToPdf(new ViewPoint(250, 150));
        var leader = LabelGeometry.CloudLeader(cloud, page, outline);
        var box = LabelGeometry.TagBox(cloud, page);
        Assert.Equal(LabelGeometry.BoxPoints(box)[7], leader[0]);
        Assert.Equal(250, leader[1].X, 6);
        Assert.Equal(new ViewPoint(200, 150), new ViewPoint(Math.Round(leader[2].X, 6), Math.Round(leader[2].Y, 6))); // the area's right edge, level with the break point

        cloud.Tip = page.ToPdf(new ViewPoint(150, 230)); // its end dragged below the area: it ends on the bottom edge
        leader = LabelGeometry.CloudLeader(cloud, page, outline);
        Assert.Equal(new ViewPoint(150, 200), new ViewPoint(Math.Round(leader[2].X, 6), Math.Round(leader[2].Y, 6)));
    }

    [Fact]
    public void A_callout_has_its_leader_to_the_area_first_then_further_leaders_from_its_box_as_text_has()
    {
        var page = new PageGeometry(0, 0, 600, 800, 0);
        var cloud = new CloudMarkup
        {
            Vertices = [page.ToPdf(new ViewPoint(100, 100)), page.ToPdf(new ViewPoint(200, 200))], Shape = AreaShape.Box, Style = AreaLineStyle.Solid,
            TextPosition = page.ToPdf(new ViewPoint(300, 50)), Text = "Note", TagHeight = 60,
            Leaders = [new TextLeader(page.ToPdf(new ViewPoint(400, 300)), null, 4)],
        };
        var box = LabelGeometry.TagBox(cloud, page);
        Assert.Equal(110, box.Bottom, 6); // dragged taller than its one line
        var leaders = LabelGeometry.CloudLeaders(cloud, page, cloud.Outline(page));
        Assert.Equal(2, leaders.Count);
        Assert.Equal(LabelGeometry.CloudLeader(cloud, page, cloud.Outline(page)), leaders[0]);
        Assert.Equal(LabelGeometry.BoxPoints(box)[4], leaders[1][0]); // from the box's bottom right
        Assert.Equal(400, leaders[1][^1].X, 6);
    }

    [Fact]
    public void Text_in_a_box_taller_than_its_lines_sits_at_the_top_in_the_middle_or_at_the_bottom()
    {
        var page = new PageGeometry(0, 0, 600, 800, 0);
        var text = new TextMarkup { TextPosition = page.ToPdf(new ViewPoint(100, 100)), Text = "Note", FontSize = 10, BoxWidth = 80, BoxHeight = 100 };
        double spare = 100 - TextLayout.Measure("Note", 10).Height;
        Assert.Equal(0, LabelGeometry.TextDrop(text, page), 6);
        text.VerticalAlign = TextVerticalAlign.Middle;
        Assert.Equal(spare / 2, LabelGeometry.TextDrop(text, page), 6);
        text.VerticalAlign = TextVerticalAlign.Bottom;
        Assert.Equal(spare, LabelGeometry.TextDrop(text, page), 6);
        text.BoxHeight = null; // a box that fits its text has no room to spare
        Assert.Equal(0, LabelGeometry.TextDrop(text, page), 6);
    }

    [Fact]
    public void A_break_point_near_level_or_plumb_with_the_start_or_tip_squares_off_with_it()
    {
        ViewPoint start = new(100, 100), tip = new(300, 200);
        Assert.Equal(new ViewPoint(180, 100), LabelGeometry.SquaredKnee(new(180, 104), start, tip, 5)); // level with the start
        Assert.Equal(new ViewPoint(300, 100), LabelGeometry.SquaredKnee(new(297, 103), start, tip, 5)); // the corner of an L
        Assert.Equal(new ViewPoint(180, 150), LabelGeometry.SquaredKnee(new(180, 150), start, tip, 5)); // out of reach: stays
    }

    [Fact]
    public void A_leader_starts_at_one_of_the_eight_points_of_its_box_and_bends_at_its_break_point()
    {
        var page = new PageGeometry(0, 0, 600, 800, 0);
        var tag = new TextMarkup { TextPosition = page.ToPdf(new ViewPoint(100, 100)), Text = "Ribdeck", Leaders = [new(page.ToPdf(new ViewPoint(300, 200)), null, 4)] };
        var box = LabelGeometry.Frame(tag, page);
        Assert.Equal([new(box.Right, box.Bottom), new(300, 200)], LabelGeometry.Leaders(tag, page)[0]); // straight: box corner to tip
        Assert.Equal(4, LabelGeometry.NearestBoxPoint(box, new(300, 200)));
        Assert.Equal(7, LabelGeometry.NearestBoxPoint(box, new(0, (box.Top + box.Bottom) / 2)));

        // A second leader, bent, from the left side.
        tag.Leaders.Add(new(page.ToPdf(new ViewPoint(20, 300)), page.ToPdf(new ViewPoint(20, 120)), 7));
        var leaders = LabelGeometry.Leaders(tag, page);
        Assert.Equal(2, leaders[0].Length);
        Assert.Equal([new(box.Left, (box.Top + box.Bottom) / 2), new(20, 120), new(20, 300)], leaders[1].Select(point => new ViewPoint(Math.Round(point.X, 6), Math.Round(point.Y, 6))));
    }

    [Fact]
    public void Moving_a_cloud_moves_every_vertex()
    {
        var cloud = new CloudMarkup { Vertices = [new(0, 0), new(10, 0), new(10, 10)] };
        cloud.MoveBy(1, 2);
        Assert.Equal([new PdfPoint(1, 2), new PdfPoint(11, 2), new PdfPoint(11, 12)], cloud.Vertices);
    }
}
