using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

/// <summary>What a file from elsewhere, or a second round of changes, must not lose or break.</summary>
public class ReviewFixesTests
{
    static byte[] Changed(byte[] pdfBytes, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Modify);
        change(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static byte[] TextPdf(string extraContent = "")
    {
        using var source = TestPdf.CreateWithText(extraContent: extraContent);
        return File.ReadAllBytes(source.FilePath);
    }

    static PdfDictionary AddAnnotation(PdfDocument document, string subtype, PdfRectangle rect, params (string Key, PdfItem Value)[] entries)
    {
        var page = document.Pages[0];
        var annotation = new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/Annot"), ["/Subtype"] = new PdfName(subtype), ["/Rect"] = rect } };
        foreach (var (key, value) in entries) annotation.Elements[key] = value;
        document.Internals.AddObject(annotation);
        if (page.Elements.GetObject("/Annots") is not PdfArray annotations) page.Elements["/Annots"] = annotations = new PdfArray(document);
        annotations.Elements.Add(annotation.Reference!);
        return annotation;
    }

    static PdfArray Numbers(PdfDocument document, params double[] numbers) => new(document, numbers.Select(PdfItem (number) => new PdfReal(number)).ToArray());

    // ---- Scale --------------------------------------------------------------------------------

    static string ScaleOf(byte[] pdfBytes) => DrawingScale.Describe(MarkupFile.Load(pdfBytes).MmPerPointByPage[0]);

    static byte[] WithScale(byte[] pdfBytes, double ratio)
    {
        var loaded = MarkupFile.Load(pdfBytes);
        loaded.MmPerPointByPage[0] = DrawingScale.FromRatio(ratio);
        return MarkupFile.SaveToBytes(loaded);
    }

    [Fact]
    public void A_scale_changed_after_the_first_save_is_saved()
    {
        var first = WithScale(TextPdf(), 100);
        Assert.Equal("1:100", ScaleOf(first));
        Assert.Equal("1:50", ScaleOf(WithScale(first, 50)));
    }

    static byte[] WithViewports(params double[] ratios) => Changed(TextPdf(), document => document.Pages[0].Elements["/VP"] = new PdfArray(document, ratios.Select(PdfItem (ratio) =>
        new PdfDictionary(document)
        {
            Elements =
            {
                ["/Type"] = new PdfName("/Viewport"), ["/Name"] = new PdfString($"View {ratio}"),
                ["/Measure"] = new PdfDictionary(document)
                {
                    Elements =
                    {
                        ["/Subtype"] = new PdfName("/RL"),
                        ["/X"] = new PdfArray(document, new PdfDictionary(document) { Elements = { ["/U"] = new PdfString("mm"), ["/C"] = new PdfReal(DrawingScale.FromRatio(ratio)) } }),
                    },
                },
            },
        }).ToArray()));

    static List<string> ViewportNames(byte[] pdfBytes)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        return ((PdfArray)document.Pages[0].Elements.GetObject("/VP")!).Elements.Select(item => ((PdfDictionary)Resolved(item)).Elements.GetString("/Name")).ToList();
    }

    static PdfItem Resolved(PdfItem item) => item is PdfSharp.Pdf.Advanced.PdfReference reference ? reference.Value : item;

    [Fact]
    public void Another_viewers_one_scale_is_changed_where_it_is()
    {
        var changed = WithScale(WithViewports(100, 100), 50);
        Assert.Equal("1:50", ScaleOf(changed));
        Assert.Equal(["View 100", "View 100"], ViewportNames(changed));
    }

    [Fact]
    public void A_page_scale_set_beside_details_with_their_own_is_kept_and_can_be_changed_again()
    {
        var set = WithScale(WithViewports(100, 20), 50);
        Assert.Equal("1:50", ScaleOf(set));
        var again = WithScale(set, 75);
        Assert.Equal("1:75", ScaleOf(again));
        Assert.Equal(["Sheet", "View 100", "View 20"], ViewportNames(again)); // first, so other viewers still use the details' own
    }

    // ---- Files that couldn't be saved ---------------------------------------------------------

    [Fact]
    public void A_markup_listed_twice_is_read_once_and_the_file_can_be_saved()
    {
        var bytes = Changed(TextPdf(), document =>
        {
            for (int i = 0; i < 2; i++) AddAnnotation(document, "/Line", TestPdf.Box(0, 0, 110, 110), ("/L", Numbers(document, 10, 10, 100, 100 - i)));
            var annotations = (PdfArray)document.Pages[0].Elements.GetObject("/Annots")!;
            annotations.Elements.Add(annotations.Elements[0]);
        });
        var loaded = MarkupFile.Load(bytes);
        Assert.Equal(2, loaded.MarkupsByPage[0].Count);
        loaded.MarkupsByPage[0][0].Color = "#00FF00";

        var saved = MarkupFile.SaveToBytes(loaded);

        Assert.Equal("#00FF00", MarkupFile.Load(saved).MarkupsByPage[0][0].Color);
        Assert.Equal(2, TestPdf.AnnotationSubtypes(saved, 0).Count);
    }

    [Fact]
    public void Thousands_of_bookmarks_dont_stop_saving_or_deleting_a_page()
    {
        const int Count = 20000;
        var bytes = Changed(TextPdf(), document =>
        {
            document.AddPage();
            var root = new PdfDictionary(document);
            document.Internals.AddObject(root);
            PdfDictionary? last = null;
            for (int i = 0; i < Count; i++)
            {
                var item = new PdfDictionary(document) { Elements = { ["/Title"] = new PdfString($"Mark {i}"), ["/Parent"] = root.Reference!, ["/Dest"] = new PdfArray(document, document.Pages[i % 2].Reference!, new PdfName("/Fit")) } };
                document.Internals.AddObject(item);
                if (last == null) root.Elements["/First"] = item.Reference!;
                else (last.Elements["/Next"], item.Elements["/Prev"]) = (item.Reference!, last.Reference!);
                last = item;
            }
            root.Elements["/Last"] = last!.Reference!;
            root.Elements["/Count"] = new PdfInteger(Count);
            document.Internals.Catalog.Elements["/Outlines"] = root.Reference!;
        });

        byte[] saved = [], shorter = [];
        var window = new Thread(() => // as much stack as the app's window has
        {
            saved = MarkupFile.SaveToBytes(MarkupFile.Load(bytes));
            shorter = PageEditor.Rearrange(bytes, [0]);
        }, 1024 * 1024);
        window.Start();
        window.Join();

        Assert.Equal(Count, BookmarkCount(saved));
        Assert.Equal(Count / 2, BookmarkCount(shorter)); // those to the deleted page are gone
    }

    static int BookmarkCount(byte[] pdfBytes)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Modify);
        return ((PdfDictionary)document.Internals.Catalog.Elements.GetObject("/Outlines")!).Elements.GetInteger("/Count");
    }

    // ---- Redaction ----------------------------------------------------------------------------

    static readonly PdfRect MaskArea = new(100, 100, 200, 200);

    static RectangleMarkup Mask() => new()
    {
        Corner1 = new(MaskArea.Left, MaskArea.Bottom), Corner2 = new(MaskArea.Right, MaskArea.Top),
        HasOutline = false, FillColor = RectangleMarkup.MaskFill, FillPattern = HatchPattern.Solid,
    };

    static byte[] WithMarkups(byte[] pdfBytes, params Markup[] markups)
    {
        var loaded = MarkupFile.Load(pdfBytes);
        loaded.MarkupsByPage[0].AddRange(markups);
        return MarkupFile.SaveToBytes(loaded);
    }

    [Fact]
    public void A_note_partly_under_a_mask_goes_whole_and_plain_shapes_stay()
    {
        var line = new LineMarkup { Start = new(50, 150), End = new(300, 150) };
        var handwriting = new PenMarkup { Points = [new(190, 120), new(230, 130), new(260, 120)] };
        var beside = new TextMarkup { TextPosition = new(250, 60), Text = "Beside" };
        var bytes = WithMarkups(TextPdf(), new TextMarkup { TextPosition = new(150, 210), Text = "Secret price", FontSize = 20 }, line, handwriting, beside, Mask());

        Assert.Equal(2, Redaction.CountPartlyCovered(bytes));
        var left = MarkupFile.Load(Redaction.Apply(bytes)).MarkupsByPage[0];

        Assert.Equal(3, left.Count);
        Assert.Single(left.OfType<LineMarkup>());
        Assert.Equal("Beside", Assert.Single(left.OfType<TextMarkup>()).Text);
        Assert.Contains(left, Redaction.IsMask);
    }

    [Fact]
    public void A_mask_reaching_into_another_mask_stays()
    {
        var second = Mask();
        second.Corner2 = new(300, 300);
        var left = MarkupFile.Load(Redaction.Apply(WithMarkups(TextPdf(), second, Mask()))).MarkupsByPage[0];
        Assert.Contains(left, markup => markup is RectangleMarkup { Corner2.X: > 299 });
    }

    [Fact]
    public void Redacting_takes_out_the_page_preview_and_what_was_typed_in_a_field()
    {
        var bytes = WithMarkups(Changed(TextPdf(), document =>
        {
            var preview = new PdfDictionary(document);
            preview.CreateStream([1, 2, 3]);
            document.Internals.AddObject(preview);
            document.Pages[0].Elements["/Thumb"] = preview.Reference!;
            var field = AddAnnotation(document, "/Widget", TestPdf.Box(120, 120, 260, 140), ("/FT", new PdfName("/Tx")), ("/T", new PdfString("Fee")), ("/V", new PdfString("SecretFee")));
            var form = new PdfDictionary(document) { Elements = { ["/Fields"] = new PdfArray(document, field.Reference!) } };
            document.Internals.Catalog.Elements["/AcroForm"] = form;
        }), Mask());
        Assert.Contains("SecretFee", Encoding.Latin1.GetString(bytes));

        var redacted = Redaction.Apply(bytes);

        Assert.DoesNotContain("SecretFee", Encoding.Latin1.GetString(redacted));
        using var document = PdfReader.Open(new MemoryStream(redacted), PdfDocumentOpenMode.Import);
        Assert.False(document.Pages[0].Elements.ContainsKey("/Thumb"));
    }

    // ---- Layers -------------------------------------------------------------------------------

    /// <summary>A page with a black box on the layer Hidden, which is off, and nothing else; and a layer Shown.</summary>
    static TestPdf CreateWithHiddenLayer()
    {
        var testPdf = new TestPdf();
        using var document = new PdfDocument();
        var page = document.AddPage();
        page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 200, 200);
        PdfDictionary Group(string name)
        {
            var group = new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/OCG"), ["/Name"] = new PdfString(name) } };
            document.Internals.AddObject(group);
            return group;
        }
        var (hidden, shown) = (Group("Hidden"), Group("Shown"));
        var content = new PdfDictionary(document);
        content.CreateStream("/OC /L1 BDC 0 g 50 50 100 100 re f EMC /OC /L2 BDC EMC"u8.ToArray());
        document.Internals.AddObject(content);
        page.Elements["/Contents"] = content.Reference!;
        page.Resources.Elements["/Properties"] = new PdfDictionary(document) { Elements = { ["/L1"] = hidden.Reference!, ["/L2"] = shown.Reference! } };
        document.Internals.Catalog.Elements["/OCProperties"] = new PdfDictionary(document)
        {
            Elements =
            {
                ["/OCGs"] = new PdfArray(document, hidden.Reference!, shown.Reference!),
                ["/D"] = new PdfDictionary(document) { Elements = { ["/OFF"] = new PdfArray(document, hidden.Reference!), ["/Order"] = new PdfArray(document, shown.Reference!, hidden.Reference!) } },
            },
        };
        document.Save(testPdf.FilePath);
        return testPdf;
    }

    static bool IsDrawn(byte[] pdfBytes, int pageIndex)
    {
        var (pixels, _, _) = new PdfRenderer(pdfBytes).Render(pageIndex, 1);
        return Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[i * 4 + 3] > 128 && pixels[i * 4] < 128);
    }

    static readonly (string, bool)[] BothLayers = [("Shown", true), ("Hidden", false)];

    static IEnumerable<(string, bool)> LayersOf(byte[] pdfBytes) => MarkupFile.Load(pdfBytes).Layers.Select(layer => (layer.Name, layer.Visible));

    [Fact]
    public void Combined_files_keep_their_layers_and_share_those_with_one_name()
    {
        using var first = CreateWithHiddenLayer();
        using var second = CreateWithHiddenLayer();
        using var combined = new TestPdf();
        File.Delete(combined.FilePath);
        Assert.False(IsDrawn(File.ReadAllBytes(first.FilePath), 0));

        PdfCombiner.Combine([first.FilePath, second.FilePath], combined.FilePath);

        var bytes = File.ReadAllBytes(combined.FilePath);
        Assert.Equal(BothLayers, LayersOf(bytes));
        Assert.False(IsDrawn(bytes, 0));
        Assert.False(IsDrawn(bytes, 1));
        Assert.DoesNotContain("PocketPDFLayer", Encoding.Latin1.GetString(bytes));

        // One tick shows it on both sheets.
        var loaded = MarkupFile.Load(bytes);
        loaded.Layers[1] = loaded.Layers[1] with { Visible = true };
        var shown = MarkupFile.SaveToBytes(loaded);
        Assert.True(IsDrawn(shown, 0) && IsDrawn(shown, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pages_from_another_file_bring_their_layers(bool replace)
    {
        using var other = CreateWithHiddenLayer();
        var loaded = MarkupFile.Load(BlankPdf.Create(100, 100));
        loaded.Layers.Add(new PdfLayer("Own", Visible: false));
        var bytes = MarkupFile.SaveToBytes(loaded);

        var changed = replace ? PageEditor.Replace(bytes, [0], other.FilePath) : PageEditor.InsertFrom(bytes, 1, other.FilePath);

        Assert.Equal([("Own", false), .. BothLayers], LayersOf(changed));
        Assert.False(IsDrawn(changed, replace ? 0 : 1));
    }

    // ---- CAD ----------------------------------------------------------------------------------

    [Fact]
    public void Saved_cad_can_be_left_out_of_the_page_image_right_after_opening()
    {
        var loaded = MarkupFile.Load(WithMarkups(BlankPdf.Create(100, 100), new CadLineMarkup { Points = [new(20, 20), new(200, 200)], LineWidth = 6, Color = "#000000" }));
        Assert.True(IsDrawn(loaded.OriginalBytes, 0));
        Assert.False(IsDrawn(MarkupFile.RenderBytes(loaded, MarkupFile.AnnotationsToHide(loaded)), 0));
    }

    [Fact]
    public void Trimming_and_joining_keep_the_line_style_and_layer()
    {
        CadLineMarkup GridLine(params PdfPoint[] points) =>
            new() { Points = [.. points], Style = AreaLineStyle.DashDot, DashMmPerPoint = 35, Layer = "Grids", Subject = "Grid", Color = "#FF0000", LineWidth = 2, Author = "Someone" };
        var line = GridLine(new(0, 0), new(100, 0));
        var cutter = new CadLineMarkup { Points = [new(50, -10), new(50, 10)] };

        var rest = Assert.IsType<CadLineMarkup>(Assert.Single(CadGeometry.Trim(line, [cutter], new PdfPoint(80, 0))!));
        var joined = CadGeometry.Join([line, GridLine(new(100, 0), new(100, 50))], 1)!;

        foreach (var kept in new[] { rest, joined })
            Assert.Equal((AreaLineStyle.DashDot, 35.0, "Grids", "Grid", "#FF0000", 2.0), (kept.Style, kept.DashMmPerPoint!.Value, kept.Layer!, kept.Subject!, kept.Color, kept.LineWidth));
        Assert.Equal("Someone", rest.Author);
        Assert.Equal([new(0, 0), new(100, 0)], line.Points); // the line itself is not touched
    }

    [Fact]
    public void Trimming_a_circle_keeps_its_layer()
    {
        var circle = new CadCircleMarkup { Center = new(0, 0), Radius = 50, Layer = "Steel" };
        var cutter = new CadLineMarkup { Points = [new(-100, 0), new(100, 0)] };
        Assert.Equal("Steel", Assert.Single(CadGeometry.Trim(circle, [cutter], new PdfPoint(0, 50))!).Layer);
    }

    // ---- Colours ------------------------------------------------------------------------------

    [Theory]
    [InlineData("#000000", 0.0)]
    [InlineData("#FF0000", 1.0, 0.0, 0.0)]
    [InlineData("#FF0000", 0.0, 1.0, 1.0, 0.0)]
    [InlineData("#000000")] // none: the default
    public void Line_colours_are_read_in_grey_rgb_and_cmyk(string expected, params double[] color)
    {
        var bytes = Changed(TextPdf(), document => AddAnnotation(document, "/Line", TestPdf.Box(0, 0, 110, 110), ("/L", Numbers(document, 10, 10, 100, 100)), ("/C", Numbers(document, color))));
        Assert.Equal(expected, Assert.Single(MarkupFile.Load(bytes).MarkupsByPage[0]).Color);
    }

    [Theory]
    [InlineData("/Helv 12 Tf 0 g", "#000000")]
    [InlineData("0 g /Helv 12 Tf", "#000000")]
    [InlineData("0 0 1 rg /Helv 12 Tf", "#0000FF")]
    [InlineData("0 0 0 1 k /Helv 12 Tf", "#000000")]
    public void Text_colours_are_read_in_grey_rgb_and_cmyk(string appearance, string expected)
    {
        var bytes = Changed(TextPdf(), document => AddAnnotation(document, "/FreeText", TestPdf.Box(200, 200, 300, 230),
            ("/Contents", new PdfString("Note")), ("/DA", new PdfString(appearance)), ("/C", Numbers(document, 1, 1, 0))));
        var note = Assert.IsType<TextMarkup>(Assert.Single(MarkupFile.Load(bytes).MarkupsByPage[0]));
        Assert.Equal((expected, "#FFFF00"), (note.Color, note.FillColor));
    }
}
