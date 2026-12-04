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
        Assert.Equal(new PdfPoint(50, 250), arrow.Start); // the head is on Start: the "to" point
        Assert.Equal(LineEnding.Arrow, arrow.Ending);
        Assert.Equal(AreaShape.Polygon, Assert.IsType<CloudMarkup>(markups[2]).Shape);
        Assert.Equal(8, Assert.IsType<TextMarkup>(markups[3]).FontSize);
        var highlight = Assert.IsType<HighlightMarkup>(markups[4]);
        Assert.Equal(10, highlight.Thickness);
        Assert.Equal(275, highlight.Points[0].Y);
        Assert.All(markups, markup => Assert.Equal("AI (tester)", markup.Author));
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

    [Fact]
    public void Points_off_the_page_and_bad_colours_are_refused()
    {
        Assert.Contains("off the page", Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("line", [[1, 1], [500, 1]])], Page, "AI")).Message);
        Assert.Contains("#RRGGBB", Assert.Throws<ArgumentException>(() => AssistantTools.ToMarkups([new("line", [[1, 1], [2, 1]], Color: "red")], Page, "AI")).Message);
    }
}
