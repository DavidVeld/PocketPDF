using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

/// <summary>Changing the paper round a drawing: finding the drawing on its sheet, and making the new paper the page.</summary>
public class PaperChangeTests
{
    const double Mm = 72 / 25.4;

    /// <summary>
    /// A landscape sheet with an A1 drawing on it at full size: its frame 10 mm in from the A1 paper's edges, whose top-left
    /// corner is <paramref name="leftMm"/>, <paramref name="topMm"/> on the sheet as shown. Optionally turned, with its corner
    /// off the origin, and with a plot stamp in the sheet's bottom-right corner.
    /// </summary>
    static byte[] A1OnSheet(double leftMm, double topMm, int rotate = 0, double origin = 0, bool stamp = false, double sheetWidthMm = 1189, double sheetHeightMm = 841)
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        double width = sheetWidthMm * Mm, height = sheetHeightMm * Mm;
        var box = rotate % 180 == 0 ? TestPdf.Box(origin, origin, origin + width, origin + height) : TestPdf.Box(origin, origin, origin + height, origin + width);
        page.Elements["/MediaBox"] = box;
        page.Elements["/Rotate"] = new PdfInteger(rotate);
        var geometry = PageGeometry.FromPage(page);
        var frame = geometry.ToPdf(Rect(leftMm + 10, topMm + 10, 821, 574));
        var font = new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/Font"), ["/Subtype"] = new PdfName("/Type1"), ["/BaseFont"] = new PdfName("/Helvetica") } };
        page.Elements["/Resources"] = new PdfDictionary(document) { Elements = { ["/Font"] = new PdfDictionary(document) { Elements = { ["/F1"] = font } } } };
        var scale = geometry.ToPdf(new ViewPoint((leftMm + 700) * Mm, (topMm + 550) * Mm));
        var corner = geometry.ToPdf(new ViewPoint((sheetWidthMm - 40) * Mm, (sheetHeightMm - 5) * Mm));
        string content = FormattableString.Invariant($"1 w {frame.Left} {frame.Bottom} {frame.Right - frame.Left} {frame.Top - frame.Bottom} re S BT /F1 20 Tf {scale.X} {scale.Y} Td (1:50) Tj ET ");
        if (stamp) content += FormattableString.Invariant($"BT /F1 12 Tf {corner.X} {corner.Y} Td (Plotted 1:1) Tj ET ");
        page.Contents.AppendContent().CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    static ViewRect Rect(double leftMm, double topMm, double widthMm, double heightMm) =>
        new(leftMm * Mm, topMm * Mm, (leftMm + widthMm) * Mm, (topMm + heightMm) * Mm);

    static SheetInk Ink(byte[] pdf, double scale = 0.5)
    {
        var (pixels, width, height) = new PdfRenderer(pdf).Render(0, scale);
        return new SheetInk(new PageBitmap(pixels, width, height), MarkupFile.Load(pdf).Pages[0]);
    }

    static void AssertNear(ViewRect expected, ViewRect actual, double toleranceMm = 0.7)
    {
        Assert.InRange(actual.Left - expected.Left, -toleranceMm * Mm, toleranceMm * Mm);
        Assert.InRange(actual.Top - expected.Top, -toleranceMm * Mm, toleranceMm * Mm);
        Assert.Equal(expected.Width, actual.Width, 3);
        Assert.Equal(expected.Height, actual.Height, 3);
    }

    [Theory]
    [InlineData(174, 123.5, 0, 0)] // in the middle of the A0
    [InlineData(0, 247, 0, 0)] // in its bottom-left corner
    [InlineData(60, 200, 0, 0)] // anywhere
    [InlineData(60, 200, 90, 0)] // on turned pages, with a corner that isn't at 0, 0
    [InlineData(60, 200, 180, -300)]
    [InlineData(60, 200, 270, 150)]
    public void Finds_an_A1_drawing_on_an_A0_sheet_and_cuts_the_paper_to_it(double leftMm, double topMm, int rotate, double origin)
    {
        var bytes = A1OnSheet(leftMm, topMm, rotate, origin);
        var ink = Ink(bytes);

        Assert.Equal("A1", PaperFit.Suggest(ink).Name);
        Assert.True(PaperFit.IsLandscape(ink, PaperSize.Presets[3]));
        var paper = PaperFit.Around(ink, 841, 594);
        AssertNear(Rect(leftMm, topMm, 841, 594), paper);
        Assert.False(PaperFit.Cuts(ink, paper));

        var changed = PageEditor.ChangePaper(bytes, new Dictionary<int, ViewRect> { [0] = paper });
        var page = MarkupFile.Load(changed).Pages[0];
        Assert.Equal((841 * Mm, 594 * Mm, rotate), (page.ViewWidth, page.ViewHeight, page.Rotation), (a, b) => Math.Abs(a.Item1 - b.Item1) < 0.01 && Math.Abs(a.Item2 - b.Item2) < 0.01 && a.Item3 == b.Item3);
        // The drawing is as big as it was, 10 mm in from every edge of its new paper.
        var drawn = Ink(changed, 1).Bounds!.Value;
        AssertClose([10 * Mm, 10 * Mm, 831 * Mm, 584 * Mm], [drawn.Left, drawn.Top, drawn.Right, drawn.Bottom], 2.5);
    }

    static void AssertClose(double[] expected, double[] actual, double tolerance)
    {
        for (int i = 0; i < expected.Length; i++) Assert.InRange(actual[i], expected[i] - tolerance, expected[i] + tolerance);
    }

    [Fact]
    public void A_centred_or_cornered_drawing_is_placed_exactly()
    {
        Assert.Equal((174 * Mm, 123.5 * Mm), (PaperFit.Around(Ink(A1OnSheet(174, 123.5)), 841, 594).Left, PaperFit.Around(Ink(A1OnSheet(174, 123.5)), 841, 594).Top), Near);
        Assert.Equal((0, 247 * Mm), (PaperFit.Around(Ink(A1OnSheet(0, 247)), 841, 594).Left, PaperFit.Around(Ink(A1OnSheet(0, 247)), 841, 594).Top), Near);
    }

    static bool Near((double, double) a, (double, double) b) => Math.Abs(a.Item1 - b.Item1) < 0.02 && Math.Abs(a.Item2 - b.Item2) < 0.02;

    [Fact]
    public void A_plot_stamp_outside_the_drawing_is_cut_off_and_reported()
    {
        var ink = Ink(A1OnSheet(100, 100, stamp: true));
        var paper = PaperFit.Around(ink, 841, 594);

        Assert.True(PaperFit.Cuts(ink, paper));
        Assert.InRange(paper.Left / Mm, 89, 111); // the whole frame is on it
        Assert.InRange(paper.Top / Mm, 89, 111);
    }

    [Fact]
    public void Text_left_off_the_paper_is_no_longer_read()
    {
        var bytes = A1OnSheet(100, 100, stamp: true);
        Assert.Equal(1, DrawingScale.FindScaleOnSheet(new PdfRenderer(bytes).GetText(0))); // the stamp is nearest the corner

        var renderer = new PdfRenderer(PageEditor.ChangePaper(bytes, new Dictionary<int, ViewRect> { [0] = Rect(100, 100, 841, 594) }));
        var text = renderer.GetText(0);

        Assert.Equal(50, DrawingScale.FindScaleOnSheet(text));
        Assert.DoesNotContain("Plotted", string.Concat(text.Characters.Select(character => character.Char)));
        Assert.DoesNotContain("Plotted", string.Concat(renderer.ReadReportPage(0).Characters.Select(character => character.Char)));
    }

    [Fact]
    public void Turns_the_paper_when_the_drawing_only_fits_the_other_way()
    {
        var ink = Ink(A1OnSheet(0, 0, sheetWidthMm: 841, sheetHeightMm: 1189)); // A1 landscape across the top of an A0 portrait
        Assert.Equal("A1", PaperFit.Suggest(ink).Name);
        Assert.True(PaperFit.IsLandscape(ink, PaperSize.Presets[3]));
        AssertNear(Rect(0, 0, 841, 594), PaperFit.Around(ink, 841, 594));
    }

    [Fact]
    public void Bigger_paper_goes_centred_round_the_old_sheet_and_an_empty_page_offers_the_next_size_down()
    {
        var empty = Ink(BlankPdf.Create(420, 297));
        Assert.Null(empty.Bounds);
        Assert.Equal("A4", PaperFit.Suggest(empty).Name);
        Assert.False(PaperFit.Cuts(empty, Rect(0, 0, 50, 50)));
        AssertNear(Rect(-87, -61.5, 594, 420), PaperFit.Around(empty, 594, 420), 0.01);

        var bigger = PageEditor.ChangePaper(BlankPdf.Create(420, 297), new Dictionary<int, ViewRect> { [0] = Rect(-87, -61.5, 594, 420) });
        Assert.Equal(594 * Mm, MarkupFile.Load(bigger).Pages[0].ViewWidth, 2);
        Assert.Equal(((int)(594 * Mm), (int)(420 * Mm)), new PdfRenderer(bigger).PageSize(0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Markups_scale_and_details_stay_where_they_are_on_the_drawing(int rotate)
    {
        var loaded = MarkupFile.Load(A1OnSheet(174, 123.5, rotate));
        var geometry = loaded.Pages[0];
        var at = geometry.ToPdf(new ViewPoint(500 * Mm, 400 * Mm));
        loaded.MarkupsByPage[0].Add(new TextMarkup { TextPosition = at, Text = "Check this" });
        loaded.MmPerPointByPage[0] = DrawingScale.FromRatio(50);

        var changed = PageEditor.ChangePaper(MarkupFile.SaveToBytes(loaded), new Dictionary<int, ViewRect> { [0] = Rect(174, 123.5, 841, 594) });

        var after = MarkupFile.Load(changed);
        var text = Assert.IsType<TextMarkup>(Assert.Single(after.MarkupsByPage[0]));
        Assert.Equal((at.X, at.Y), (text.TextPosition.X, text.TextPosition.Y), Near);
        var shown = after.Pages[0].ToView(text.TextPosition); // the same place on the drawing: the old one less the strip cut off
        Assert.Equal(((500 - 174) * Mm, (400 - 123.5) * Mm), (shown.X, shown.Y), Near);
        Assert.Equal(DrawingScale.FromRatio(50), after.MmPerPointByPage[0], 6);
        using var document = PdfReader.Open(new MemoryStream(changed), PdfDocumentOpenMode.Import);
        var page = document.Pages[0];
        var viewport = (PdfDictionary)((PdfArray)page.Elements.GetObject("/VP")!).Elements[0];
        Assert.Equal(page.Elements.GetRectangle("/MediaBox").ToString(), viewport.Elements.GetRectangle("/BBox").ToString()); // the scale's area is the whole new sheet
    }

    [Fact]
    public void Only_the_picked_pages_change_and_the_old_paper_can_be_put_back()
    {
        using var source = TestPdf.Create(); // page 1 has a 400 x 300 crop box and is turned 90; page 2 is 200 x 100
        var bytes = File.ReadAllBytes(source.FilePath);
        var before = MarkupFile.Load(bytes).Pages;

        var changed = PageEditor.ChangePaper(bytes, new Dictionary<int, ViewRect> { [0] = new(50, 40, 250, 340) });

        var pages = MarkupFile.Load(changed).Pages;
        Assert.Equal((200d, 300d), (pages[0].ViewWidth, pages[0].ViewHeight));
        Assert.Equal(before[1], pages[1]);
        var original = new PdfRenderer(bytes).Render(0, 1);
        var cut = new PdfRenderer(changed).Render(0, 1);
        for (int y = 0; y < cut.Height; y++)
            Assert.True(original.BgraPixels.AsSpan(((y + 40) * original.Width + 50) * 4, cut.Width * 4).SequenceEqual(cut.BgraPixels.AsSpan(y * cut.Width * 4, cut.Width * 4)), $"row {y}");

        var restored = PageEditor.ChangePaper(changed, new Dictionary<int, ViewRect> { [0] = new(-50, -40, 250, 360) });
        Assert.Equal(before, MarkupFile.Load(restored).Pages);
        Assert.Equal(original.BgraPixels, new PdfRenderer(restored).Render(0, 1).BgraPixels);
    }

    [Fact]
    public void A_crop_box_bigger_than_the_page_counts_only_as_far_as_the_page_goes()
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 400, 300);
        page.Elements["/CropBox"] = TestPdf.Box(-100, -100, 600, 500);
        page.Contents.AppendContent().CreateStream("100 100 200 100 re f"u8.ToArray());
        using var stream = new MemoryStream();
        document.Save(stream);
        var bytes = stream.ToArray();

        var geometry = MarkupFile.Load(bytes).Pages[0];
        Assert.Equal(new PageGeometry(0, 0, 400, 300, 0), geometry);
        Assert.Equal((geometry.ViewWidth, geometry.ViewHeight), new PdfRenderer(bytes).PageSize(0));
        Assert.Equal(new ViewRect(100, 100, 300, 200), Ink(bytes, 1).Bounds);

        // Paper bigger than the page: the app and the renderer still agree on its size.
        var bigger = PageEditor.ChangePaper(bytes, new Dictionary<int, ViewRect> { [0] = new(-100, -50, 500, 350) });
        Assert.Equal(new PageGeometry(-100, -50, 500, 350, 0), MarkupFile.Load(bigger).Pages[0]);
        Assert.Equal((600d, 400d), new PdfRenderer(bigger).PageSize(0));
        Assert.Equal(new ViewRect(200, 150, 400, 250), Ink(bigger, 1).Bounds);
    }

    [Fact]
    public void Refuses_a_size_no_page_can_have()
    {
        var bytes = BlankPdf.Create(420, 297);
        Assert.Throws<ArgumentOutOfRangeException>(() => PageEditor.ChangePaper(bytes, new Dictionary<int, ViewRect> { [0] = Rect(0, 0, 5, 100) }));
        Assert.Throws<ArgumentException>(() => PageEditor.ChangePaper(bytes, new Dictionary<int, ViewRect> { [1] = Rect(0, 0, 100, 100) }));
    }
}
