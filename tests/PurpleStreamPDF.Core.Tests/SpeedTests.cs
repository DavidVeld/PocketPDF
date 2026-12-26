using System.Text;
using PdfSharp.Pdf;

namespace PurpleStreamPDF.Core.Tests;

public class SpeedTests
{
    /// <summary>Two A0 pages of short lines.</summary>
    static byte[] DensePdf(int lineCount)
    {
        var random = new Random(1);
        using var document = new PdfDocument();
        for (int pageIndex = 0; pageIndex < 2; pageIndex++)
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = new PdfArray(document, new PdfInteger(0), new PdfInteger(0), new PdfInteger(3370), new PdfInteger(2384));
            var content = new StringBuilder("2 w\n");
            for (int i = 0; i < lineCount; i++)
            {
                int x = random.Next(3300), y = random.Next(2300);
                content.Append($"{x} {y} m {x + random.Next(60)} {y + random.Next(60)} l S\n");
            }
            var drawing = new PdfDictionary(document);
            drawing.CreateStream(Encoding.ASCII.GetBytes(content.ToString()));
            document.Internals.AddObject(drawing);
            page.Elements["/Contents"] = drawing.Reference;
        }
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void Page_kept_open_draws_as_one_opened_anew()
    {
        using var pdf = TestPdf.Create();
        var kept = new PdfRenderer(File.ReadAllBytes(pdf.FilePath));
        byte[] Anew(int pageIndex, bool hairlines, PixelArea? area) => new PdfRenderer(File.ReadAllBytes(pdf.FilePath)).Render(pageIndex, 2, hairlines: hairlines, area: area).BgraPixels;
        var part = new PixelArea(20, 30, 100, 80);

        foreach (var (pageIndex, hairlines, area) in new (int, bool, PixelArea?)[] { (0, false, null), (0, false, null), (0, true, null), (0, true, part), (0, false, part), (1, false, null), (0, false, null) })
        {
            var pixels = kept.Render(pageIndex, 2, hairlines: hairlines, area: area).BgraPixels;
            kept.GetText(pageIndex);
            kept.GetLineWork(pageIndex);
            Assert.Equal(Anew(pageIndex, hairlines, area), pixels);
        }
    }

    [Fact]
    public void Line_weights_come_back_after_drawing_without()
    {
        var renderer = new PdfRenderer(DensePdf(50));
        var before = renderer.Render(0, 1).BgraPixels;
        Assert.NotEqual(before, renderer.Render(0, 1, hairlines: true).BgraPixels);
        Assert.Equal(before, renderer.Render(0, 1).BgraPixels);
    }

    [Fact]
    public void Page_size_is_the_one_drawn()
    {
        using var pdf = TestPdf.Create(); // page 1 is cropped and turned
        var renderer = new PdfRenderer(File.ReadAllBytes(pdf.FilePath));
        Assert.Equal((300, 400), renderer.PageSize(0));
        Assert.Equal((200, 100), renderer.PageSize(1));
        Assert.Throws<InvalidDataException>(() => renderer.PageSize(2));
    }

    [Fact]
    public async Task Quick_calls_do_not_wait_for_a_page_being_drawn_nor_change_it()
    {
        var renderer = new PdfRenderer(DensePdf(60_000));
        var expected = renderer.Render(0, 1).BgraPixels;
        renderer.Render(1, 0.01); // so drawing page 1 starts from the beginning

        var drawing = Task.Run(() => renderer.Render(0, 1).BgraPixels);
        int quickCalls = 0;
        while (!drawing.IsCompleted)
        {
            renderer.PageSize(quickCalls % 2);
            quickCalls++;
            await Task.Delay(5);
        }
        Assert.True(quickCalls > 5, $"only {quickCalls} calls got in"); // two at most if they had to wait
        Assert.Equal(expected, await drawing);
    }

    [Fact]
    public async Task Drawing_stops_when_cancelled_and_the_page_draws_whole_after()
    {
        var renderer = new PdfRenderer(DensePdf(60_000));
        var expected = renderer.Render(0, 1).BgraPixels;
        Assert.Throws<OperationCanceledException>(() => renderer.Render(0, 1, cancel: new CancellationToken(true)));

        using var cancel = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => renderer.Render(0, 4, cancel: cancel.Token)));
        Assert.Equal(expected, renderer.Render(0, 1).BgraPixels);
    }

    [Fact]
    public void Text_and_line_work_are_not_read_again_when_only_annotations_change()
    {
        using var pdf = TestPdf.Create();
        var renderer = new PdfRenderer(File.ReadAllBytes(pdf.FilePath));
        var (text, lineWork) = (renderer.GetText(0), renderer.GetLineWork(0));
        var changed = renderer.WithAnnotationsOf(File.ReadAllBytes(pdf.FilePath));
        Assert.Same(text, changed.GetText(0));
        Assert.Same(lineWork, changed.GetLineWork(0));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    public void Snapping_to_nearby_markups_finds_what_an_index_of_all_would(int rotation)
    {
        var page = new PageGeometry(10, 20, 410, 320, rotation);
        var random = new Random(3);
        PdfPoint Point() => new(10 + random.NextDouble() * 400, 20 + random.NextDouble() * 300);
        var markups = new List<Markup>();
        for (int i = 0; i < 60; i++)
        {
            markups.Add(new CadLineMarkup { Points = [Point(), Point(), Point()], Closed = i % 2 == 0 });
            markups.Add(new CadCircleMarkup { Center = Point(), Radius = 5 + random.NextDouble() * 20 });
            markups.Add(new LineMarkup { Start = Point(), End = Point() });
        }
        var all = new SnapIndex(markups.SelectMany(markup => Dimensioning.SnapSegments(markup, page)),
            markups.Select(markup => Dimensioning.SnapCenter(markup, page)).OfType<ViewPoint>(),
            markups.SelectMany(markup => Dimensioning.SnapQuadrants(markup, page)));

        int found = 0;
        for (int i = 0; i < 500; i++)
        {
            var (point, from) = (page.ToView(Point()), page.ToView(Point()));
            var expected = all.Snap(point, 8, from);
            Assert.Equal(expected, Dimensioning.SnapsNear(markups, page, point, 8).Snap(point, 8, from));
            if (expected != null) found++;
        }
        Assert.True(found > 100);
    }
}
