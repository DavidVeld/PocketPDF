using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfSharp.Pdf;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PurpleStreamPDF.Core.Tests;

public class WordExportTests
{
    /// <summary>
    /// Two A4 pages of a small report, in Helvetica: a header and a page footer on both; a 20 pt title; a 14 pt heading;
    /// a 10 pt paragraph over three lines with an italic word and a word split by a hyphen; a second paragraph; a bold
    /// heading at body size; a three by three table; a picture; and a paragraph that runs on over the page break.
    /// </summary>
    static byte[] ReportPdf()
    {
        using var document = new PdfDocument();
        var fonts = new PdfDictionary(document);
        foreach (var (key, baseFont) in new[] { ("/F1", "/Helvetica"), ("/F2", "/Helvetica-Bold"), ("/F3", "/Helvetica-Oblique") })
        {
            var font = new PdfDictionary(document);
            font.Elements["/Type"] = new PdfName("/Font");
            font.Elements["/Subtype"] = new PdfName("/Type1");
            font.Elements["/BaseFont"] = new PdfName(baseFont);
            document.Internals.AddObject(font);
            fonts.Elements[key] = font.Reference!;
        }
        var image = new PdfDictionary(document);
        image.Elements["/Type"] = new PdfName("/XObject");
        image.Elements["/Subtype"] = new PdfName("/Image");
        image.Elements["/Width"] = new PdfInteger(2);
        image.Elements["/Height"] = new PdfInteger(2);
        image.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
        image.Elements["/BitsPerComponent"] = new PdfInteger(8);
        image.CreateStream([255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255]);
        document.Internals.AddObject(image);

        static string Line(string font, double size, double x, double y, string text) => $"BT {font} {size} Tf {x} {y} Td ({text}) Tj ET\n";
        static string Furniture(int page) => Line("/F1", 9, 72, 810, "Project report - draft") + Line("/F1", 9, 280, 30, $"Page {page} of 2");

        string first = Furniture(1)
            + Line("/F2", 20, 72, 760, "Site Report")
            + Line("/F2", 14, 72, 725, "1 Introduction")
            + Line("/F1", 10, 72, 700, "This report sets out the findings of the visit made to")
            + "BT /F1 10 Tf 72 688 Td (the site. The walls were in ) Tj /F3 10 Tf (good) Tj /F1 10 Tf ( con-) Tj ET\n"
            + Line("/F1", 10, 72, 676, "dition throughout.")
            + Line("/F1", 10, 72, 664, "A second paragraph follows straight after the first one.")
            + Line("/F2", 10, 72, 635, "Findings")
            + Line("/F1", 10, 72, 610, "Item") + Line("/F1", 10, 250, 610, "Qty") + Line("/F1", 10, 400, 610, "Rate")
            + Line("/F1", 10, 72, 598, "Beam") + Line("/F1", 10, 250, 598, "4") + Line("/F1", 10, 400, 598, "120")
            + Line("/F1", 10, 72, 586, "Column") + Line("/F1", 10, 250, 586, "2") + Line("/F1", 10, 400, 586, "95")
            + "q 100 0 0 80 72 450 cm /Im1 Do Q\n"
            + Line("/F1", 10, 72, 400, "This paragraph runs on over the");
        string second = Furniture(2) + Line("/F1", 10, 72, 760, "page break and ends here.");

        foreach (var content in new[] { first, second })
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 595, 842);
            page.Resources.Elements["/Font"] = fonts;
            var xObjects = new PdfDictionary(document);
            xObjects.Elements["/Im1"] = image.Reference!;
            page.Resources.Elements["/XObject"] = xObjects;
            page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    static ReportDocument ReadReport() => WordExport.Read(new PdfRenderer(ReportPdf()));

    [Fact]
    public void Reads_headings_by_size_and_bold_body_text_as_the_next_level()
    {
        var report = ReadReport();
        var headings = report.Blocks.OfType<ReportParagraph>().Where(p => p.HeadingLevel > 0).Select(p => (p.HeadingLevel, p.Text)).ToList();
        Assert.Equal([(1, "Site Report"), (2, "1 Introduction"), (3, "Findings")], headings);
        Assert.Equal(10, report.BodyFontSize);
        Assert.Equal("Helvetica", report.BodyFont);
        Assert.Equal([20.0, 14.0], report.HeadingSizes);
    }

    [Fact]
    public void Joins_lines_into_paragraphs_and_mends_words_split_by_a_hyphen()
    {
        var body = ReadReport().Blocks.OfType<ReportParagraph>().Where(p => p.HeadingLevel == 0).Select(p => p.Text).ToList();
        Assert.Equal(
        [
            "This report sets out the findings of the visit made to the site. The walls were in good condition throughout.",
            "A second paragraph follows straight after the first one.",
            "This paragraph runs on over the page break and ends here.",
        ], body);
    }

    [Fact]
    public void Leaves_out_headers_and_footers_that_repeat_on_every_page()
    {
        var text = string.Join("\n", ReadReport().Blocks.OfType<ReportParagraph>().Select(p => p.Text));
        Assert.DoesNotContain("Project report", text);
        Assert.DoesNotContain("Page 1", text);
    }

    [Fact]
    public void Lines_split_into_aligned_parts_become_a_table()
    {
        var table = Assert.Single(ReadReport().Blocks.OfType<ReportTable>());
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(3, table.ColumnCount);
        Assert.Equal(["Item", "Qty", "Rate"], Enumerable.Range(0, 3).Select(column => table.CellText(0, column)));
        Assert.Equal(["Column", "2", "95"], Enumerable.Range(0, 3).Select(column => table.CellText(2, column)));
    }

    [Fact]
    public void Pictures_sit_in_reading_order_at_their_size_on_the_page()
    {
        var blocks = ReadReport().Blocks;
        int picture = blocks.ToList().FindIndex(block => block is ReportPicture);
        Assert.True(picture > 0);
        Assert.IsType<ReportTable>(blocks[picture - 1]);
        var image = ((ReportPicture)blocks[picture]).Image;
        Assert.Equal(100, image.Box.Width, 0.5);
        Assert.Equal(80, image.Box.Height, 0.5);
        Assert.Equal((byte)0x89, image.Png[0]);
    }

    [Fact]
    public void Writes_a_Word_file_with_heading_styles_runs_a_table_and_a_picture()
    {
        var report = ReadReport();
        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var main = word.MainDocumentPart!;
        var body = main.Document!.Body!;

        var paragraphs = body.Elements<Paragraph>().ToList();
        var title = paragraphs.First(p => p.InnerText == "Site Report");
        Assert.Equal("Heading1", title.ParagraphProperties?.ParagraphStyleId?.Val?.Value);
        var styles = main.StyleDefinitionsPart!.Styles!.Elements<Style>().Select(style => style.StyleId?.Value).ToList();
        Assert.Contains("Heading3", styles);
        Assert.Contains("TableGrid", styles);

        var italic = body.Descendants<Run>().Single(run => run.RunProperties?.Italic != null);
        Assert.Equal("good", italic.InnerText);

        var table = Assert.Single(body.Elements<W.Table>());
        Assert.Equal(3, table.Elements<TableRow>().Count());
        Assert.Equal("Beam", table.Elements<TableRow>().ElementAt(1).Elements<TableCell>().First().InnerText);

        var imagePart = Assert.Single(main.ImageParts);
        Assert.Equal("image/png", imagePart.ContentType);
        var section = body.Elements<SectionProperties>().Single();
        Assert.Equal(595u * 20, section.GetFirstChild<PageSize>()!.Width!.Value);
    }

    [Fact]
    public void A_scanned_page_becomes_its_picture()
    {
        var page = new ReportPage(595, 842, [], [new ReportImage(new ViewRect(0, 0, 595, 842), PngEncoder.Encode(new byte[4], 1, 1), 1, 1)]);
        var report = ReportLayout.Build([page]);
        Assert.IsType<ReportPicture>(Assert.Single(report.Blocks));
        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        Assert.Single(word.MainDocumentPart!.ImageParts);
    }

    /// <summary>
    /// Two A4 pages in Helvetica with a header and a "Page n of 2" footer. Page 1: a numbered list; a table ruled with
    /// lines, its last row one cell across both columns; and a circle drawn with curves, labelled "Load" inside.
    /// Page 2: a paragraph.
    /// </summary>
    static byte[] SurveyPdf()
    {
        using var document = new PdfDocument();
        var fonts = new PdfDictionary(document);
        var font = new PdfDictionary(document);
        font.Elements["/Type"] = new PdfName("/Font");
        font.Elements["/Subtype"] = new PdfName("/Type1");
        font.Elements["/BaseFont"] = new PdfName("/Helvetica");
        document.Internals.AddObject(font);
        fonts.Elements["/F1"] = font.Reference!;

        static string Line(double x, double y, string text) => $"BT /F1 10 Tf {x} {y} Td ({text}) Tj ET\n";
        static string Furniture(int page) => Line(72, 810, "Bridge survey") + Line(280, 30, $"Page {page} of 2");
        string first = Furniture(1)
            + Line(72, 760, "1.") + Line(90, 760, "Inspect the deck.")
            + Line(72, 746, "2.") + Line(90, 746, "Test the concrete.")
            // a 2 x 3 grid from 72 to 372 across, 700 to 640 down, with no rule between the columns in the last row
            + "0.5 w 72 700 m 372 700 l S 72 680 m 372 680 l S 72 660 m 372 660 l S 72 640 m 372 640 l S\n"
            + "72 640 m 72 700 l S 372 640 m 372 700 l S 200 660 m 200 700 l S\n"
            + Line(76, 686, "Element") + Line(204, 686, "Rating")
            + Line(76, 666, "Deck") + Line(204, 666, "Fair")
            + Line(76, 646, "Overall rating: fair")
            // a circle of radius 50 round (300, 450), as four curves
            + "300 500 m 327.6 500 350 477.6 350 450 c 350 422.4 327.6 400 300 400 c 272.4 400 250 422.4 250 450 c 250 477.6 272.4 500 300 500 c S\n"
            + Line(290, 447, "Load")
            + Line(72, 350, "Text after the circle.");
        string second = Furniture(2) + Line(72, 760, "The second page.");
        foreach (var content in new[] { first, second })
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 595, 842);
            page.Resources.Elements["/Font"] = fonts;
            page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void Ruled_tables_keep_merged_cells_and_their_column_widths()
    {
        var table = Assert.Single(WordExport.Read(new PdfRenderer(SurveyPdf())).Blocks.OfType<ReportTable>());
        Assert.Equal([128.0, 172.0], table.ColumnWidths!.Select(width => Math.Round(width)));
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal("Rating", table.CellText(0, 1));
        var merged = Assert.Single(table.Rows[2]);
        Assert.Equal(2, merged.ColumnSpan);
        Assert.Equal("Overall rating: fair", merged.Text);

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(WordExport.Read(new PdfRenderer(SurveyPdf())))), false);
        var lastRow = word.MainDocumentPart!.Document!.Body!.Descendants<TableRow>().Last();
        Assert.Equal(2, lastRow.Descendants<GridSpan>().Single().Val!.Value);
    }

    [Fact]
    public void A_drawing_made_of_curves_becomes_a_picture_with_its_label()
    {
        var report = WordExport.Read(new PdfRenderer(SurveyPdf()));
        var figure = Assert.Single(report.Blocks.OfType<ReportPicture>()).Image;
        Assert.True(figure.IsFigure);
        Assert.InRange(figure.Box.Left, 240, 252);
        Assert.InRange(figure.Box.Width, 100, 115);
        Assert.Equal((int)Math.Ceiling(figure.Box.Width * 150 / 72), figure.PixelWidth); // drawn at 150 dpi
        var text = string.Join("\n", report.Blocks.OfType<ReportParagraph>().Select(p => p.Text));
        Assert.DoesNotContain("Load", text);
        Assert.Contains("Text after the circle.", text);
    }

    [Fact]
    public void Writes_Word_lists_and_a_footer_with_page_fields()
    {
        var report = WordExport.Read(new PdfRenderer(SurveyPdf()));
        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var main = word.MainDocumentPart!;

        var listItems = main.Document!.Body!.Elements<Paragraph>().Where(p => p.ParagraphProperties?.NumberingProperties != null).ToList();
        Assert.Equal(["Inspect the deck.", "Test the concrete."], listItems.Select(p => p.InnerText));
        var numbering = main.NumberingDefinitionsPart!.Numbering!;
        Assert.Equal("%1.", numbering.Descendants<AbstractNum>().Single().Elements<Level>().First().LevelText!.Val!.Value);

        var footer = Assert.Single(main.FooterParts).Footer!;
        Assert.Equal([" PAGE ", " NUMPAGES "], footer.Descendants<SimpleField>().Select(field => field.Instruction!.Value));
        Assert.Equal("Bridge survey", Assert.Single(main.HeaderParts).Header!.InnerText);
        Assert.DoesNotContain("Bridge survey", main.Document.Body.InnerText);
    }

    [Fact]
    public void The_Word_files_are_valid_to_the_schema()
    {
        foreach (var pdf in new[] { ReportPdf(), SurveyPdf(), StyledSpecificationPdf(), LetterWithAddressBlocksPdf(), OrganisationChartPdf() })
        {
            using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(WordExport.Read(new PdfRenderer(pdf)))), false);
            var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(word).Select(error => $"{error.Path?.XPath}: {error.Description}").ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }
    }

    [Theory]
    [InlineData("ABCDEF+TimesNewRomanPS-BoldMT", "Times New Roman", true)]
    [InlineData("ArialMT", "Arial", false)]
    [InlineData("Calibri,Bold", "Calibri", true)]
    [InlineData("Helvetica-Oblique", "Helvetica", false)]
    [InlineData("SegoeUI-Semibold", "Segoe UI", true)]
    public void Font_names_become_Word_font_families(string pdfName, string family, bool bold)
    {
        Assert.Equal(family, WordExport.FontFamily(pdfName));
        Assert.Equal(bold, WordExport.NameSaysBold(pdfName));
    }

    [Fact]
    public void Drawing_sheets_are_told_apart_from_report_pages()
    {
        Assert.False(WordExport.LooksLikeDrawing(new PdfRenderer(ReportPdf())));
        using var document = new PdfDocument();
        document.AddPage().Elements["/MediaBox"] = TestPdf.Box(0, 0, 2384, 1684); // A1
        using var stream = new MemoryStream();
        document.Save(stream);
        Assert.True(WordExport.LooksLikeDrawing(new PdfRenderer(stream.ToArray())));
    }

    /// <summary>
    /// A one-page letter written the way some PDF writers set text: the font set at 1 pt with Tf, and scaled up to 11 pt
    /// by the text matrix inside a page transform, each line placed on its own with the words spaced out in a TJ array.
    /// Two paragraphs of three lines.
    /// </summary>
    static byte[] ScaledTextLetterPdf()
    {
        using var document = new PdfDocument();
        var font = new PdfDictionary(document);
        font.Elements["/Type"] = new PdfName("/Font");
        font.Elements["/Subtype"] = new PdfName("/Type1");
        font.Elements["/BaseFont"] = new PdfName("/Helvetica");
        document.Internals.AddObject(font);
        var fonts = new PdfDictionary(document);
        fonts.Elements["/TT1"] = font.Reference!;

        // 0.24 x 45.8333 = 11 pt; positions are in the transformed space, so divided by 0.24.
        static string Line(double y, string text)
        {
            string words = string.Join(" -20 ", text.Split(' ').Select(word => $"({word} )"));
            return FormattableString.Invariant($"q 0.24 0 0 0.24 0 0 cm BT 45.8333 0 0 45.8333 {72 / 0.24:0.###} {y / 0.24:0.###} Tm /TT1 1 Tf [ {words} ] TJ ET Q\n");
        }
        string content = Line(720, "Thank you for your letter about the new kitchen and the wall between")
            + Line(706, "the kitchen and the dining room. We visited the house last week and")
            + Line(692, "looked at the wall from both sides.")
            + Line(664, "The wall carries the floor joists above, so a beam is needed where the")
            + Line(650, "opening is made. We will send the calculations and a sketch of the")
            + Line(636, "beam and its bearings by the end of the month.");
        var page = document.AddPage();
        page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 612, 792);
        page.Resources.Elements["/Font"] = fonts;
        page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void Text_scaled_up_from_a_1_pt_font_reads_at_the_size_it_shows()
    {
        var report = WordExport.Read(new PdfRenderer(ScaledTextLetterPdf()));
        Assert.Equal(11, report.BodyFontSize);
        Assert.Empty(report.HeadingSizes);
        var paragraphs = report.Blocks.OfType<ReportParagraph>().ToList();
        Assert.Equal(2, paragraphs.Count);
        Assert.All(paragraphs, paragraph => Assert.Equal(0, paragraph.HeadingLevel));
        var texts = paragraphs.Select(paragraph => string.Concat(paragraph.Runs.Select(run => run.Text))).ToList();
        Assert.All(texts, text => Assert.DoesNotContain('\t', text));
        Assert.StartsWith("Thank you for your letter about the new kitchen and the wall between the kitchen", texts[0]);
        Assert.EndsWith("looked at the wall from both sides.", texts[0]);
        Assert.EndsWith("beam and its bearings by the end of the month.", texts[1]);
        Assert.All(paragraphs.SelectMany(paragraph => paragraph.Runs), run => Assert.Equal(11, run.FontSize));
    }

    /// <summary>
    /// Three A4 pages styled like a specification. Each page has a logo picture at the top right and a footer of
    /// "Draft ref", highlighted yellow, with the page number: ii and iii on the first two pages, 1 on the third. The page
    /// is written footer first. Page 1: a table ruled only across its top and bottom and down its columns a row at a time,
    /// its rows told apart by shading (an orange header row, grey rows, one row with a strip behind each line of a two-line
    /// cell); and, written after the table, a white heading on an orange band above it. Page 2: two paragraphs in
    /// Courier, spaced a point apart letter by letter, with open line spacing and a highlighted word. Page 3: a line.
    /// </summary>
    static byte[] StyledSpecificationPdf()
    {
        using var document = new PdfDocument();
        var fonts = new PdfDictionary(document);
        foreach (var (key, baseFont) in new[] { ("/F1", "/Helvetica"), ("/F2", "/Helvetica-Bold"), ("/F3", "/Courier") })
        {
            var font = new PdfDictionary(document);
            font.Elements["/Type"] = new PdfName("/Font");
            font.Elements["/Subtype"] = new PdfName("/Type1");
            font.Elements["/BaseFont"] = new PdfName(baseFont);
            document.Internals.AddObject(font);
            fonts.Elements[key] = font.Reference!;
        }
        var logo = new PdfDictionary(document);
        logo.Elements["/Type"] = new PdfName("/XObject");
        logo.Elements["/Subtype"] = new PdfName("/Image");
        logo.Elements["/Width"] = new PdfInteger(2);
        logo.Elements["/Height"] = new PdfInteger(1);
        logo.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
        logo.Elements["/BitsPerComponent"] = new PdfInteger(8);
        logo.CreateStream([240, 90, 34, 240, 90, 34]);
        document.Internals.AddObject(logo);

        static string Text(string font, double size, double x, double y, string text, string colour = "0 g") =>
            FormattableString.Invariant($"{colour} BT {font} {size} Tf {x} {y} Td ({text}) Tj ET\n");
        static string Fill(string colour, double x, double y, double width, double height) =>
            FormattableString.Invariant($"{colour} rg {x} {y} {width} {height} re f\n");
        static string Furniture(string number) => Fill("1 1 0", 70, 28, 36, 11) + Text("/F1", 8, 72, 31, "Draft ref") + Text("/F1", 8, 510, 31, number)
            + "q 80 0 0 14 440 790 cm /Im1 Do Q\n";

        const string Grey = "0.87 0.86 0.84", Rule = "0.7 0.7 0.7";
        string table = Fill(Rule, 72, 700, 450, 0.5) + Fill(Rule, 72, 610, 450, 0.5)
            + Fill("0.98 0.75 0.55", 72.5, 680, 449, 20)
            + Fill(Grey, 72.5, 645, 127, 35) + Fill(Grey, 200.5, 645, 321, 35) + Fill(Grey, 205, 666, 300, 13) + Fill(Grey, 205, 651, 300, 13)
            + Fill(Grey, 72.5, 610, 127, 15) + Fill(Grey, 200.5, 610, 321, 15);
        foreach (var (top, bottom) in new[] { (700.0, 680.0), (680.0, 645.0), (645.0, 625.0), (625.0, 610.0) })
            foreach (double x in new[] { 72.0, 200.0, 522.0 })
                table += Fill(Rule, x, bottom, 0.5, top - bottom);
        table += Text("/F1", 10, 76, 686, "Term") + Text("/F1", 10, 204, 686, "Meaning")
            + Text("/F1", 10, 76, 669, "Model") + Text("/F1", 10, 204, 669, "A description long enough that it") + Text("/F1", 10, 204, 654, "wraps onto a second line.")
            + Text("/F1", 10, 76, 631, "Plan") + Text("/F1", 10, 204, 631, "Short.")
            + Text("/F1", 10, 76, 614, "Task") + Text("/F1", 10, 204, 614, "Another.");
        string first = Furniture("ii") + table
            + Fill("0.95 0.35 0.13", 70, 720, 455, 24) + Text("/F2", 18, 72, 726, "Abbreviations", "1 g");

        // Courier with a point between letters: every line of 40 characters is 279 points across.
        static string Body(double y, string text) => FormattableString.Invariant($"0 g BT /F3 10 Tf 1 Tc 72 {y} Td ({text}) Tj ET\n");
        string second = Furniture("iii")
            + Fill("1 1 0", 72 + 7 * 9 - 1, 741, 7 * 6, 12)
            + Body(760, "The first paragraph is set with open line")
            + Body(743, "spacing: marked lines sit well apart from")
            + Body(726, "each other, as some report styles have it")
            + Body(709, "here.")
            + Body(670, "The second paragraph follows a wider gap,")
            + Body(653, "with its own lines at the same open pitch")
            + Body(636, "to the end.");
        string third = Furniture("1") + Text("/F1", 10, 72, 760, "The main text starts on this page.");
        foreach (var content in new[] { first, second, third })
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 595, 842);
            page.Resources.Elements["/Font"] = fonts;
            var xObjects = new PdfDictionary(document);
            xObjects.Elements["/Im1"] = logo.Reference!;
            page.Resources.Elements["/XObject"] = xObjects;
            page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    static ReportDocument ReadSpecification() => WordExport.Read(new PdfRenderer(StyledSpecificationPdf()));

    [Fact]
    public void A_table_told_apart_by_shading_keeps_its_rows_shading_and_rule_colour()
    {
        var table = Assert.Single(ReadSpecification().Blocks.OfType<ReportTable>());
        Assert.Equal(4, table.Rows.Count);
        Assert.Equal("Meaning", table.CellText(0, 1));
        Assert.Equal("A description long enough that it wraps onto a second line.", table.CellText(1, 1));
        Assert.Equal("Another.", table.CellText(3, 1));
        Assert.False(table.HasRowRules);
        Assert.Equal(0xB3B3B3u, table.BorderColour);
        Assert.Equal([0xFABF8Cu, 0xDEDBD6u, null, 0xDEDBD6u], table.Rows.Select(row => row[1].Shading));
        Assert.Equal([20.0, 35.0, 20.0, 15.0], table.RowHeights!.Select(height => Math.Round(height)));

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(ReadSpecification())), false);
        var wordTable = word.MainDocumentPart!.Document!.Body!.Descendants<Table>().Single();
        var borders = wordTable.GetFirstChild<TableProperties>()!.GetFirstChild<TableBorders>()!;
        Assert.Equal(BorderValues.None, borders.InsideHorizontalBorder!.Val!.Value);
        Assert.Equal("B3B3B3", borders.TopBorder!.Color!.Value);
        Assert.Equal("FABF8C", wordTable.Descendants<TableCell>().First().TableCellProperties!.Shading!.Fill!.Value);
    }

    [Fact]
    public void Headings_on_a_band_are_shaded_highlights_stay_and_the_page_is_read_top_down()
    {
        var report = ReadSpecification();
        var heading = Assert.IsType<ReportParagraph>(report.Blocks[0]);
        Assert.Equal("Abbreviations", heading.Text);
        Assert.Equal(0xF25921u, heading.Shading);
        Assert.Equal(0xFFFFFFu, heading.Runs[0].Colour);
        Assert.Null(heading.Runs[0].Shading);
        Assert.IsType<ReportTable>(report.Blocks[1]);

        var marked = report.Blocks.OfType<ReportParagraph>().SelectMany(paragraph => paragraph.Runs).Single(run => run.Shading != null);
        Assert.Equal("marked", marked.Text);
        Assert.Equal(0xFFFF00u, marked.Shading);

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var body = word.MainDocumentPart!.Document!.Body!;
        Assert.Equal("F25921", body.Elements<Paragraph>().First().ParagraphProperties!.Shading!.Fill!.Value);
        Assert.Equal(HighlightColorValues.Yellow, body.Descendants<Highlight>().Single().Val!.Value);
    }

    [Fact]
    public void Open_line_spacing_and_letter_spacing_keep_paragraphs_whole()
    {
        var paragraphs = ReadSpecification().Blocks.OfType<ReportParagraph>().Where(paragraph => paragraph.Runs.Any(run => run.Font == "Courier")).ToList();
        Assert.Equal(2, paragraphs.Count);
        Assert.StartsWith("The first paragraph is set with open line spacing: marked", paragraphs[0].Text);
        Assert.EndsWith("as some report styles have it here.", paragraphs[0].Text);
        Assert.EndsWith("at the same open pitch to the end.", paragraphs[1].Text);
        Assert.All(paragraphs.SelectMany(paragraph => paragraph.Runs), run => Assert.True(run.CharacterSpacing == 1, $"{run.Text}: {run.CharacterSpacing}"));
    }

    [Fact]
    public void Roman_numbered_front_pages_get_their_own_section_and_the_logo_goes_in_the_header()
    {
        var report = ReadSpecification();
        Assert.Equal(new ReportPageNumbering("lowerRoman", 2), report.PageNumbering);
        Assert.Equal(new ReportPageNumbering("decimal", 1), Assert.Single(report.Blocks.OfType<ReportSectionBreak>()).Numbering);
        var logo = Assert.Single(report.HeaderPictures);
        Assert.InRange(logo.Box.Left, 439, 441);
        var footer = Assert.Single(report.Footer);
        Assert.Equal(0xFFFF00u, footer.Runs[0].Shading);
        Assert.Equal("Draft ref", footer.Runs[0].Text);
        Assert.Equal("PAGE", footer.Runs.Single(run => run.Field != null).Field);
        Assert.DoesNotContain(report.Blocks.OfType<ReportParagraph>(), paragraph => paragraph.Text.Contains("Draft ref"));

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var main = word.MainDocumentPart!;
        var numbering = main.Document!.Body!.Descendants<PageNumberType>().ToList();
        Assert.Equal([NumberFormatValues.LowerRoman, NumberFormatValues.Decimal], numbering.Select(type => type.Format!.Value));
        Assert.Equal([2, 1], numbering.Select(type => type.Start!.Value));
        Assert.Single(Assert.Single(main.HeaderParts).ImageParts);
    }

    [Fact]
    public void Lines_keep_the_pitch_of_the_PDF_in_the_text_and_in_table_cells()
    {
        var report = ReadSpecification();
        Assert.Equal(17, report.LinePitch);
        var table = Assert.Single(report.Blocks.OfType<ReportTable>());
        Assert.Equal(15, Assert.Single(table.Rows[1][1].Paragraphs).LinePitch);

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var main = word.MainDocumentPart!;
        var defaults = main.StyleDefinitionsPart!.Styles!.DocDefaults!.Descendants<SpacingBetweenLines>().Single();
        Assert.Equal(("340", LineSpacingRuleValues.AtLeast), (defaults.Line!.Value, defaults.LineRule!.Value));
        var cellSpacing = main.Document!.Body!.Descendants<TableCell>().ElementAt(3).Descendants<SpacingBetweenLines>().Single();
        Assert.Equal("300", cellSpacing.Line!.Value);
        // Each PDF page starts a Word page: a page break before the second, a section break before the third.
        Assert.Single(report.Blocks.OfType<ReportPageBreak>());
        Assert.Single(report.Blocks.OfType<ReportSectionBreak>());
    }

    [Fact]
    public void A_font_named_for_its_weight_is_not_made_bold_again()
    {
        var bold = new TextRun("Heading", Bold: true, Italic: false, FontSize: 14, Font: "Franklin Gothic Demi", Colour: 0);
        var plain = new TextRun("Body", Bold: true, Italic: false, FontSize: 10, Font: "Arial", Colour: 0);
        var report = new ReportDocument([new ReportParagraph(1, [bold]), new ReportParagraph(0, [plain])], 595, 842, new ReportMargins(72, 72, 72, 72), 10, "Arial", [14]);
        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var runs = word.MainDocumentPart!.Document!.Body!.Descendants<Run>().ToList();
        Assert.False(runs[0].RunProperties!.Bold!.Val!.Value); // the heading style is bold: turned off for the Demi weight
        Assert.True(runs[1].RunProperties!.Bold!.Val!.Value);
    }

    [Fact]
    public void Table_rows_and_the_footer_take_no_more_room_in_Word_than_on_the_page()
    {
        var report = ReadSpecification();
        var table = Assert.Single(report.Blocks.OfType<ReportTable>());
        // Single-line cells get the pitch of the table's wrapped lines, not the body's open spacing.
        Assert.All(table.Rows.SelectMany(row => row).SelectMany(cell => cell.Paragraphs), paragraph => Assert.Equal(15, paragraph.LinePitch));

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var main = word.MainDocumentPart!;
        var margins = main.Document!.Body!.Descendants<Table>().Single().GetFirstChild<TableProperties>()!.GetFirstChild<TableCellMarginDefault>()!;
        Assert.Equal(("0", "0"), (margins.TopMargin!.Width!.Value, margins.BottomMargin!.Width!.Value));
        var footerSpacing = Assert.Single(main.FooterParts).Footer!.Descendants<SpacingBetweenLines>().Single();
        Assert.Equal(("240", LineSpacingRuleValues.Auto), (footerSpacing.Line!.Value, footerSpacing.LineRule!.Value));
    }

    /// <summary>
    /// Two A4 pages laid out like a letter. Page 1: a logo picture against the right margin at the top; the recipient's
    /// address on the left and the sender's on the right, their lines level with neither; a greeting and a paragraph;
    /// then a figure, a drawing over a picture, with its caption at its bottom left and the caption's "F" just outside
    /// the picture. Page 2: a paragraph whose first line has no capital (so it could be read as carrying on from page 1),
    /// and a signature block, lines ended by hand.
    /// </summary>
    static byte[] LetterWithAddressBlocksPdf()
    {
        using var document = new PdfDocument();
        var font = new PdfDictionary(document);
        font.Elements["/Type"] = new PdfName("/Font");
        font.Elements["/Subtype"] = new PdfName("/Type1");
        font.Elements["/BaseFont"] = new PdfName("/Helvetica");
        document.Internals.AddObject(font);
        var fonts = new PdfDictionary(document);
        fonts.Elements["/F1"] = font.Reference!;
        var image = new PdfDictionary(document);
        image.Elements["/Type"] = new PdfName("/XObject");
        image.Elements["/Subtype"] = new PdfName("/Image");
        image.Elements["/Width"] = new PdfInteger(2);
        image.Elements["/Height"] = new PdfInteger(1);
        image.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
        image.Elements["/BitsPerComponent"] = new PdfInteger(8);
        image.CreateStream([240, 170, 20, 200, 200, 200]);
        document.Internals.AddObject(image);

        static string Text(double x, double y, string text) => FormattableString.Invariant($"0 g BT /F1 10 Tf {x} {y} Td ({text}) Tj ET\n");
        static string Lines(double x, double y, double pitch, params string[] lines) =>
            string.Concat(lines.Select((line, i) => Text(x, y - i * pitch, line)));
        static string Picture(double x, double y, double width, double height) =>
            FormattableString.Invariant($"q {width} 0 0 {height} {x} {y} cm /Im1 Do Q\n");

        string first = Picture(442, 770, 80, 30)
            + Lines(72, 740, 14, "Sam Lee", "12 Oak Lane,", "Townsville,", "AB1 2CD")
            + Lines(380, 746, 14, "Example Engineers ltd", "1 High Street, Townsville", "Tel: 01234 567890", "1 December 2026")
            + Text(72, 670, "Dear Sam,")
            + Lines(72, 645, 13, "Further to our visit to the house last week, we write to confirm that we have finished the",
                "calculations for the new opening in the wall between the kitchen and the dining room, as",
                "shown on the plan below:")
            + Picture(76, 300, 446, 290)
            + "0.2 0.4 0.9 rg 200 450 20 120 re f 300 450 20 120 re f 400 450 20 120 re f 0.9 0.2 0.2 rg 200 560 220 10 re f\n"
            + Text(72, 310, "Figure 1- Ground floor layout");
        string second = Lines(72, 760, 13, "the beams are to bear on padstones at each end, and the wall above is to be propped while",
                "the opening is made. Please call us if anything here is not clear.")
            + Text(72, 720, "Yours sincerely,")
            + Lines(72, 690, 13, "Alex Smith", "07000 000000", "alex@example.com", "Structural Engineer");
        foreach (var content in new[] { first, second })
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 595, 842);
            page.Resources.Elements["/Font"] = fonts;
            var xObjects = new PdfDictionary(document);
            xObjects.Elements["/Im1"] = image.Reference!;
            page.Resources.Elements["/XObject"] = xObjects;
            page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    static string TextOf(ReportParagraph paragraph) => string.Concat(paragraph.Runs.Select(run => run.Text));

    [Fact]
    public void Address_blocks_side_by_side_become_a_borderless_table_keeping_their_lines()
    {
        var report = WordExport.Read(new PdfRenderer(LetterWithAddressBlocksPdf()));
        var table = Assert.Single(report.Blocks.OfType<ReportTable>());
        Assert.True(table.Borderless);
        var cells = Assert.Single(table.Rows);
        Assert.Equal(["Sam Lee", "12 Oak Lane,", "Townsville,", "AB1 2CD"], cells[0].Paragraphs.Select(TextOf).Select(text => text.Trim()));
        Assert.Equal(["Example Engineers ltd", "1 High Street, Townsville", "Tel: 01234 567890", "1 December 2026"],
            cells[1].Paragraphs.Select(TextOf).Select(text => text.Trim()));
        // The table comes before the greeting, after the logo.
        int at = report.Blocks.ToList().IndexOf(table);
        Assert.IsType<ReportPicture>(report.Blocks[at - 1]);
        Assert.Equal("Dear Sam,", TextOf(Assert.IsType<ReportParagraph>(report.Blocks[at + 1])).Trim());

        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var borders = word.MainDocumentPart!.Document!.Body!.Descendants<Table>().Single().Descendants<TableBorders>().Single();
        Assert.All(borders.ChildElements.OfType<BorderType>(), border => Assert.Equal(BorderValues.None, border.Val!.Value));
    }

    [Fact]
    public void Lines_ended_by_hand_stay_apart_and_wrapped_lines_join()
    {
        var report = WordExport.Read(new PdfRenderer(LetterWithAddressBlocksPdf()));
        var texts = report.Blocks.OfType<ReportParagraph>().Select(TextOf).Select(text => text.Trim()).ToList();
        Assert.Contains(texts, text => text.StartsWith("Further to our visit") && text.EndsWith("shown on the plan below:"));
        int signature = texts.IndexOf("Alex Smith");
        Assert.True(signature > 0, string.Join(" | ", texts));
        Assert.Equal(["07000 000000", "alex@example.com", "Structural Engineer"], texts.Skip(signature + 1).Take(3));
    }

    [Fact]
    public void A_figure_takes_its_whole_caption_and_keeps_its_page()
    {
        var report = WordExport.Read(new PdfRenderer(LetterWithAddressBlocksPdf()));
        var texts = report.Blocks.OfType<ReportParagraph>().Select(TextOf).ToList();
        Assert.DoesNotContain(texts, text => text.Contains("Figure") || text.Trim() == "F" || text.StartsWith("F the beams"));
        // Page 1 ends with the figure, and page 2 starts on a page of its own.
        int pageBreak = report.Blocks.ToList().FindIndex(block => block is ReportPageBreak);
        Assert.IsType<ReportPicture>(report.Blocks[pageBreak - 1]);
        Assert.StartsWith("the beams", TextOf(Assert.IsType<ReportParagraph>(report.Blocks[pageBreak + 1])).Trim());
        Assert.Equal(2, report.Blocks.OfType<ReportPicture>().Count());
    }

    [Fact]
    public void A_logo_against_the_right_margin_stays_right_and_the_margin_comes_from_the_text()
    {
        var report = WordExport.Read(new PdfRenderer(LetterWithAddressBlocksPdf()));
        Assert.InRange(report.Margins.Left, 68, 72);
        // The right margin is where the longest line of text ends, about 100 pt in, not the figure's edge 73 pt in.
        Assert.InRange(report.Margins.Right, 90, 120);
        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var logo = word.MainDocumentPart!.Document!.Body!.Descendants<Paragraph>().First(paragraph => paragraph.Descendants<Drawing>().Any());
        Assert.Equal(JustificationValues.Right, logo.ParagraphProperties!.Justification!.Val!.Value);
    }

    /// <summary>
    /// A letter page and then an organisation chart. Page 1, A4: a paragraph of running text. Page 2, A3 across, in
    /// Courier so centred text is easy to place: a title; three blocks of centred lines (a name, filled and outlined to
    /// look bold, over a role or two) joined by four lines; a caption at the bottom left; and a logo picture drawn from
    /// inside a form, at 1000, 40 from the bottom left, 120 by 30.
    /// </summary>
    static byte[] OrganisationChartPdf()
    {
        using var document = new PdfDocument();
        var fonts = new PdfDictionary(document);
        foreach (var (key, baseFont) in new[] { ("/F1", "/Helvetica"), ("/F2", "/Courier") })
        {
            var font = new PdfDictionary(document);
            font.Elements["/Type"] = new PdfName("/Font");
            font.Elements["/Subtype"] = new PdfName("/Type1");
            font.Elements["/BaseFont"] = new PdfName(baseFont);
            document.Internals.AddObject(font);
            fonts.Elements[key] = font.Reference!;
        }
        var logo = new PdfDictionary(document);
        logo.Elements["/Type"] = new PdfName("/XObject");
        logo.Elements["/Subtype"] = new PdfName("/Image");
        logo.Elements["/Width"] = new PdfInteger(2);
        logo.Elements["/Height"] = new PdfInteger(1);
        logo.Elements["/ColorSpace"] = new PdfName("/DeviceRGB");
        logo.Elements["/BitsPerComponent"] = new PdfInteger(8);
        logo.CreateStream([240, 90, 34, 240, 90, 34]);
        document.Internals.AddObject(logo);
        var form = new PdfDictionary(document);
        form.Elements["/Type"] = new PdfName("/XObject");
        form.Elements["/Subtype"] = new PdfName("/Form");
        form.Elements["/BBox"] = TestPdf.Box(0, 0, 120, 30);
        var formImages = new PdfDictionary(document);
        formImages.Elements["/Im1"] = logo.Reference!;
        var formResources = new PdfDictionary(document);
        formResources.Elements["/XObject"] = formImages;
        form.Elements["/Resources"] = formResources;
        form.CreateStream(System.Text.Encoding.ASCII.GetBytes("q 120 0 0 30 0 0 cm /Im1 Do Q"));
        document.Internals.AddObject(form);

        string letter = "";
        string[] lines =
        [
            "Thank you for your letter about the new team for the project. We are pleased to set out",
            "below the people who will work on it, with their roles, and how they report to each other",
            "through the design stages. The chart on the next page shows the same in one view, so that",
            "it can be shared with the rest of the design team and kept with the project records.",
            "Please let us know if you would like anyone else to be named or if a role should change.",
            "We will send an updated chart whenever the team changes during the course of the work.",
        ];
        for (int i = 0; i < lines.Length; i++) letter += FormattableString.Invariant($"BT /F1 10 Tf 72 {760 - 13 * i} Td ({lines[i]}) Tj ET\n");

        // Courier is 0.6 em a letter: a line centred on x starts half its width to the left.
        static string Centred(double x, double y, string text, bool bold = false) =>
            FormattableString.Invariant($"BT /F2 12 Tf {(bold ? "2 Tr 0.3 w " : "0 Tr ")}{x - 0.6 * 12 * text.Length / 2} {y} Td ({text}) Tj ET\n");
        string chart = Centred(595, 800, "Team chart", bold: true)
            + Centred(595, 720, "Sam Lee", bold: true) + Centred(595, 706, "Director") + Centred(595, 692, "Project Lead")
            + Centred(300, 500, "Ann Cole", bold: true) + Centred(300, 486, "Senior Engineer")
            + Centred(890, 500, "Raj Patel", bold: true) + Centred(890, 486, "Graduate Engineer")
            + Centred(300, 380, "Tom Reed", bold: true) + Centred(300, 366, "Site Technician")
            + "BT /F2 14 Tf 40 60 Td (Sketch 1 - Team) Tj ET\n"
            + "0.75 w 595 680 m 595 600 l S 300 600 m 890 600 l S 300 600 m 300 520 l S 890 600 m 890 520 l S\n"
            + "q 1 0 0 1 1000 40 cm /Fm1 Do Q\n";

        foreach (var (content, width, height) in new[] { (letter, 595.0, 842.0), (chart, 1190.0, 842.0) })
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, width, height);
            page.Resources.Elements["/Font"] = fonts;
            var xObjects = new PdfDictionary(document);
            xObjects.Elements["/Fm1"] = form.Reference!;
            page.Resources.Elements["/XObject"] = xObjects;
            page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void A_chart_page_keeps_its_text_where_it_sits_in_boxes_with_its_lines_and_pictures()
    {
        var report = WordExport.Read(new PdfRenderer(OrganisationChartPdf()));
        // The letter page flows as text, at its own size.
        Assert.Equal((595, 842), (report.PageWidth, report.PageHeight));
        Assert.StartsWith("Thank you for your letter", TextOf(report.Blocks.OfType<ReportParagraph>().First()).Trim());
        Assert.DoesNotContain(report.Blocks.OfType<ReportParagraph>(), paragraph => paragraph.Text.Contains("Director"));

        var chart = Assert.Single(report.Blocks.OfType<ReportFreePage>());
        Assert.Equal((1190, 842), (chart.Width, chart.Height));
        Assert.Equal(6, chart.TextBoxes.Count);
        var lead = Assert.Single(chart.TextBoxes, box => TextOf(box.Paragraphs[0]) == "Sam Lee");
        Assert.Equal(["Sam Lee", "Director", "Project Lead"], lead.Paragraphs.Select(TextOf));
        Assert.All(lead.Paragraphs, paragraph => Assert.Equal(ReportAlignment.Centre, paragraph.Alignment));
        Assert.Equal(14, lead.LinePitch, 0.5);
        Assert.Equal(595, (lead.Box.Left + lead.Box.Right) / 2, 1);
        // The name, filled and outlined, reads bold; the role doesn't.
        Assert.True(lead.Paragraphs[0].Runs[0].Bold);
        Assert.False(lead.Paragraphs[1].Runs[0].Bold);
        Assert.Contains(chart.TextBoxes, box => box.Paragraphs.Select(TextOf).SequenceEqual(["Raj Patel", "Graduate Engineer"]));

        Assert.Equal(4, chart.Shapes.Count);
        Assert.All(chart.Shapes, shape => Assert.Equal(0.75, shape.StrokeWidth, 2));
        var picture = Assert.Single(chart.Pictures);
        Assert.Equal((1000, 772, 1120, 802), (Math.Round(picture.Box.Left), Math.Round(picture.Box.Top), Math.Round(picture.Box.Right), Math.Round(picture.Box.Bottom)));
    }

    [Fact]
    public void A_chart_page_is_a_section_of_its_own_size_holding_text_boxes_shapes_and_pictures()
    {
        var report = WordExport.Read(new PdfRenderer(OrganisationChartPdf()));
        var chart = report.Blocks.OfType<ReportFreePage>().Single();
        using var word = WordprocessingDocument.Open(new MemoryStream(WordExport.ToDocx(report)), false);
        var body = word.MainDocumentPart!.Document!.Body!;

        // Two pages, two sections: the letter on A4, then the chart on A3 across, with no empty page after it.
        var sections = body.Descendants<SectionProperties>().ToList();
        Assert.Equal(2, sections.Count);
        Assert.Same(body.LastChild, sections[1]);
        var size = sections[1].GetFirstChild<PageSize>()!;
        Assert.Equal((23800u, 16840u, PageOrientationValues.Landscape), (size.Width!.Value, size.Height!.Value, size.Orient!.Value));
        Assert.Equal(11900u, sections[0].GetFirstChild<PageSize>()!.Width!.Value);

        var anchors = body.Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.Anchor>().ToList();
        Assert.Equal(chart.TextBoxes.Count + chart.Shapes.Count + chart.Pictures.Count, anchors.Count);
        Assert.Equal(chart.Shapes.Count, anchors.Count(anchor => anchor.BehindDoc!.Value));
        Assert.Equal(chart.TextBoxes.Count, body.Descendants<DocumentFormat.OpenXml.Office2010.Word.DrawingShape.TextBoxInfo2>().Count());
        // Each sits where it was on the page, from the page's top left.
        var lead = chart.TextBoxes.Single(box => TextOf(box.Paragraphs[0]) == "Sam Lee");
        var leadAnchor = anchors.Single(anchor => anchor.Descendants<W.Text>().Any(text => text.Text == "Sam Lee"));
        Assert.Equal(((long)Math.Round(lead.Box.Left * 12700)).ToString(), leadAnchor.HorizontalPosition!.PositionOffset!.Text);
        Assert.Equal(((long)Math.Round(lead.Box.Top * 12700)).ToString(), leadAnchor.VerticalPosition!.PositionOffset!.Text);
        Assert.Equal(DocumentFormat.OpenXml.Drawing.Wordprocessing.HorizontalRelativePositionValues.Page, leadAnchor.HorizontalPosition.RelativeFrom!.Value);
    }

    [Fact]
    public void Running_text_letters_and_tables_are_not_taken_for_charts()
    {
        foreach (var pdf in new[] { ReportPdf(), SurveyPdf(), StyledSpecificationPdf(), LetterWithAddressBlocksPdf(), ScaledTextLetterPdf() })
            Assert.Empty(WordExport.Read(new PdfRenderer(pdf)).Blocks.OfType<ReportFreePage>());
    }
}
