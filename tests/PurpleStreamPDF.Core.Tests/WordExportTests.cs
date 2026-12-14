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
}
