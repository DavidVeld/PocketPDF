namespace PurpleStreamPDF.Core.Tests;

public class MarkupFileTests
{
    const int RotatedPage = 0, PlainPage = 1;

    static Dictionary<int, List<Markup>> SampleMarkups() => new()
    {
        [RotatedPage] =
        [
            new TextMarkup { TextPosition = new(200, 300), Text = "Ã˜ 20 bar â€“ check\nsecond line", FontSize = 10, Color = "#1E88E5", BoxWidth = 120, BoxHeight = 40.5, Align = TextAlign.Center },
            new TextMarkup { Leaders = [new(new(300, 200), new(350, 260), 6), new(new(520, 180), null, 3)], TextPosition = new(400, 300), Text = "Check beam", FontSize = 14, LineWidth = 2, Font = "Consolas", HasBorder = true, FillColor = "#FFFF80" },
            new CloudMarkup { Vertices = [new(150, 100), new(250, 100), new(250, 180), new(150, 180)], Color = "#43A047", LineWidth = 0.5, Subject = "Add" },
            new HighlightMarkup { Points = [new(120, 320), new(200, 330), new(280, 310)], Color = "#FFFF00", Thickness = 10 },
        ],
        [PlainPage] = [new CloudMarkup { Vertices = [new(20, 20), new(80, 20), new(50, 80)] }],
    };

    [Theory]
    [InlineData(43.847, 5, 5, 209.109, 1, 1, 0.502, "#FFFF80")] // as other viewers write it: insets left, bottom, right, top, and a yellow fill
    [InlineData(43.847, 209.109, 5, 5, 0.5, 0, 0, null)] // as PurpleStreamPDF once wrote it: left, top, right, bottom, and /C the text colour
    public void A_callout_reads_with_its_box_where_its_leader_starts_and_its_fill(
        double left, double second, double right, double fourth, double red, double green, double blue, string? fill)
    {
        using var file = new TestPdf();
        using (var document = new PdfSharp.Pdf.PdfDocument())
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 1200, 1200);
            var callout = new PdfSharp.Pdf.PdfDictionary(document);
            callout.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Annot");
            callout.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/FreeText");
            callout.Elements["/IT"] = new PdfSharp.Pdf.PdfName("/FreeTextCallout");
            callout.Elements["/Contents"] = new PdfSharp.Pdf.PdfString("Note");
            callout.Elements["/DA"] = new PdfSharp.Pdf.PdfString("0.5 0 0 rg /Helv 9 Tf");
            callout.Elements["/C"] = new PdfSharp.Pdf.PdfArray(document, new PdfSharp.Pdf.PdfReal(red), new PdfSharp.Pdf.PdfReal(green), new PdfSharp.Pdf.PdfReal(blue));
            callout.Elements["/Rect"] = TestPdf.Box(276.202, 742.34, 451.049, 985.799);
            callout.Elements["/RD"] = new PdfSharp.Pdf.PdfArray(document, new PdfSharp.Pdf.PdfReal(left), new PdfSharp.Pdf.PdfReal(second), new PdfSharp.Pdf.PdfReal(right), new PdfSharp.Pdf.PdfReal(fourth));
            // Tip, break point, and where it leaves the box: the middle of its top side.
            callout.Elements["/CL"] = new PdfSharp.Pdf.PdfArray(document, new[] { 281.914, 980.299, 383.049, 795.04, 383.049, 776.69 }.Select(n => (PdfSharp.Pdf.PdfItem)new PdfSharp.Pdf.PdfReal(n)).ToArray());
            document.Internals.AddObject(callout);
            page.Elements["/Annots"] = new PdfSharp.Pdf.PdfArray(document, callout.Reference!);
            document.Save(file.FilePath);
        }

        var text = Assert.IsType<TextMarkup>(Assert.Single(MarkupFile.Load(file.FilePath).MarkupsByPage[0]));
        Assert.Equal(320.049, text.TextPosition.X, 3);
        Assert.Equal(776.69, text.TextPosition.Y, 2);
        Assert.Equal(new PdfPoint(281.914, 980.299), Assert.Single(text.Leaders).Tip);
        Assert.Equal(fill, text.FillColor);
    }

    [Fact]
    public void A_callout_from_another_viewer_with_a_border_width_of_0_reads_without_a_box_and_with_a_leader_that_shows()
    {
        using var file = new TestPdf();
        using (var document = new PdfSharp.Pdf.PdfDocument())
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 1200, 1200);
            var callout = new PdfSharp.Pdf.PdfDictionary(document);
            callout.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Annot");
            callout.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/FreeText");
            callout.Elements["/IT"] = new PdfSharp.Pdf.PdfName("/FreeTextCallout");
            callout.Elements["/Contents"] = new PdfSharp.Pdf.PdfString("Note");
            callout.Elements["/DA"] = new PdfSharp.Pdf.PdfString("1 0 0 rg /Helv 9 Tf");
            var border = new PdfSharp.Pdf.PdfDictionary(document);
            border.Elements["/W"] = new PdfSharp.Pdf.PdfInteger(0); // the box isn't drawn; the leader still is
            callout.Elements["/BS"] = border;
            callout.Elements["/Rect"] = TestPdf.Box(276.202, 742.34, 451.049, 985.799);
            callout.Elements["/RD"] = new PdfSharp.Pdf.PdfArray(document, new[] { 43.847, 5, 5, 209.109 }.Select(n => (PdfSharp.Pdf.PdfItem)new PdfSharp.Pdf.PdfReal(n)).ToArray());
            callout.Elements["/CL"] = new PdfSharp.Pdf.PdfArray(document, new[] { 281.914, 980.299, 383.049, 795.04, 383.049, 776.69 }.Select(n => (PdfSharp.Pdf.PdfItem)new PdfSharp.Pdf.PdfReal(n)).ToArray());
            document.Internals.AddObject(callout);
            page.Elements["/Annots"] = new PdfSharp.Pdf.PdfArray(document, callout.Reference!);
            document.Save(file.FilePath);
        }

        var text = Assert.IsType<TextMarkup>(Assert.Single(MarkupFile.Load(file.FilePath).MarkupsByPage[0]));
        Assert.Single(text.Leaders);
        Assert.False(text.HasBorder);
        Assert.Equal(LabelGeometry.LeaderWidth, text.LineWidth); // drawn here at 0 it would vanish once edited
    }

    [Fact]
    public void A_callout_with_two_leaders_from_another_viewer_reads_both_and_saves_both_where_it_reads_them()
    {
        using var file = new TestPdf();
        using var saved = new TestPdf();
        PdfSharp.Pdf.PdfArray Numbers(PdfSharp.Pdf.PdfDocument document, params double[] numbers) =>
            new(document, [.. numbers.Select(n => (PdfSharp.Pdf.PdfItem)new PdfSharp.Pdf.PdfReal(n))]);
        using (var document = new PdfSharp.Pdf.PdfDocument())
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(-1191.96, -841.98, 1191.96, 841.98);
            var callout = new PdfSharp.Pdf.PdfDictionary(document);
            callout.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Annot");
            callout.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/FreeText");
            callout.Elements["/IT"] = new PdfSharp.Pdf.PdfName("/FreeTextCallout");
            callout.Elements["/Contents"] = new PdfSharp.Pdf.PdfString("135mm");
            callout.Elements["/DA"] = new PdfSharp.Pdf.PdfString("0.5 0 0 rg /Helv 26 Tf");
            callout.Elements["/Rect"] = TestPdf.Box(-546.136, 78.45, 618.414, 386.694);
            callout.Elements["/RD"] = Numbers(document, 323.937, 5, 742.546, 267.245);
            callout.Elements["/CL"] = Numbers(document, -540.636, 326.82, -310.632, 101.45, -222.199, 101.45);
            callout.Elements["/BsiCLAux"] = new PdfSharp.Pdf.PdfArray(document,
                Numbers(document, -540.636, 326.82, -310.632, 101.45, -222.199, 101.45), Numbers(document, 612.914, 380.139, -35.698, 101.45, -124.131, 101.45));
            document.Internals.AddObject(callout);
            page.Elements["/Annots"] = new PdfSharp.Pdf.PdfArray(document, callout.Reference!);
            document.Save(file.FilePath);
        }

        var loaded = MarkupFile.Load(file.FilePath);
        var text = Assert.IsType<TextMarkup>(Assert.Single(loaded.MarkupsByPage[0]));
        Assert.Equal([new(-540.636, 326.82), new(612.914, 380.139)], text.Leaders.Select(leader => leader.Tip));
        Assert.Equal([new(-310.632, 101.45), new(-35.698, 101.45)], text.Leaders.Select(leader => leader.Knee!.Value));
        Assert.Equal([7, 3], text.Leaders.Select(leader => leader.Start)); // from the middles of its left and right sides

        // A third, straight one: saved in the same keys, every leader with a break point, and read back.
        text.Leaders.Add(new(new(0, 300), null, 1));
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);
        var written = TestPdf.AnnotationsByName(saved.FilePath, 0).Values.Single();
        Assert.Equal(3, written["/BsiCLAux"].Count(c => c == '[') - 1);
        Assert.Equal(4, written["/CLEx"].Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(part => double.TryParse(part.Trim('[', ']'), out _)));
        var reloaded = Assert.IsType<TextMarkup>(Assert.Single(MarkupFile.Load(saved.FilePath).MarkupsByPage[0]));
        Assert.Equal(3, reloaded.Leaders.Count);
        Assert.Null(reloaded.Leaders[2].Knee);
        Assert.Equal(1, reloaded.Leaders[2].Start);
    }

    [Fact]
    public void A_pasted_picture_becomes_a_sheet_of_what_it_shows_and_can_be_resized()
    {
        using var file = new TestPdf();
        using var saved = new TestPdf();
        using (var document = new PdfSharp.Pdf.PdfDocument())
        {
            var page = document.AddPage();
            page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 400, 400);
            PdfSharp.Pdf.PdfDictionary Form(string name, PdfSharp.Pdf.PdfDictionary drawn, string content)
            {
                var form = new PdfSharp.Pdf.PdfDictionary(document);
                form.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/XObject");
                form.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Form");
                form.Elements["/BBox"] = TestPdf.Box(50, 100, 100, 150);
                form.Elements["/Resources"] = new PdfSharp.Pdf.PdfDictionary(document) { Elements = { ["/XObject"] = new PdfSharp.Pdf.PdfDictionary(document) { Elements = { [name] = drawn.Reference! } } } };
                form.CreateStream(System.Text.Encoding.ASCII.GetBytes(content));
                document.Internals.AddObject(form);
                return form;
            }
            // A 1 x 1 red picture, one form deep as another viewer may nest it, stretched over the rectangle.
            var image = new PdfSharp.Pdf.PdfDictionary(document);
            image.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/XObject");
            image.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Image");
            image.Elements["/Width"] = new PdfSharp.Pdf.PdfInteger(1);
            image.Elements["/Height"] = new PdfSharp.Pdf.PdfInteger(1);
            image.Elements["/ColorSpace"] = new PdfSharp.Pdf.PdfName("/DeviceRGB");
            image.Elements["/BitsPerComponent"] = new PdfSharp.Pdf.PdfInteger(8);
            image.CreateStream([255, 0, 0]);
            document.Internals.AddObject(image);
            var appearance = Form("/Fm0", Form("/Im0", image, "q 50 0 0 50 50 100 cm /Im0 Do Q"), "/Fm0 Do");
            PdfSharp.Pdf.PdfDictionary Square(double left)
            {
                var square = new PdfSharp.Pdf.PdfDictionary(document);
                square.Elements["/Type"] = new PdfSharp.Pdf.PdfName("/Annot");
                square.Elements["/Subtype"] = new PdfSharp.Pdf.PdfName("/Square");
                square.Elements["/Rect"] = TestPdf.Box(left, 100, left + 50, 150);
                document.Internals.AddObject(square);
                return square;
            }
            var pasted = Square(50);
            pasted.Elements["/AP"] = new PdfSharp.Pdf.PdfDictionary(document) { Elements = { ["/N"] = appearance.Reference! } };
            page.Elements["/Annots"] = new PdfSharp.Pdf.PdfArray(document, pasted.Reference!, Square(200).Reference!);
            document.Save(file.FilePath);
        }

        var loaded = MarkupFile.Load(file.FilePath);
        var markups = loaded.MarkupsByPage[0];
        Assert.IsType<RectangleMarkup>(markups[1]);
        var picture = Assert.IsType<PlacedSheetMarkup>(markups[0]);
        Assert.True(picture.KeepsWhite);
        Assert.Equal((new PdfPoint(50, 150), new PdfPoint(100, 100)), (picture.TopLeft, picture.BottomRight));
        var pixels = PlacedSheet.Render(picture.Source, 1, null, keepWhite: true);
        Assert.Equal((50, 50), (pixels.Width, pixels.Height));
        int middle = (25 * pixels.Width + 25) * 4;
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels.BgraPixels[middle..(middle + 4)]); // red, solid

        // Twice as wide: it saves as a sheet, the picture stretched, and loads back as one.
        picture.BottomRight = new PdfPoint(150, 100);
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);
        var reloaded = Assert.IsType<PlacedSheetMarkup>(MarkupFile.Load(saved.FilePath).MarkupsByPage[0][0]);
        Assert.True(reloaded.KeepsWhite);
        Assert.Equal(new PdfPoint(150, 100), reloaded.BottomRight);
    }

    [Fact]
    public void Saved_markups_load_back_the_same()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        var original = SampleMarkups();

        MarkupFile.Save(MarkupFile.Load(source.FilePath), original, saved.FilePath);
        var reloaded = MarkupFile.Load(saved.FilePath).MarkupsByPage;

        foreach (var pageIndex in original.Keys)
        {
            Assert.Equal(original[pageIndex].Count, reloaded[pageIndex].Count);
            for (int i = 0; i < original[pageIndex].Count; i++) AssertSameMarkup(original[pageIndex][i], reloaded[pageIndex][i]);
        }
    }

    [Fact]
    public void Text_keeps_its_border_with_or_without_a_leader()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> original =
        [
            new TextMarkup { TextPosition = new(100, 500), Text = "Boxed note", HasBorder = true, BoxWidth = 90, BoxHeight = 30 },
            new TextMarkup { TextPosition = new(100, 400), Text = "Plain note" },
            new TextMarkup { TextPosition = new(300, 400), Text = "Tag", Leaders = [new(new(250, 300), null, 5)] },
        ];
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[PlainPage].AddRange(original);
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath).MarkupsByPage[PlainPage].TakeLast(3).ToList();
        for (int i = 0; i < original.Count; i++) AssertSameMarkup(original[i], reloaded[i]);
    }

    [Fact]
    public void Who_drew_and_changed_a_markup_and_when_is_kept_in_the_file()
    {
        using var source = TestPdf.Create();
        using var first = new TestPdf();
        using var second = new TestPdf();
        var drawnAt = new DateTime(2026, 11, 20, 9, 30, 0);
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[PlainPage].Add(new LineMarkup { Start = new(20, 20), End = new(80, 40), Author = "Person A", Created = drawnAt });
        MarkupFile.Save(loaded, loaded.MarkupsByPage, first.FilePath);

        var reloaded = MarkupFile.Load(first.FilePath);
        var line = Assert.IsType<LineMarkup>(reloaded.MarkupsByPage[PlainPage].Last());
        Assert.Equal("Person A", line.Author);
        Assert.Equal(drawnAt, line.Created);
        Assert.Null(line.ModifiedBy);
        Assert.True(line.IsUnchangedFromFile); // reading the history is not a change

        line.MoveBy(5, 0);
        MarkupFile.Save(reloaded, reloaded.MarkupsByPage, second.FilePath);
        var changed = Assert.IsType<LineMarkup>(MarkupFile.Load(second.FilePath).MarkupsByPage[PlainPage].Last());
        Assert.Equal("Person A", changed.Author); // still the author
        Assert.Equal(drawnAt, changed.Created);
        Assert.Equal(Environment.UserName, changed.ModifiedBy);
        Assert.True(changed.Modified > drawnAt);
    }

    [Fact]
    public void A_copy_is_a_new_markup_by_whoever_made_it()
    {
        var original = new LineMarkup { Author = "Person A", Created = new DateTime(2026, 1, 1), ModifiedBy = "Person B" };
        var copy = original.CopyMapped(point => point);
        Assert.Equal(Environment.UserName, copy.Author);
        Assert.Null(copy.ModifiedBy);
        Assert.Equal("Person A", original.CopyMapped(point => point, keepAuthor: true).Author);
    }

    [Fact]
    public void A_turned_page_is_saved_turned_with_its_markups_still_on_the_drawing()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        var loaded = MarkupFile.Load(source.FilePath);
        var markups = loaded.MarkupsByPage[PlainPage];
        markups.Add(new LineMarkup { Start = new(20, 20), End = new(80, 40) });

        loaded.RotatePage(PlainPage, 90);
        loaded.RotatePage(RotatedPage, -90);
        Assert.True(loaded.HasTurnedPages);
        Assert.NotSame(loaded.OriginalBytes, MarkupFile.RenderBytes(loaded, new HashSet<string>())); // the page is drawn turned
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath);
        Assert.Equal(90, reloaded.Pages[PlainPage].Rotation);
        Assert.Equal(0, reloaded.Pages[RotatedPage].Rotation); // was 90
        var line = Assert.IsType<LineMarkup>(reloaded.MarkupsByPage[PlainPage].Last());
        AssertClose(new(20, 20), line.Start);
        AssertClose(new(80, 40), line.End);

        loaded.RotatePage(PlainPage, -90);
        loaded.RotatePage(RotatedPage, 90);
        Assert.False(loaded.HasTurnedPages); // turned back
    }

    [Fact]
    public void Other_annotations_survive_and_saving_twice_does_not_duplicate()
    {
        using var source = TestPdf.Create();
        using var first = new TestPdf();
        using var second = new TestPdf();

        MarkupFile.Save(MarkupFile.Load(source.FilePath), SampleMarkups(), first.FilePath);
        var loadedFirst = MarkupFile.Load(first.FilePath);
        MarkupFile.Save(loadedFirst, loadedFirst.MarkupsByPage, second.FilePath);

        var subtypes = TestPdf.AnnotationSubtypes(File.ReadAllBytes(second.FilePath), RotatedPage);
        Assert.Equal(["/Square", "/Ink", "/FreeText", "/FreeText", "/Polygon", "/Ink"], subtypes);
    }

    [Fact]
    public void Markups_are_saved_in_their_stacking_order_and_other_annotations_keep_their_places()
    {
        using var source = TestPdf.Create();
        using var first = new TestPdf();
        using var second = new TestPdf();
        MarkupFile.Save(MarkupFile.Load(source.FilePath), SampleMarkups(), first.FilePath);
        var loaded = MarkupFile.Load(first.FilePath);
        var page = loaded.MarkupsByPage[RotatedPage];
        page.Reverse(); // the highlight to the back, the text to the front
        page.Add(new LineMarkup { Start = new(10, 10), End = new(60, 60) }); // a new one, on top

        MarkupFile.Save(loaded, loaded.MarkupsByPage, second.FilePath);

        Assert.Equal(["/Square", "/Ink", "/Ink", "/Polygon", "/FreeText", "/FreeText", "/Line"], TestPdf.AnnotationSubtypes(File.ReadAllBytes(second.FilePath), RotatedPage));
        var reloaded = MarkupFile.Load(second.FilePath).MarkupsByPage[RotatedPage];
        Assert.Equal([typeof(HighlightMarkup), typeof(CloudMarkup), typeof(TextMarkup), typeof(TextMarkup), typeof(LineMarkup)], reloaded.Select(markup => markup.GetType()).TakeLast(5));
    }

    [Fact]
    public void Page_keeps_unchanged_markups_and_is_drawn_without_changed_or_deleted_ones()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        MarkupFile.Save(MarkupFile.Load(source.FilePath), SampleMarkups(), saved.FilePath);
        var loaded = MarkupFile.Load(saved.FilePath);

        // Nothing changed yet: the page is drawn straight from the file, with every markup's own appearance.
        Assert.Empty(MarkupFile.AnnotationsToHide(loaded));
        Assert.All(loaded.MarkupsByPage[RotatedPage], markup => Assert.True(markup.IsUnchangedFromFile));

        // Move the text, delete the cloud: both are now drawn by the markup layer, so the page hides the file's versions.
        var rotatedPageMarkups = loaded.MarkupsByPage[RotatedPage];
        rotatedPageMarkups.OfType<TextMarkup>().Single(text => text.Leaders.Count == 0).MoveBy(5, 5);
        rotatedPageMarkups.Remove(rotatedPageMarkups.OfType<CloudMarkup>().Single());
        var renderBytes = MarkupFile.RenderBytes(loaded, MarkupFile.AnnotationsToHide(loaded));

        // The square and the opaque pen stroke (not editable) stay, and so do the unchanged callout and highlight.
        Assert.Equal(["/Square", "/Ink", "/FreeText", "/Ink"], TestPdf.AnnotationSubtypes(renderBytes, RotatedPage));
        Assert.Single(TestPdf.AnnotationSubtypes(renderBytes, PlainPage));
    }

    [Fact]
    public void Tags_pen_lines_and_rectangles_load_back_the_same_and_are_drawn()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> original =
        [
            new TextMarkup { Leaders = [new(new(300, 200), null, 7)], TextPosition = new(400, 300), Text = "Tag", Ending = LineEnding.None },
            new TextMarkup { Leaders = [new(new(520, 360), null, 3)], TextPosition = new(450, 330), Text = "Turned", HasBorder = true, Rotation = 30 }, // turned: its corner and leader start kept
            new CloudMarkup { Vertices = [new(150, 100), new(250, 100), new(250, 180)], TextPosition = new(300, 120), Text = "Cloud tag", FontSize = 10, Ending = LineEnding.Dot },
            new PenMarkup { Points = [new(120, 320), new(200, 330), new(280, 310)], Color = "#000000", LineWidth = 2 },
            new LineMarkup { Start = new(140, 260), End = new(240, 280), Ending = LineEnding.Arrow, LineWidth = 3 },
            new LineMarkup { Start = new(150, 300), End = new(250, 310), Ending = LineEnding.Dot },
            new LineMarkup { Start = new(150, 330), End = new(250, 340), StartEnding = LineEnding.Tick, Ending = LineEnding.Arrow }, // both ends
            new RectangleMarkup { Corner1 = new(330, 150), Corner2 = new(380, 250), Color = "#123456", LineWidth = 2 },
            new CloudMarkup { Vertices = [new(400, 60), new(440, 100)], Shape = AreaShape.Box, Style = AreaLineStyle.Dashed, TextPosition = new(450, 115), Text = "Box", Ending = LineEnding.Arrow, LeaderStart = 6, Knee = new(470, 90), Tip = new(420, 55), TagWidth = 80, TagHeight = 40, Align = TextAlign.Center, VerticalAlign = TextVerticalAlign.Bottom, Leaders = [new(new(500, 60), new(480, 70), 2), new(new(520, 130), null, 4)], LeaderWidth = 0.5 },
            new CloudMarkup { Vertices = [new(400, 130), new(460, 190)], Shape = AreaShape.Circle, Style = AreaLineStyle.Solid, TextPosition = new(465, 205), Text = "Circle", TagRotation = -45 },
            new CloudMarkup { Vertices = [new(400, 230), new(460, 290)], Shape = AreaShape.Circle, Style = AreaLineStyle.None },
            new RectangleMarkup { Corner1 = new(100, 400), Corner2 = new(160, 440), LineWidth = 2, FillColor = "#FFFF00" },
            new RectangleMarkup { Corner1 = new(200, 400), Corner2 = new(260, 440), FillColor = RectangleMarkup.MaskFill, HasOutline = false },
        ];
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [RotatedPage] = original }, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath);
        Assert.Equal(original.Count, reloaded.MarkupsByPage[RotatedPage].Count);
        for (int i = 0; i < original.Count; i++) AssertSameMarkup(original[i], reloaded.MarkupsByPage[RotatedPage][i]);

        var (pixels, width, _) = new PdfRenderer(File.ReadAllBytes(saved.FilePath)).Render(RotatedPage, scale: 1);
        var page = reloaded.Pages[RotatedPage];
        Assert.True(HasInkNear(pixels, width, page.ToView(new PdfPoint(200, 330)), radius: 2), "No pen stroke drawn");
        Assert.True(HasInkNear(pixels, width, page.ToView(new PdfPoint(190, 270)), radius: 2), "No line drawn");
        Assert.True(HasInkNear(pixels, width, page.ToView(new PdfPoint(330, 200)), radius: 2), "No rectangle side drawn");
        Assert.False(HasInkNear(pixels, width, page.ToView(new PdfPoint(355, 200)), radius: 5), "The rectangle should not be filled");
        var circle = ViewRect.Around([page.ToView(new PdfPoint(400, 130)), page.ToView(new PdfPoint(460, 190))]);
        Assert.True(HasInkNear(pixels, width, new ViewPoint(circle.Left, (circle.Top + circle.Bottom) / 2), radius: 2), "No circle drawn");
        var hidden = ViewRect.Around([page.ToView(new PdfPoint(400, 230)), page.ToView(new PdfPoint(460, 290))]);
        Assert.False(HasInkNear(pixels, width, new ViewPoint(hidden.Left, (hidden.Top + hidden.Bottom) / 2), radius: 2), "An area without an outline should not be drawn");
    }

    [Fact]
    public void Dashed_and_dash_dot_lines_load_back_in_their_style()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> original =
        [
            new LineMarkup { Start = new(100, 100), End = new(300, 100), Style = AreaLineStyle.Dashed },
            new LineMarkup { Start = new(100, 150), End = new(300, 150), Style = AreaLineStyle.DashDot, LineWidth = 0.25 },
            new CadLineMarkup { Points = [new(100, 200), new(300, 200)], Style = AreaLineStyle.DashDot, LineWidth = 0.25 },
            new CadLineMarkup { Points = [new(100, 250), new(300, 250)] },
        ];
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [RotatedPage] = original }, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath).MarkupsByPage[RotatedPage];
        Assert.Equal([AreaLineStyle.Dashed, AreaLineStyle.DashDot, AreaLineStyle.DashDot, AreaLineStyle.Solid],
            reloaded.Select(markup => markup switch { LineMarkup line => line.Style, CadLineMarkup line => line.Style, _ => AreaLineStyle.None }));
    }

    [Fact]
    public void Lines_keep_the_scale_their_dashes_were_drawn_at()
    {
        double at1to100 = DrawingScale.FromRatio(100);
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> original =
        [
            new LineMarkup { Start = new(100, 100), End = new(300, 100), Style = AreaLineStyle.Dashed, DashMmPerPoint = at1to100 },
            new CadLineMarkup { Points = [new(100, 200), new(300, 200)], Style = AreaLineStyle.DashDot, DashMmPerPoint = at1to100 },
            new CadLineMarkup { Points = [new(100, 250), new(300, 250)], Style = AreaLineStyle.DashDot },
        ];
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [RotatedPage] = original }, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath).MarkupsByPage[RotatedPage];
        Assert.Equal([at1to100, at1to100, null],
            reloaded.Select(markup => markup switch { LineMarkup line => line.DashMmPerPoint, CadLineMarkup line => line.DashMmPerPoint, _ => -1 }), new ToleranceComparer());
        Assert.All(reloaded, markup => Assert.True(markup.IsUnchangedFromFile));
    }

    sealed class ToleranceComparer : IEqualityComparer<double?>
    {
        public bool Equals(double? x, double? y) => x == null ? y == null : y != null && Math.Abs(x.Value - y.Value) < 1e-6;
        public int GetHashCode(double? value) => 0;
    }

    [Fact]
    public void Dashes_are_closer_together_at_smaller_scales()
    {
        double DashAt(double? ratio) => CloudMarkup.DashLengths(AreaLineStyle.Dashed, 1, ratio is { } r ? DrawingScale.FromRatio(r) : null)![0];

        Assert.Equal(DashAt(null), DashAt(CloudMarkup.DashReferenceScale), 6); // as on paper at the reference scale
        Assert.Equal(DashAt(20) / 2, DashAt(40), 6);
        Assert.Equal(DashAt(null) / 4, DashAt(1000), 6); // no shorter than a quarter
        Assert.Equal(DashAt(null) * 2, DashAt(1), 6); // no longer than twice
    }

    [Fact]
    public void Can_save_over_the_file_that_was_opened()
    {
        using var source = TestPdf.Create();
        MarkupFile.Save(MarkupFile.Load(source.FilePath), SampleMarkups(), source.FilePath);

        Assert.Equal(4, MarkupFile.Load(source.FilePath).MarkupsByPage[RotatedPage].Count);
        Assert.False(File.Exists(source.FilePath + ".saving"));
    }

    [Theory]
    [InlineData(RotatedPage)]
    [InlineData(PlainPage)]
    public void Other_viewers_can_draw_the_saved_markups(int pageIndex)
    {
        // PDFium (Chrome's engine) only shows an annotation if its appearance stream is valid and in the right place.
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        var loaded = MarkupFile.Load(source.FilePath);
        var markups = SampleMarkups();
        MarkupFile.Save(loaded, markups, saved.FilePath);

        var renderer = new PdfRenderer(File.ReadAllBytes(saved.FilePath));
        var (pixels, width, _) = renderer.Render(pageIndex, scale: 1);
        var page = loaded.Pages[pageIndex];

        foreach (var cloud in markups[pageIndex].OfType<CloudMarkup>())
        {
            // The first arc starts at the first vertex, so the stroke passes through that pixel.
            var corner = page.ToView(cloud.Vertices[0]);
            Assert.True(HasInkNear(pixels, width, corner, radius: 3), $"No cloud drawn near {corner}");
        }
        foreach (var highlight in markups[pageIndex].OfType<HighlightMarkup>())
        {
            var middlePoint = page.ToView(highlight.Points[1]);
            Assert.True(HasInkNear(pixels, width, middlePoint, radius: 2), $"No highlight drawn near {middlePoint}");
        }
        foreach (var text in markups[pageIndex].OfType<TextMarkup>())
        {
            var box = LabelGeometry.Box(page.ToView(text.TextPosition), text.Text, text.FontSize, hasBorder: false, text.LineWidth);
            var middleOfFirstLine = new ViewPoint(box.Left + box.Width / 4, box.Top + text.FontSize * 0.6);
            Assert.True(HasInkNear(pixels, width, middleOfFirstLine, radius: 6), "No text drawn in the text box");
        }
    }

    static bool HasInkNear(byte[] bgraPixels, int width, ViewPoint center, int radius)
    {
        int height = bgraPixels.Length / 4 / width;
        for (int y = (int)center.Y - radius; y <= (int)center.Y + radius; y++)
        for (int x = (int)center.X - radius; x <= (int)center.X + radius; x++)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) continue;
            int offset = (y * width + x) * 4;
            bool opaque = bgraPixels[offset + 3] > 0;
            bool notWhite = bgraPixels[offset] < 200 || bgraPixels[offset + 1] < 200 || bgraPixels[offset + 2] < 200;
            if (opaque && notWhite) return true;
        }
        return false;
    }

    static void AssertSameMarkup(Markup expected, Markup actual)
    {
        Assert.IsType(expected.GetType(), actual);
        Assert.Equal(expected.Color, actual.Color);
        Assert.Equal(expected.Font, actual.Font);
        Assert.Equal(expected.Subject, actual.Subject);
        switch (expected)
        {
            case TextMarkup text:
                var actualText = (TextMarkup)actual;
                Assert.Equal(text.Text, actualText.Text);
                Assert.Equal(text.FontSize, actualText.FontSize);
                Assert.Equal((text.BoxWidth, text.BoxHeight), (actualText.BoxWidth, actualText.BoxHeight));
                Assert.Equal(text.Align, actualText.Align);
                Assert.Equal(text.LineWidth, actualText.LineWidth);
                Assert.Equal(text.HasBorder, actualText.HasBorder);
                Assert.Equal(text.Outline, actualText.Outline);
                Assert.Equal(text.Rotation, actualText.Rotation, 6);
                AssertClose(text.TextPosition, actualText.TextPosition);
                Assert.Equal(text.Leaders.Count, actualText.Leaders.Count);
                if (text.Leaders.Count > 0) Assert.Equal(text.Ending, actualText.Ending);
                foreach (var (leader, actualLeader) in text.Leaders.Zip(actualText.Leaders))
                {
                    AssertClose(leader.Tip, actualLeader.Tip);
                    Assert.Equal((leader.Start, leader.Knee.HasValue), (actualLeader.Start, actualLeader.Knee.HasValue));
                    if (leader.Knee is { } knee) AssertClose(knee, actualLeader.Knee!.Value);
                }
                break;
            case HighlightMarkup highlight:
                var actualHighlight = (HighlightMarkup)actual;
                Assert.Equal(highlight.Thickness, actualHighlight.Thickness);
                Assert.Equal(highlight.Points.Count, actualHighlight.Points.Count);
                for (int i = 0; i < highlight.Points.Count; i++) AssertClose(highlight.Points[i], actualHighlight.Points[i]);
                break;
            case CloudMarkup cloud:
                var actualCloud = (CloudMarkup)actual;
                Assert.Equal(cloud.LineWidth, actualCloud.LineWidth);
                Assert.Equal(cloud.Vertices.Count, actualCloud.Vertices.Count);
                for (int i = 0; i < cloud.Vertices.Count; i++) AssertClose(cloud.Vertices[i], actualCloud.Vertices[i]);
                Assert.Equal(cloud.TextPosition.HasValue, actualCloud.TextPosition.HasValue);
                if (cloud.TextPosition is { } tag) AssertClose(tag, actualCloud.TextPosition!.Value);
                Assert.Equal(cloud.Text, actualCloud.Text);
                Assert.Equal(cloud.FontSize, actualCloud.FontSize);
                Assert.Equal(cloud.Ending, actualCloud.Ending);
                Assert.Equal(cloud.Shape, actualCloud.Shape);
                Assert.Equal(cloud.Style, actualCloud.Style);
                Assert.Equal(cloud.LeaderStart, actualCloud.LeaderStart);
                Assert.Equal(cloud.Knee.HasValue, actualCloud.Knee.HasValue);
                if (cloud.Knee is { } tagKnee) AssertClose(tagKnee, actualCloud.Knee!.Value);
                Assert.Equal(cloud.Tip.HasValue, actualCloud.Tip.HasValue);
                if (cloud.Tip is { } tagTip) AssertClose(tagTip, actualCloud.Tip!.Value);
                Assert.Equal(cloud.TagWidth, actualCloud.TagWidth);
                Assert.Equal(cloud.TagHeight, actualCloud.TagHeight);
                Assert.Equal(cloud.Align, actualCloud.Align);
                Assert.Equal(cloud.VerticalAlign, actualCloud.VerticalAlign);
                Assert.Equal(cloud.TagRotation, actualCloud.TagRotation, 6);
                Assert.Equal(cloud.Leaders.Count, actualCloud.Leaders.Count);
                for (int i = 0; i < cloud.Leaders.Count; i++)
                {
                    AssertClose(cloud.Leaders[i].Tip, actualCloud.Leaders[i].Tip);
                    Assert.Equal(cloud.Leaders[i].Knee.HasValue, actualCloud.Leaders[i].Knee.HasValue);
                    if (cloud.Leaders[i].Knee is { } bend) AssertClose(bend, actualCloud.Leaders[i].Knee!.Value);
                    Assert.Equal(cloud.Leaders[i].Start, actualCloud.Leaders[i].Start);
                }
                Assert.Equal(cloud.LeaderWidth, actualCloud.LeaderWidth);
                break;
            case PenMarkup pen:
                var actualPen = (PenMarkup)actual;
                Assert.Equal(pen.LineWidth, actualPen.LineWidth);
                Assert.Equal(pen.Points.Count, actualPen.Points.Count);
                for (int i = 0; i < pen.Points.Count; i++) AssertClose(pen.Points[i], actualPen.Points[i]);
                break;
            case LineMarkup line:
                var actualLine = (LineMarkup)actual;
                Assert.Equal(line.LineWidth, actualLine.LineWidth);
                Assert.Equal((line.StartEnding, line.Ending), (actualLine.StartEnding, actualLine.Ending));
                AssertClose(line.Start, actualLine.Start);
                AssertClose(line.End, actualLine.End);
                break;
            case RectangleMarkup rectangle:
                var actualRectangle = (RectangleMarkup)actual;
                Assert.Equal(rectangle.LineWidth, actualRectangle.LineWidth);
                Assert.Equal(rectangle.FillColor, actualRectangle.FillColor);
                Assert.Equal(rectangle.HasOutline, actualRectangle.HasOutline);
                // Read back as bottom-left and top-right, whichever corners were clicked.
                AssertClose(new(Math.Min(rectangle.Corner1.X, rectangle.Corner2.X), Math.Min(rectangle.Corner1.Y, rectangle.Corner2.Y)), actualRectangle.Corner1);
                AssertClose(new(Math.Max(rectangle.Corner1.X, rectangle.Corner2.X), Math.Max(rectangle.Corner1.Y, rectangle.Corner2.Y)), actualRectangle.Corner2);
                break;
        }
    }

    static void AssertClose(PdfPoint expected, PdfPoint actual)
    {
        Assert.Equal(expected.X, actual.X, 0.01);
        Assert.Equal(expected.Y, actual.Y, 0.01);
    }
}
