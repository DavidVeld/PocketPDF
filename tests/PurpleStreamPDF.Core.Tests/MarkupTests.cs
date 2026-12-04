namespace PurpleStreamPDF.Core.Tests;

public class MarkupTests
{
    [Fact]
    public void Moving_a_tag_moves_its_tip_break_point_and_box_together()
    {
        var tag = new TextMarkup { ArrowTip = new(10, 20), Knee = new(30, 20), TextPosition = new(50, 60) };
        tag.MoveBy(5, -5);
        Assert.Equal(new PdfPoint(15, 15), tag.ArrowTip);
        Assert.Equal(new PdfPoint(35, 15), tag.Knee);
        Assert.Equal(new PdfPoint(55, 55), tag.TextPosition);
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
        var tag = new TextMarkup { TextPosition = page.ToPdf(new ViewPoint(100, 100)), Text = "Ribdeck", ArrowTip = page.ToPdf(new ViewPoint(300, 200)), LeaderStart = 4 };
        var box = LabelGeometry.Frame(tag, page);
        Assert.Equal([new(box.Right, box.Bottom), new(300, 200)], LabelGeometry.Leader(tag, page)); // straight: box corner to tip
        Assert.Equal(4, LabelGeometry.NearestBoxPoint(box, new(300, 200)));
        Assert.Equal(7, LabelGeometry.NearestBoxPoint(box, new(0, (box.Top + box.Bottom) / 2)));

        tag.Knee = page.ToPdf(new ViewPoint(250, 120));
        var leader = LabelGeometry.Leader(tag, page);
        Assert.Equal(3, leader.Length);
        Assert.Equal(250, leader[1].X, 6);
        Assert.Equal(120, leader[1].Y, 6);
    }

    [Fact]
    public void Moving_a_cloud_moves_every_vertex()
    {
        var cloud = new CloudMarkup { Vertices = [new(0, 0), new(10, 0), new(10, 10)] };
        cloud.MoveBy(1, 2);
        Assert.Equal([new PdfPoint(1, 2), new PdfPoint(11, 2), new PdfPoint(11, 12)], cloud.Vertices);
    }
}
