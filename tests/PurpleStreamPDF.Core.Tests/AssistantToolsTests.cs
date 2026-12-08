namespace PurpleStreamPDF.Core.Tests;

public class AssistantToolsTests
{
    static PageText ReadText(TestPdf pdf) => new PdfRenderer(File.ReadAllBytes(pdf.FilePath)).GetText(0);

    static readonly PageGeometry Page = new(0, 0, 400, 300, 0); // shown 400 wide and 300 high, y down from the top

    [Fact]
    public void Lines_give_each_line_of_text_with_its_box()
    {
        using var pdf = TestPdf.CreateWithText();
        var lines = AssistantTools.Lines(ReadText(pdf));
        Assert.Equal(["Hello world", "Second line", "Gap Here"], lines.Select(line => line.Text));
        var hello = lines[0].Lines[0];
        Assert.InRange(hello.Left, 49, 51); // drawn from x 50, baseline 250 up from the bottom: 50 down from the top
        Assert.InRange(hello.Bottom, 49, 54);
    }

    [Fact]
    public void Plain_and_regex_search_find_text_with_its_boxes()
    {
        using var pdf = TestPdf.CreateWithText();
        var text = ReadText(pdf);
        Assert.Equal(["line"], AssistantTools.FindText(text, "LINE", isRegex: false, matchCase: false).Select(hit => hit.Text));
        Assert.Empty(AssistantTools.FindText(text, "LINE", isRegex: false, matchCase: true));
        var hits = AssistantTools.FindText(text, @"\b[A-Z]\w+ (world|line)", isRegex: true, matchCase: true);
        Assert.Equal(["Hello world", "Second line"], hits.Select(hit => hit.Text));
        Assert.All(hits, hit => Assert.Single(hit.Lines));
    }

    [Fact]
    public void A_regex_over_a_line_end_gives_a_box_per_line()
    {
        using var pdf = TestPdf.CreateWithText();
        var hit = Assert.Single(AssistantTools.FindText(ReadText(pdf), @"world\s+Second", isRegex: true, matchCase: false));
        Assert.Equal(2, hit.Lines.Count);
    }

    [Fact]
    public void Markups_go_where_asked_in_page_points_from_the_top_left()
    {
        var markups = AssistantTools.ToMarkups(
        [
            new("rectangle", [[10, 20], [110, 70]], Color: "#00ff00"),
            new("arrow", [[10, 10], [50, 50]]),
            new("cloud", [[10, 10], [50, 10], [30, 40]]),
            new("text", [[100, 100]], Text: "Check this", FontSize: 8),
            new("highlight", [[10, 20], [110, 30]]),
            new("pen", [[1, 1], [2, 2], [3, 1]]),
        ], Page, "AI (tester)");

        var rectangle = Assert.IsType<RectangleMarkup>(markups[0]);
        Assert.Equal(new PdfPoint(10, 280), rectangle.Corner1); // PDF space counts up from the bottom
        Assert.Equal("#00FF00", rectangle.Color);
        var arrow = Assert.IsType<LineMarkup>(markups[1]);
        Assert.Equal((new PdfPoint(10, 290), new PdfPoint(50, 250)), (arrow.Start, arrow.End)); // from the tail to the head, as drawn
        Assert.Equal((LineEnding.None, LineEnding.Arrow), (arrow.StartEnding, arrow.Ending));
        Assert.Equal(AreaShape.Polygon, Assert.IsType<CloudMarkup>(markups[2]).Shape);
        Assert.Equal(8, Assert.IsType<TextMarkup>(markups[3]).FontSize);
        var highlight = Assert.IsType<HighlightMarkup>(markups[4]);
        Assert.Equal(10, highlight.Thickness);
        Assert.Equal(275, highlight.Points[0].Y);
        Assert.All(markups, markup => Assert.Equal("AI (tester)", markup.Author));
    }

    [Fact]
    public void CAD_lines_and_circles_go_on_the_CAD_layer_and_list_as_added()
    {
        var markups = AssistantTools.ToMarkups(
        [
            new("cadLine", [[10, 10], [50, 10], [50, 40]], Closed: true),
            new("cadCircle", [[100, 100], [100, 120]]),
        ], Page, "AI");
        Assert.True(Assert.IsType<CadLineMarkup>(markups[0]).Closed);
        Assert.Equal(20, Assert.IsType<CadCircleMarkup>(markups[1]).Radius, 6);

        var listed = AssistantTools.ListMarkups(TwoPages(markups), 0);
        Assert.Equal(["cadLine", "cadCircle"], listed.Select(info => info.Type));
        Assert.Equal([100.0, 100.0], listed[1].Points[0]); // the centre first, as added
        Assert.Contains("on its centre", Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("cadCircle", [[5, 5], [5, 5]])], Page, "AI")).Message);
    }

    [Fact]
    public void A_dimension_measures_at_the_pages_scale_in_its_style_and_lists_as_added()
    {
        var style = new CadDimensionMarkup { MmPerPoint = DrawingScale.FromRatio(10), Color = "#0000FF", TextSize = 6 };
        var dimension = Assert.IsType<CadDimensionMarkup>(Assert.Single(
            AssistantTools.ToMarkups([new("cadDimension", [[100, 100], [100 + 72 / 2.54, 100], [150, 80]])], Page, "AI", style)));
        Assert.Equal(100, dimension.LengthMm, 6); // 1 cm on paper at 1:10
        Assert.Equal(("#0000FF", 6.0), (dimension.Color, dimension.TextSize));
        Assert.Equal(20, Math.Abs(dimension.Offset), 6);

        var listed = Assert.Single(AssistantTools.ListMarkups(TwoPages([dimension]), 0));
        Assert.Equal("cadDimension", listed.Type);
        Assert.Equal(80, listed.Points[2][1]); // the line runs 20 above the points measured
        Assert.Contains("needs 3 points", Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("cadDimension", [[1, 1], [2, 2]])], Page, "AI")).Message);
    }

    [Theory]
    [InlineData("star", "unknown type")]
    [InlineData("rectangle", "needs 2 points")]
    [InlineData("text", "needs text")]
    public void A_bad_markup_says_what_is_wrong(string type, string message)
    {
        var exception = Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new(type, [[1, 1]])], Page, "AI"));
        Assert.Contains(message, exception.Message);
    }

    static LoadedPdf TwoPages(params List<Markup>[] markups) =>
        new([], [Page, Page], new() { [0] = markups[0], [1] = markups.Length > 1 ? markups[1] : [] });

    [Fact]
    public void Listing_gives_ids_types_and_points_in_the_order_add_markups_takes_them()
    {
        var added = AssistantTools.ToMarkups([new("arrow", [[10, 10], [50, 50]], Subject: "UB"), new("text", [[100, 100]], Text: "Note")], Page, "AI");
        var loaded = TwoPages(added, [new MeasureMarkup { Points = [new(0, 0), new(10, 0)], Author = "dv" }]);

        var all = AssistantTools.ListMarkups(loaded, pageIndex: null);
        Assert.Equal(["arrow", "text", "measure"], all.Select(info => info.Type));
        Assert.Equal([2], all.Where(info => info.Type == "measure").Select(info => info.Page));
        Assert.Equal([[10.0, 10.0], [50.0, 50.0]], all[0].Points); // tail first, as added
        Assert.True(all[1].Bounds.Right > 100); // the text's box, not just its corner
        Assert.Equal(all[0].Id, AssistantTools.ListMarkups(loaded, 0).First().Id); // the same id each time

        Assert.Equal(["arrow"], AssistantTools.ListMarkups(loaded, null, subject: "ub").Select(info => info.Type));
        Assert.Equal(["measure"], AssistantTools.ListMarkups(loaded, null, author: "DV").Select(info => info.Type));
        Assert.Equal(["text"], AssistantTools.ListMarkups(loaded, 0, type: "Text").Select(info => info.Type));
    }

    [Fact]
    public void Changes_keep_the_id_and_are_stamped_with_who_made_them()
    {
        var loaded = TwoPages(AssistantTools.ToMarkups([new("text", [[100, 100]], Text: "Old"), new("rectangle", [[10, 10], [20, 20]])], Page, "AI"));
        var ids = AssistantTools.ListMarkups(loaded, 0).Select(info => info.Id).ToList();

        var pages = AssistantTools.UpdateMarkups(loaded,
            [new(ids[0], Text: "New", Color: "#0000ff", FontSize: 20), new(ids[1], MoveBy: [5, 10])], "dv (AI)");

        Assert.Equal([0], pages);
        var text = Assert.IsType<TextMarkup>(loaded.MarkupsByPage[0][0]);
        Assert.Equal(("New", "#0000FF", 20.0, "dv (AI)"), (text.Text, text.Color, text.FontSize, text.ModifiedBy));
        Assert.Equal(new PdfPoint(15, 280), Assert.IsType<RectangleMarkup>(loaded.MarkupsByPage[0][1]).Corner1); // 10 down is 10 lower in PDF space
        Assert.Equal(ids, AssistantTools.ListMarkups(loaded, 0).Select(info => info.Id));
    }

    [Fact]
    public void A_bad_change_changes_nothing()
    {
        var loaded = TwoPages(AssistantTools.ToMarkups([new("text", [[100, 100]], Text: "Keep"), new("line", [[10, 10], [20, 20]])], Page, "AI"));
        var ids = AssistantTools.ListMarkups(loaded, 0).Select(info => info.Id).ToList();

        var exception = Assert.Throws<ArgumentException>(() => AssistantTools.UpdateMarkups(loaded, [new(ids[0], Text: "Gone"), new(ids[1], Text: "Lines have none")], "AI"));
        Assert.Contains("only text and clouds", exception.Message);
        Assert.Contains("off the page", Assert.Throws<ArgumentException>(() => AssistantTools.UpdateMarkups(loaded, [new(ids[1], MoveBy: [-50, 0])], "AI")).Message);
        Assert.Equal("Keep", ((TextMarkup)loaded.MarkupsByPage[0][0]).Text);
        Assert.Equal(new PdfPoint(10, 290), ((LineMarkup)loaded.MarkupsByPage[0][1]).Start);
    }

    [Fact]
    public void Deleting_takes_the_markups_off_their_pages_and_an_unknown_id_deletes_nothing()
    {
        var loaded = TwoPages(AssistantTools.ToMarkups([new("line", [[1, 1], [2, 2]]), new("line", [[3, 3], [4, 4]])], Page, "AI"),
            AssistantTools.ToMarkups([new("line", [[5, 5], [6, 6]])], Page, "AI"));
        var ids = AssistantTools.ListMarkups(loaded, null).Select(info => info.Id).ToList();

        Assert.Contains("no markup", Assert.Throws<ArgumentException>(() => AssistantTools.DeleteMarkups(loaded, [ids[0], "m0"])).Message);
        Assert.Equal(3, loaded.MarkupsByPage.Values.Sum(markups => markups.Count));

        Assert.Equal([0, 1], AssistantTools.DeleteMarkups(loaded, [ids[0], ids[2]]).Order());
        Assert.Equal([ids[1]], AssistantTools.ListMarkups(loaded, null).Select(info => info.Id));
    }

    [Fact]
    public void Points_off_the_page_and_bad_colours_are_refused()
    {
        Assert.Contains("off the page", Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("line", [[1, 1], [500, 1]])], Page, "AI")).Message);
        Assert.Contains("#RRGGBB", Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("line", [[1, 1], [2, 1]], Color: "red")], Page, "AI")).Message);
    }

    [Fact]
    public void Hatches_leaders_and_arrows_come_out_as_in_the_app()
    {
        var markups = AssistantTools.ToMarkups(
        [
            new("cadHatch", [[10, 10], [110, 10], [110, 60], [10, 60]], Pattern: "crosshatch", Spacing: 4),
            new("text", [[200, 20], [180, 50], [150, 80]], Text: "EXISTING SLAB"),
            new("arrow", [[10, 200], [60, 250]]),
            new("arrow", [[10, 200], [60, 250]], LineWidth: 2),
        ], Page, "me");
        var hatch = Assert.IsType<CadHatchMarkup>(markups[0]);
        Assert.Equal((HatchPattern.Crosshatch, 4.0, 4), (hatch.Pattern, hatch.Spacing, hatch.Boundary.Count));
        var note = Assert.IsType<TextMarkup>(markups[1]);
        Assert.Equal(Page.ToPdf(new ViewPoint(150, 80)), note.Leaders[0].Tip);
        Assert.Equal(Page.ToPdf(new ViewPoint(180, 50)), note.Leaders[0].Knee);
        Assert.Equal(LabelGeometry.LeaderWidth, note.LineWidth);
        Assert.Equal(LabelGeometry.LeaderWidth, markups[2].LineWidth);
        Assert.Equal(2, markups[3].LineWidth); // asked for
        Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("cadHatch", [[10, 10], [110, 10], [110, 60]], Pattern: "dots")], Page, "me"));
    }

    [Fact]
    public void A_symbol_goes_with_its_middle_where_asked_at_the_page_scale()
    {
        var beam = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", "UB", "UB.script")).Single(symbol => symbol.Name == "UB 305x165x40").Drawing;
        double mmPerPoint = DrawingScale.FromRatio(10);
        var (markups, box) = AssistantTools.PlaceSymbol(beam, Page, new ViewPoint(200, 150), mmPerPoint, 0, "#000000", 1);
        Assert.Contains(markups, markup => markup is CadHatchMarkup);
        Assert.InRange((box.Left + box.Right) / 2, 199.5, 200.5);
        Assert.InRange((box.Top + box.Bottom) / 2, 149.5, 150.5);
        Assert.InRange(box.Bottom - box.Top, 303.4 / mmPerPoint, 303.4 / mmPerPoint * 1.3); // its depth at 1:10, with the centre lines running past
        var (_, turned) = AssistantTools.PlaceSymbol(beam, Page, new ViewPoint(200, 150), mmPerPoint, 1, "#000000", 1);
        Assert.True(turned.Right - turned.Left > turned.Bottom - turned.Top); // on its side
        Assert.Throws<ArgumentException>(() => AssistantTools.PlaceSymbol(beam, Page, new ViewPoint(5, 5), mmPerPoint, 0, "#000000", 1));
    }
}
