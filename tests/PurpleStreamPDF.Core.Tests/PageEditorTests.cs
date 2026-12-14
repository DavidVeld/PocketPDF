using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

public class PageEditorTests
{
    [Theory]
    [InlineData(new[] { 2 }, new[] { 0, 2, 1, 3, 4 })]
    [InlineData(new[] { 1, 2 }, new[] { 1, 2, 0, 3, 4 })] // a block moves together
    [InlineData(new[] { 0, 3 }, new[] { 0, 1, 3, 2, 4 })] // the first page can't go higher; the other still moves
    [InlineData(new[] { 0, 1 }, new[] { 0, 1, 2, 3, 4 })]
    public void Up_moves_each_picked_page_one_place(int[] picked, int[] expected) =>
        Assert.Equal(expected, PageOrder.Up(5, picked.ToHashSet()));

    [Theory]
    [InlineData(new[] { 2 }, new[] { 0, 1, 3, 2, 4 })]
    [InlineData(new[] { 2, 3 }, new[] { 0, 1, 4, 2, 3 })]
    [InlineData(new[] { 1, 4 }, new[] { 0, 2, 1, 3, 4 })]
    public void Down_moves_each_picked_page_one_place(int[] picked, int[] expected) =>
        Assert.Equal(expected, PageOrder.Down(5, picked.ToHashSet()));

    [Fact]
    public void Top_end_and_without_keep_the_picked_pages_in_order()
    {
        var picked = new HashSet<int> { 3, 1 };
        Assert.Equal([1, 3, 0, 2, 4], PageOrder.ToTop(5, picked));
        Assert.Equal([0, 2, 4, 1, 3], PageOrder.ToEnd(5, picked));
        Assert.Equal([0, 2, 4], PageOrder.Without(5, picked));
    }

    [Fact]
    public void Rearrange_reorders_and_drops_pages()
    {
        using var source = TestPdf.Create(); // page 1 has a 400 x 300 crop box and is turned 90; page 2 is 200 x 100
        var bytes = File.ReadAllBytes(source.FilePath);

        var swapped = MarkupFile.Load(PageEditor.Rearrange(bytes, [1, 0]));
        Assert.Equal([(200d, 100d, 0), (400d, 300d, 90)], swapped.Pages.Select(Size));

        var secondOnly = MarkupFile.Load(PageEditor.Rearrange(bytes, [1]));
        Assert.Equal([(200d, 100d, 0)], secondOnly.Pages.Select(Size));

        Assert.Throws<ArgumentException>(() => PageEditor.Rearrange(bytes, []));
        Assert.Throws<ArgumentException>(() => PageEditor.Rearrange(bytes, [0, 0]));
    }

    [Fact]
    public void Markups_go_with_their_page()
    {
        using var source = TestPdf.Create();
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[1].Add(new TextMarkup { TextPosition = new(20, 80), Text = "On page 2" });

        var moved = MarkupFile.Load(PageEditor.Rearrange(MarkupFile.SaveToBytes(loaded), [1, 0]));

        Assert.Equal("On page 2", Assert.IsType<TextMarkup>(Assert.Single(moved.MarkupsByPage[0])).Text);
        Assert.Empty(moved.MarkupsByPage[1]);
    }

    [Fact]
    public void InsertBlank_puts_a_sheet_of_the_size_in()
    {
        using var source = TestPdf.Create();
        var bytes = PageEditor.InsertBlank(File.ReadAllBytes(source.FilePath), 1, 297, 210);

        using var document = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        Assert.Equal(3, document.PageCount);
        Assert.Equal(297, document.Pages[1].Width.Millimeter, 0.1);
        Assert.Equal(210, document.Pages[1].Height.Millimeter, 0.1);
        Assert.Equal(200, document.Pages[2].Width.Point, 0.1); // the old second page follows it
    }

    [Fact]
    public void InsertFrom_puts_every_page_of_the_other_pdf_in()
    {
        using var source = TestPdf.Create();
        using var other = TestPdf.Create();
        var loaded = MarkupFile.Load(PageEditor.InsertFrom(File.ReadAllBytes(source.FilePath), 1, other.FilePath));

        Assert.Equal([(400d, 300d, 90), (400d, 300d, 90), (200d, 100d, 0), (200d, 100d, 0)], loaded.Pages.Select(Size));
    }

    [Fact]
    public void Replace_swaps_the_page_and_keeps_its_markups_and_scale()
    {
        using var source = TestPdf.Create();
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[1].Add(new TextMarkup { TextPosition = new(20, 80), Text = "Check" });
        loaded.MmPerPointByPage[1] = 100 * 25.4 / 72;
        using var revision = TestPdf.Create(); // its first page (400 x 300, turned 90) is the "new revision"

        var replaced = MarkupFile.Load(PageEditor.Replace(MarkupFile.SaveToBytes(loaded), [1], revision.FilePath));

        Assert.Equal([(400d, 300d, 90), (400d, 300d, 90)], replaced.Pages.Select(Size));
        Assert.Equal("Check", Assert.IsType<TextMarkup>(Assert.Single(replaced.MarkupsByPage[1])).Text);
        Assert.Equal(100 * 25.4 / 72, replaced.MmPerPointByPage[1], 6);
        using var document = PdfReader.Open(new MemoryStream(PageEditor.Replace(MarkupFile.SaveToBytes(loaded), [1], revision.FilePath)), PdfDocumentOpenMode.Import);
        var annotations = (PdfArray)document.Pages[1].Elements.GetObject("/Annots")!;
        Assert.Equal(3, annotations.Elements.Count); // the revision's own two, and the moved markup
    }

    [Fact]
    public void Replace_needs_enough_pages_in_the_other_pdf()
    {
        using var source = TestPdf.Create();
        using var other = TestPdf.Create();
        var bytes = PageEditor.Rearrange(File.ReadAllBytes(other.FilePath), [1]);
        string onePage = other.FilePath + ".one.pdf";
        File.WriteAllBytes(onePage, bytes);
        try
        {
            Assert.Throws<InvalidOperationException>(() => PageEditor.Replace(File.ReadAllBytes(source.FilePath), [0, 1], onePage));
        }
        finally
        {
            File.Delete(onePage);
        }
    }

    [Fact]
    public void Flatten_draws_the_markups_into_the_page()
    {
        using var source = TestPdf.CreateWithText();
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[0].Add(new RectangleMarkup { Corner1 = new(100, 100), Corner2 = new(200, 150), Color = "#FF0000", FillColor = "#FF0000" });
        var bytes = MarkupFile.SaveToBytes(loaded);

        var flat = PdfRenderer.Flatten(bytes);

        Assert.Empty(MarkupFile.Load(flat).MarkupsByPage[0]); // no longer a markup
        Assert.True(IsRed(new PdfRenderer(flat), 150, 125)); // but part of the drawing
        Assert.False(IsRed(new PdfRenderer(bytes), 150, 125));
    }

    /// <summary>True if the page, drawn without annotations at 72 dpi, is red at this point (the text test page is 300 high).</summary>
    static bool IsRed(PdfRenderer pdf, int x, int y)
    {
        var drawing = pdf.Render(0, 1, includeAnnotations: false);
        int i = ((300 - y) * drawing.Width + x) * 4;
        return drawing.BgraPixels[i + 3] > 128 && drawing.BgraPixels[i + 2] > 200 && drawing.BgraPixels[i] < 80;
    }

    [Fact]
    public void Deleted_sheets_leave_nothing_behind()
    {
        using var source = TestPdf.CreateCombinedSet(6); // about 6 MB, every sheet bookmarked, named, in the form
        var bytes = File.ReadAllBytes(source.FilePath);
        Assert.True(bytes.Length > 6_000_000);

        var kept = PageEditor.Rearrange(bytes, [1]);

        Assert.InRange(kept.Length, 1_000_000, 1_200_000); // one sheet's worth
        using var document = PdfReader.Open(new MemoryStream(kept), PdfDocumentOpenMode.Import);
        var page = Assert.Single(document.Pages);
        // The bookmark for the kept sheet stays, under its folder; the others go.
        var folder = Assert.Single(document.Outlines);
        Assert.Equal("Drawings", folder.Title);
        Assert.Equal("S-002", Assert.Single(folder.Outlines).Title);
        // So do its named destination and form field.
        var names = document.Internals.Catalog.Elements.GetDictionary("/Names")!.Elements.GetDictionary("/Dests")!.Elements.GetArray("/Names")!;
        Assert.Equal(2, names.Elements.Count);
        Assert.Equal("S-002", ((PdfString)names.Elements[0]).Value);
        var fields = document.Internals.Catalog.Elements.GetDictionary("/AcroForm")!.Elements.GetArray("/Fields")!;
        Assert.Single(fields.Elements);
        Assert.False(document.Internals.Catalog.Elements.ContainsKey("/OpenAction")); // it showed a deleted sheet
    }

    [Fact]
    public void Deleted_sheets_kept_alive_by_bookmarks_go_on_the_next_save()
    {
        // A file saved before this was fixed: its deleted sheets are still in it, held by bookmarks and the rest.
        using var source = TestPdf.CreateCombinedSet(6);
        using (var document = PdfReader.Open(source.FilePath, PdfDocumentOpenMode.Modify))
        {
            for (int i = 5; i >= 1; i--) document.Pages.RemoveAt(i);
            document.Save(source.FilePath);
        }
        Assert.True(new FileInfo(source.FilePath).Length > 6_000_000);

        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[0].Add(new TextMarkup { TextPosition = new(20, 80), Text = "Checked" });
        MarkupFile.Save(loaded, loaded.MarkupsByPage, source.FilePath);

        Assert.InRange(new FileInfo(source.FilePath).Length, 1_000_000, 1_200_000);
        var saved = MarkupFile.Load(source.FilePath);
        Assert.Equal("Checked", Assert.IsType<TextMarkup>(Assert.Single(saved.MarkupsByPage[0], markup => markup is TextMarkup)).Text);
    }

    static (double Width, double Height, int Rotation) Size(PageGeometry page) =>
        (Math.Round(page.Right - page.Left), Math.Round(page.Top - page.Bottom), page.Rotation);
}
