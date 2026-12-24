using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

public class RedactionTests
{
    static readonly PdfRect MaskArea = new(45, 245, 115, 265); // over "Hello world", drawn at (50, 250)

    static RectangleMarkup Mask(PdfRect area) => new()
    {
        Corner1 = new(area.Left, area.Bottom), Corner2 = new(area.Right, area.Top),
        HasOutline = false, FillColor = RectangleMarkup.MaskFill, FillPattern = HatchPattern.Solid,
    };

    /// <summary>The test PDF's bytes with markups added on page 1, saved in.</summary>
    static byte[] WithMarkups(TestPdf source, params Markup[] markups)
    {
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[0].AddRange(markups);
        return MarkupFile.SaveToBytes(loaded);
    }

    [Fact]
    public void Text_under_a_mask_is_gone_from_the_file_and_other_text_stays()
    {
        // A line across the mask, and a filled box reaching into it.
        using var source = TestPdf.CreateWithText(extraContent: "0 0 0 RG 1 w 10 255 m 390 255 l S 30 240 50 20 re f\n");
        var bytes = WithMarkups(source, Mask(MaskArea));
        Assert.True(HasText(bytes, "Hello world"));
        Assert.Empty(Redaction.PagesTurnedToImages(bytes));

        var redacted = Redaction.Apply(bytes);

        Assert.False(HasText(redacted, "Hello world"));
        Assert.True(HasText(redacted, "Second line"));
        Assert.Single(MarkupFile.Load(redacted).MarkupsByPage[0], Redaction.IsMask); // the mask stays, to show where
        var drawing = new PdfRenderer(redacted).Render(0, 1, includeAnnotations: false);
        Assert.True(IsDark(drawing, 35, 250)); // the filled box outside the mask
        Assert.False(IsDark(drawing, 60, 250)); // and inside it
    }

    [Fact]
    public void An_image_under_part_of_a_mask_is_painted_white_there()
    {
        // A 10 x 10 black image drawn 100 x 100 at (100, 100); the mask covers its left half.
        using var source = TestPdf.CreateWithText(extraContent: "q 100 0 0 100 100 100 cm /Im1 Do Q\n");
        var bytes = AddBlackImage(File.ReadAllBytes(source.FilePath));
        var loaded = MarkupFile.Load(bytes);
        loaded.MarkupsByPage[0].Add(Mask(new PdfRect(90, 90, 150, 210)));
        bytes = MarkupFile.SaveToBytes(loaded);
        Assert.Empty(Redaction.PagesTurnedToImages(bytes));

        var drawing = new PdfRenderer(Redaction.Apply(bytes)).Render(0, 1, includeAnnotations: false);

        Assert.False(IsDark(drawing, 120, 150));
        Assert.True(IsDark(drawing, 180, 150));
    }

    static byte[] AddBlackImage(byte[] pdfBytes)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Modify);
        var image = new PdfDictionary(document);
        image.Elements["/Type"] = new PdfName("/XObject");
        image.Elements["/Subtype"] = new PdfName("/Image");
        image.Elements["/Width"] = new PdfInteger(10);
        image.Elements["/Height"] = new PdfInteger(10);
        image.Elements["/ColorSpace"] = new PdfName("/DeviceGray");
        image.Elements["/BitsPerComponent"] = new PdfInteger(8);
        image.CreateStream(new byte[100]);
        document.Internals.AddObject(image);
        document.Pages[0].Resources.Elements["/XObject"] = new PdfDictionary(document) { Elements = { ["/Im1"] = image.Reference! } };
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    /// <summary>True if the drawing is dark at this PDF point (the test pages are 300 high and drawn at 72 dpi).</summary>
    static bool IsDark((byte[] BgraPixels, int Width, int Height) drawing, int x, int y)
    {
        int i = ((300 - y) * drawing.Width + x) * 4;
        return drawing.BgraPixels[i + 3] > 128 && drawing.BgraPixels[i] < 128;
    }

    [Fact]
    public void A_line_across_a_mask_is_cut_at_its_edges()
    {
        using var source = TestPdf.CreateWithText(extraContent: "0 0 0 RG 1 w 10 255 m 390 255 l S\n");

        var lineWork = new PdfRenderer(Redaction.Apply(WithMarkups(source, Mask(MaskArea)))).GetLineWork(0);

        var across = lineWork.Where(segment => Math.Abs(segment.A.Y - 255) < 0.1 && Math.Abs(segment.B.Y - 255) < 0.1).ToList();
        Assert.NotEmpty(across);
        Assert.DoesNotContain(across, segment => (segment.A.X + segment.B.X) / 2 is > 45 and < 115);
        Assert.Equal(10, across.Min(segment => Math.Min(segment.A.X, segment.B.X)), 0.1);
        Assert.Equal(390, across.Max(segment => Math.Max(segment.A.X, segment.B.X)), 0.1);
        Assert.Contains(across, segment => Math.Abs(Math.Max(segment.A.X, segment.B.X) - 45) < 0.1);
        Assert.Contains(across, segment => Math.Abs(Math.Min(segment.A.X, segment.B.X) - 115) < 0.1);
    }

    [Fact]
    public void Annotations_a_mask_covers_go_and_those_drawn_on_it_stay()
    {
        using var source = TestPdf.CreateWithText();
        var under = new RectangleMarkup { Corner1 = new(60, 250), Corner2 = new(70, 258), Color = "#0000FF" };
        var onTop = new RectangleMarkup { Corner1 = new(80, 250), Corner2 = new(90, 258), Color = "#FF0000" };

        var markups = MarkupFile.Load(Redaction.Apply(WithMarkups(source, under, Mask(MaskArea), onTop))).MarkupsByPage[0];

        Assert.Equal(2, markups.Count);
        Assert.Contains(markups, Redaction.IsMask);
        Assert.Equal("#FF0000", Assert.Single(markups, markup => !Redaction.IsMask(markup)).Color);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void A_form_under_a_mask_turns_the_page_into_an_image_that_looks_the_same(int rotation)
    {
        // The form's box runs from (100, 100) to (200, 200), so this mask reaches into it.
        using var source = TestPdf.CreateWithLineWork(rotation);
        var bytes = WithMarkups(source, Mask(new PdfRect(90, 90, 110, 110)));
        Assert.Equal([0], Redaction.PagesTurnedToImages(bytes));

        var redacted = Redaction.Apply(bytes);

        Assert.Empty(new PdfRenderer(redacted).GetLineWork(0)); // all of it is in the image now
        Assert.False(HasText(redacted, "0 0 m 10 0 l S")); // nor is the form left in the file
        var before = new PdfRenderer(bytes).Render(0, 1, includeAnnotations: false);
        var after = new PdfRenderer(redacted).Render(0, 1, includeAnnotations: false);
        Assert.Equal((before.Width, before.Height), (after.Width, after.Height));
        int differing = 0;
        // Unpainted pixels are see-through: count them as the white of the paper.
        static int OnPaper(byte[] pixels, int i) => Math.Min(255, pixels[i] + 255 - pixels[i + 3]);
        for (int i = 0; i < before.BgraPixels.Length; i += 4)
            if (Math.Abs(OnPaper(before.BgraPixels, i) - OnPaper(after.BgraPixels, i)) > 128) differing++;
        Assert.True(differing < before.Width * before.Height / 100, $"{differing} pixels differ"); // the mask's 20 x 20 and a little blur
    }

    [Fact]
    public void No_masks_leaves_the_file_as_it_is()
    {
        using var source = TestPdf.CreateWithText();
        var bytes = File.ReadAllBytes(source.FilePath);
        Assert.Same(bytes, Redaction.Apply(bytes));
    }

    [Fact]
    public void CutLines_keeps_what_lies_outside()
    {
        var area = new PdfRect(5, 0, 10, 10);
        var cut = MaskCutter.CutLines([[new(0, 5), new(20, 5)]], [area]);
        Assert.Equal([[new(0, 5), new(5, 5)], [new(10, 5), new(20, 5)]], cut);

        Assert.Empty(MaskCutter.CutLines([[new(6, 1), new(9, 9)]], [area])); // all inside
        Assert.Equal([[new(0, 20), new(20, 20)]], MaskCutter.CutLines([[new(0, 20), new(20, 20)]], [area])); // misses it
        // A polyline that goes in and comes out again keeps its corner outside.
        Assert.Equal([[new(0, 5), new(5, 5)], [new(10, 5), new(12, 5), new(12, 20)]],
            MaskCutter.CutLines([[new(0, 5), new(12, 5), new(12, 20)]], [area]));
    }

    [Theory]
    [InlineData(4, -1, 6, 11, 80)] // a band right across
    [InlineData(4, 4, 6, 6, 96)] // a hole in the middle
    [InlineData(-5, -5, 15, 15, 0)] // all of it
    [InlineData(20, 20, 30, 30, 100)] // none of it
    public void CutRings_takes_the_area_out_of_the_fill(double left, double bottom, double right, double top, double areaLeft)
    {
        List<PdfPoint> square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];
        var pieces = MaskCutter.CutRings([square], [new PdfRect(left, bottom, right, top)]);
        Assert.Equal(areaLeft, pieces.Sum(SignedArea), 6);
    }

    /// <summary>The test PDF with a second page, a tag for each page in one for both, and a bookmark to each.</summary>
    static byte[] WithTagsAndBookmarks(string extraContent = "")
    {
        using var source = TestPdf.CreateWithText(extraContent: extraContent);
        using var document = PdfReader.Open(source.FilePath, PdfDocumentOpenMode.Modify);
        document.AddPage();
        PdfDictionary Add(PdfDictionary dictionary)
        {
            document.Internals.AddObject(dictionary);
            return dictionary;
        }
        PdfDictionary Tag(string text, PdfPage? page)
        {
            var tag = Add(new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/StructElem"), ["/S"] = new PdfName("/P"), ["/ActualText"] = new PdfString(text), ["/Alt"] = new PdfString(text) } });
            if (page != null) tag.Elements["/Pg"] = page.Reference!;
            return tag;
        }
        var both = Tag("Tag both", null);
        both.Elements["/K"] = new PdfArray(document, Tag("Tag one", document.Pages[0]).Reference!, Tag("Tag two", document.Pages[1]).Reference!);
        document.Internals.Catalog.Elements["/StructTreeRoot"] = Add(new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/StructTreeRoot"), ["/K"] = both.Reference! } }).Reference!;

        var outlines = Add(new PdfDictionary(document));
        PdfDictionary Bookmark(string title, PdfPage page) => Add(new PdfDictionary(document)
        {
            Elements = { ["/Title"] = new PdfString(title), ["/Parent"] = outlines.Reference!, ["/Dest"] = new PdfArray(document, page.Reference!, new PdfName("/Fit")) },
        });
        var first = Bookmark("Plan for HELLO", document.Pages[0]);
        var second = Bookmark("Second line", document.Pages[1]);
        first.Elements["/Next"] = second.Reference!;
        second.Elements["/Prev"] = first.Reference!;
        outlines.Elements["/First"] = first.Reference!;
        outlines.Elements["/Last"] = second.Reference!;
        outlines.Elements["/Count"] = new PdfInteger(2);
        document.Internals.Catalog.Elements["/Outlines"] = outlines.Reference!;

        using var output = new MemoryStream();
        document.Save(output);
        var loaded = MarkupFile.Load(output.ToArray());
        loaded.MarkupsByPage[0].Add(Mask(MaskArea));
        return MarkupFile.SaveToBytes(loaded);
    }

    static List<string> Values(byte[] pdfBytes, string key)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        return document.Internals.GetAllObjects().OfType<PdfDictionary>().Where(dictionary => dictionary.Elements.ContainsKey(key)).Select(dictionary => dictionary.Elements.GetString(key)).Order().ToList();
    }

    [Fact]
    public void Tags_of_a_masked_page_keep_only_their_nesting()
    {
        var bytes = WithTagsAndBookmarks();
        Assert.Equal(["Tag both", "Tag one", "Tag two"], Values(bytes, "/ActualText"));

        var redacted = Redaction.Apply(bytes);

        Assert.Equal(["Tag two"], Values(redacted, "/ActualText"));
        Assert.Equal(["Tag two"], Values(redacted, "/Alt"));
        Assert.Equal(3, Values(redacted, "/S").Count);
    }

    [Theory]
    [InlineData("<</ActualText (Stand-in)>>")]
    [InlineData("/Props")]
    public void Marked_content_partly_under_a_mask_loses_its_replacement_text(string properties)
    {
        // Two texts in one marked span: the mask covers the first only.
        using var source = TestPdf.CreateWithText(extraContent: $"/Span {properties} BDC BT /F1 12 Tf 50 150 Td (Covered) Tj ET BT /F1 12 Tf 200 150 Td (Open) Tj ET EMC\n");
        using var document = PdfReader.Open(source.FilePath, PdfDocumentOpenMode.Modify);
        document.Pages[0].Resources.Elements["/Properties"] = new PdfDictionary(document)
            { Elements = { ["/Props"] = new PdfDictionary(document) { Elements = { ["/ActualText"] = new PdfString(properties == "/Props" ? "Stand-in" : "None") } } } };
        using var output = new MemoryStream();
        document.Save(output);
        var loaded = MarkupFile.Load(output.ToArray());
        loaded.MarkupsByPage[0].Add(Mask(new PdfRect(40, 140, 150, 170)));

        var redacted = Redaction.Apply(MarkupFile.SaveToBytes(loaded));

        var text = new PdfRenderer(redacted).GetText(0);
        Assert.Empty(text.Find("Covered", false, false));
        Assert.False(HasText(redacted, "Stand-in"));
        Assert.Single(text.Find("Open", false, false));
    }

    [Fact]
    public void Bookmarks_with_words_under_a_mask_are_listed_and_renamed_only_when_asked()
    {
        var bytes = WithTagsAndBookmarks();
        Assert.Equal(["Plan for HELLO"], Redaction.BookmarksWithMaskedWords(bytes));

        Assert.Equal(["Plan for HELLO", "Second line"], Values(Redaction.Apply(bytes), "/Title"));
        Assert.Equal(["Page 1", "Second line"], Values(Redaction.Apply(bytes, renameBookmarks: true), "/Title"));
    }

    static double SignedArea(List<PdfPoint> ring) =>
        ring.Select((point, i) => point.X * ring[(i + 1) % ring.Count].Y - ring[(i + 1) % ring.Count].X * point.Y).Sum() / 2;

    /// <summary>True if any object in the file, its streams unpacked, holds the text, as written or in hex.</summary>
    static bool HasText(byte[] pdfBytes, string text)
    {
        string hex = Convert.ToHexString(Encoding.ASCII.GetBytes(text));
        bool Holds(byte[] bytes)
        {
            string content = Encoding.Latin1.GetString(bytes);
            return content.Contains(text) || content.Replace(" ", "").Contains(hex, StringComparison.OrdinalIgnoreCase);
        }
        if (Holds(pdfBytes)) return true;
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        return document.Internals.GetAllObjects().OfType<PdfDictionary>().Any(dictionary => dictionary.Stream is { } stream && Holds(stream.UnfilteredValue));
    }
}
