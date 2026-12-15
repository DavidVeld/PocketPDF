namespace PurpleStreamPDF.Core.Tests;

/// <summary>
/// <see cref="ReportLayout"/> on pages made of characters placed by hand: every character is half the font size wide,
/// a space is one character wide, and a line ends with PDFium's line break.
/// </summary>
public class ReportLayoutTests
{
    const double PageWidth = 595, PageHeight = 842;

    /// <summary>A line of text starting at <paramref name="x"/>, its top at <paramref name="top"/>.</summary>
    static IEnumerable<StyledCharacter> Text(string text, double x, double top, double size = 10, bool bold = false)
    {
        foreach (char c in text)
        {
            yield return c == ' '
                ? new StyledCharacter(' ', default, 0, false, false, "", 0)
                : new StyledCharacter(c, new ViewRect(x, top, x + size / 2, top + size * 1.15), size, bold, false, "Helvetica", 0);
            x += size / 2;
        }
        yield return new StyledCharacter('\n', default, 0, false, false, "", 0);
    }

    /// <summary>One line of 10 pt text in parts, each starting at its x, as PDFium reads it: a space between the parts.</summary>
    static IEnumerable<StyledCharacter> Parts(double top, params (double X, string Text)[] parts) =>
        parts.SelectMany((part, index) => (index > 0 ? [new StyledCharacter(' ', default, 0, false, false, "", 0)] : Enumerable.Empty<StyledCharacter>())
            .Concat(Text(part.Text, part.X, top).SkipLast(1)))
        .Append(new StyledCharacter('\n', default, 0, false, false, "", 0));

    /// <summary>Lines of 10 pt text, 14 pt apart, from <paramref name="top"/> down.</summary>
    static IEnumerable<StyledCharacter> Lines(double x, double top, params string[] lines) =>
        lines.SelectMany((line, index) => Text(line, x, top + 14 * index));

    static ReportPage Page(IEnumerable<StyledCharacter> characters, IReadOnlyList<ReportImage>? images = null) =>
        new(PageWidth, PageHeight, characters.ToList(), images ?? []);

    static List<ReportParagraph> Paragraphs(ReportDocument report) => report.Blocks.OfType<ReportParagraph>().ToList();

    /// <summary>80 characters: a full line from 72 to 472.</summary>
    static readonly string FullLine = "This line of text is exactly eighty characters long so it runs to the right edge";

    [Fact]
    public void Paragraphs_are_centred_right_aligned_or_justified_from_where_their_lines_sit()
    {
        Assert.Equal(80, FullLine.Length);
        var report = ReportLayout.Build([Page(
            Text("Centred", 254.5, 100)
            .Concat(Lines(72, 130, FullLine, FullLine, FullLine, "and a short last line."))
            .Concat(Text("14 December 2026", 392, 220)))]);
        var paragraphs = Paragraphs(report);
        Assert.Equal([ReportAlignment.Centre, ReportAlignment.Justify, ReportAlignment.Right], paragraphs.Select(p => p.Alignment));
    }

    [Fact]
    public void The_gap_above_a_paragraph_and_its_indents_are_measured()
    {
        var report = ReportLayout.Build([Page(
            Lines(72, 100, FullLine, "ends here.")
            .Concat(Text("An indented first line, then", 92, 140)).Concat(Text(FullLine, 72, 154)))]);
        var paragraphs = Paragraphs(report);
        Assert.Equal(2, paragraphs.Count);
        // 14 pt pitch with 11.5 pt high lines: 2.5 pt between lines. The second paragraph starts 12 pt lower than a next line would.
        Assert.Equal(12, paragraphs[1].SpaceBefore);
        Assert.Equal(0, paragraphs[1].LeftIndent);
        Assert.Equal(20, paragraphs[1].FirstLineIndent);
    }

    [Fact]
    public void Numbered_and_bulleted_lines_become_list_items_with_levels_and_restarts()
    {
        var report = ReportLayout.Build([Page(
            Parts(100, (72, "1."), (90, "First item that runs on")).Concat(Text("over two lines.", 90, 114))
            .Concat(Parts(128, (90, "a)"), (108, "A sub item.")))
            .Concat(Parts(142, (72, "2."), (90, "Second item.")))
            .Concat(Text("Not a list.", 72, 170))
            .Concat(Parts(198, (72, "-"), (90, "A bullet."))))]);
        var paragraphs = Paragraphs(report);
        Assert.Equal(["First item that runs on over two lines.", "A sub item.", "Second item.", "Not a list.", "A bullet."], paragraphs.Select(p => p.Text));
        var lists = paragraphs.Select(p => p.List).ToList();
        Assert.Equal(new ReportList("decimal", "%1.", 0, 1, true), lists[0]);
        Assert.Equal(new ReportList("lowerLetter", "%1)", 1, 1, true), lists[1]);
        Assert.Equal(new ReportList("decimal", "%1.", 0, 2, false), lists[2]);
        Assert.Null(lists[3]);
        Assert.Equal("bullet", lists[4]!.Format);
        Assert.Equal(18, paragraphs[0].LeftIndent);
        Assert.Equal(-18, paragraphs[0].FirstLineIndent);
    }

    [Fact]
    public void A_line_under_a_table_row_in_its_later_columns_carries_on_that_rows_cells()
    {
        var report = ReportLayout.Build([Page(
            Parts(100, (72, "Item"), (250, "Qty"), (350, "Notes"))
            .Concat(Parts(114, (72, "Beam"), (250, "4"), (350, "Steel beam to")))
            .Concat(Text("be replaced", 350, 128))
            .Concat(Parts(142, (72, "Column"), (250, "2"), (350, "Sound"))))]);
        var table = Assert.Single(report.Blocks.OfType<ReportTable>());
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("Steel beam to be replaced", table.CellText(1, 2));
        Assert.Equal("Sound", table.CellText(2, 2));
    }

    [Fact]
    public void Two_columns_are_read_down_the_left_first()
    {
        // PDFium reads across: each row has a left and a right column line, apart by a gutter.
        string[] left = ["Left column first line of the text", "left column second line of text", "left column third line of the text", "left column fourth line of text", "left column ends here."];
        string[] right = ["Right column first line of text", "right column second line of text", "right column third line of text", "right column fourth line of text", "right column ends here."];
        var characters = new List<StyledCharacter>();
        characters.AddRange(Text("A title across both columns", 72, 70, size: 14));
        for (int row = 0; row < 5; row++)
        {
            characters.AddRange(Text(left[row], 72, 100 + 14 * row).SkipLast(1));
            characters.Add(new StyledCharacter(' ', default, 0, false, false, "", 0));
            characters.AddRange(Text(right[row], 300, 100 + 14 * row));
        }
        var paragraphs = Paragraphs(ReportLayout.Build([Page(characters)]));
        Assert.Equal(
        [
            "A title across both columns",
            string.Join(" ", left),
            string.Join(" ", right),
        ], paragraphs.Select(p => p.Text));
        Assert.Empty(ReportLayout.Build([Page(characters)]).Blocks.OfType<ReportTable>());
    }

    [Fact]
    public void A_contents_line_is_its_title_a_dotted_tab_and_its_page()
    {
        var report = ReportLayout.Build([Page(Lines(72, 100, "1 Introduction .................. 3", "2.1 Deck ...................... 12", FullLine))]);
        var paragraphs = Paragraphs(report);
        Assert.True(paragraphs[0].IsContentsEntry);
        Assert.Equal("1 Introduction\t3", paragraphs[0].Text);
        Assert.Equal("2.1 Deck\t12", paragraphs[1].Text);
        var tab = Assert.Single(paragraphs[0].TabStops);
        Assert.True(tab.DotLeader);
        Assert.Equal(ReportTabKind.Right, tab.Kind);
        Assert.False(paragraphs[2].IsContentsEntry);
    }

    [Fact]
    public void Repeating_lines_become_the_header_and_footer_with_page_number_fields()
    {
        ReportPage Numbered(int page) => Page(
            Parts(30, (72, "Survey report"), (447, "Rev B"))
            .Concat(Lines(72, 100, FullLine, FullLine))
            .Concat(Text($"Page {page} of 2", 260, 810)));
        var report = ReportLayout.Build([Numbered(1), Numbered(2)]);
        Assert.DoesNotContain(Paragraphs(report), p => p.Text.Contains("Page") || p.Text.Contains("Survey"));

        var header = Assert.Single(report.Header);
        Assert.Equal("Survey report\t\tRev B", header.Text);
        Assert.Equal(2, header.TabStops.Count);
        var footer = Assert.Single(report.Footer);
        Assert.Equal(ReportAlignment.Centre, footer.Alignment);
        Assert.Equal(["Page ", "2", " of ", "2"], footer.Runs.Select(run => run.Text));
        Assert.Equal([null, "PAGE", null, "NUMPAGES"], footer.Runs.Select(run => run.Field));
    }

    [Fact]
    public void A_page_that_ends_short_starts_the_next_on_a_new_page()
    {
        var report = ReportLayout.Build([Page(Lines(72, 100, "Cover page.")), Page(Text("1 Introduction", 72, 100, size: 16).Concat(Lines(72, 130, FullLine)))]);
        Assert.IsType<ReportPageBreak>(report.Blocks[1]);
        Assert.Equal("1 Introduction", ((ReportParagraph)report.Blocks[2]).Text);
    }

    [Fact]
    public void Every_page_starts_a_new_page_set_as_far_down_as_it_was_and_the_line_pitch_is_kept()
    {
        // Two pages of body text 14 pt apart, the first full to its foot, the second starting 40 pt below the text's top.
        var full = Enumerable.Range(0, 47).Select(_ => FullLine).Append("and the page ends here.").ToArray();
        var report = ReportLayout.Build([Page(Lines(72, 72, full)), Page(Lines(72, 112, "The second page starts lower down."))]);
        Assert.Equal(3, report.Blocks.Count);
        Assert.IsType<ReportPageBreak>(report.Blocks[1]);
        Assert.Equal(40, ((ReportParagraph)report.Blocks[2]).SpaceBefore);
        Assert.Equal(14, report.LinePitch);
        // The lowest line ends 98 pt above the foot, but the bottom margin is only room to spare: half an inch at most.
        Assert.Equal(36, report.Margins.Bottom);
    }

    [Fact]
    public void Text_under_a_figure_goes_with_its_picture()
    {
        var figure = new ReportImage(new ViewRect(100, 200, 300, 400), [], 1, 1, IsFigure: true);
        var report = ReportLayout.Build([Page(Lines(72, 100, "Above the chart.").Concat(Text("Load", 150, 250)).Concat(Lines(72, 450, "Below it.")), [figure])]);
        Assert.Equal(["Above the chart.", "Below it."], Paragraphs(report).Select(p => p.Text));
        Assert.IsType<ReportPicture>(report.Blocks[1]);
    }

    [Fact]
    public void Ruled_grids_with_text_in_their_cells_are_tables_and_curves_are_figures()
    {
        // A 2 x 2 grid of thin lines, with text in each cell; and a circle drawn as four curves.
        static ReportPath Rule(double x1, double y1, double x2, double y2) =>
            new(ViewRect.Around([new ViewPoint(x1, y1), new ViewPoint(x2, y2)]), [new ViewSegment(new ViewPoint(x1, y1), new ViewPoint(x2, y2))], false, true);
        var paths = new List<ReportPath>
        {
            Rule(72, 100, 300, 100), Rule(72, 130, 300, 130), Rule(72, 160, 300, 160),
            Rule(72, 100, 72, 160), Rule(180, 100, 180, 160), Rule(300, 100, 300, 160),
        };
        var circle = Enumerable.Range(0, 32).Select(i => new ViewPoint(400 + 50 * Math.Cos(i * Math.PI / 16), 500 + 50 * Math.Sin(i * Math.PI / 16))).ToList();
        paths.Add(new ReportPath(ViewRect.Around(circle), circle.Zip(circle.Skip(1).Append(circle[0]), (a, b) => new ViewSegment(a, b)).ToList(), false, true));
        var characters = Text("Element", 80, 108).Concat(Text("Rating", 190, 108)).Concat(Text("Deck", 80, 138)).Concat(Text("Fair", 190, 138))
            .Concat(Lines(72, 200, FullLine)).ToList();
        var page = new ReportPage(PageWidth, PageHeight, characters, [], paths);

        var figure = Assert.Single(ReportLayout.FigureAreas(page));
        Assert.InRange(figure.Left, 340, 352);
        Assert.InRange(figure.Right, 448, 460);

        var table = Assert.Single(ReportLayout.Build([page]).Blocks.OfType<ReportTable>());
        Assert.Equal([108.0, 120.0], table.ColumnWidths);
        Assert.Equal("Rating", table.CellText(0, 1));
        Assert.Equal("Fair", table.CellText(1, 1));
    }
}
