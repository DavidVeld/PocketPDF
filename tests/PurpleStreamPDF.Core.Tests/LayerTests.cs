namespace PurpleStreamPDF.Core.Tests;

public class LayerTests
{
    /// <summary>Whether page 2 shows anything dark, drawn as PurpleStreamPDF draws the file (other viewers hide annotations on layers that are off themselves).</summary>
    static bool DrawsAnything(string filePath)
    {
        var (pixels, _, _) = new PdfRenderer(MarkupFile.RenderBytes(MarkupFile.Load(filePath), new HashSet<string>())).Render(1, scale: 2);
        return Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[i * 4 + 3] > 128 && pixels[i * 4] < 128);
    }

    [Fact]
    public void Layers_are_added_hidden_moved_and_deleted_and_markups_keep_theirs()
    {
        using var source = TestPdf.Create();
        using var first = new TestPdf();
        using var second = new TestPdf();
        var loaded = MarkupFile.Load(source.FilePath);
        Assert.Empty(loaded.Layers);

        loaded.Layers.Add(new PdfLayer("Notes", Visible: false));
        loaded.Layers.Add(new PdfLayer("Steel", Visible: true));
        loaded.MarkupsByPage[1] = [new RectangleMarkup { Corner1 = new(10, 10), Corner2 = new(150, 80), FillColor = "#000000", Layer = "Notes" }];
        MarkupFile.Save(loaded, loaded.MarkupsByPage, first.FilePath);

        var reloaded = MarkupFile.Load(first.FilePath);
        Assert.Equal([("Notes", false), ("Steel", true)], reloaded.Layers.Select(layer => (layer.Name, layer.Visible)));
        Assert.False(reloaded.HasChangedLayers);
        var markup = Assert.Single(reloaded.MarkupsByPage[1]);
        Assert.Equal("Notes", markup.Layer);
        Assert.True(markup.IsUnchangedFromFile);
        Assert.False(DrawsAnything(first.FilePath)); // its layer is off

        // Steel up, Notes deleted: the markup stays, on no layer, and shows.
        reloaded.Layers.RemoveAt(0);
        markup.Layer = null;
        MarkupFile.Save(reloaded, reloaded.MarkupsByPage, second.FilePath);
        var last = MarkupFile.Load(second.FilePath);
        Assert.Equal(["Steel"], last.Layers.Select(layer => layer.Name));
        Assert.Null(Assert.Single(last.MarkupsByPage[1]).Layer);
        Assert.True(DrawsAnything(second.FilePath));
    }

    [Fact]
    public void A_hidden_layer_is_drawn_without_saving()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.Layers.Add(new PdfLayer("Notes", Visible: true));
        loaded.MarkupsByPage[1] = [new RectangleMarkup { Corner1 = new(10, 10), Corner2 = new(150, 80), FillColor = "#000000", Layer = "Notes" }];
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath);
        Assert.True(DrawsAnything(saved.FilePath));
        reloaded.Layers[0] = reloaded.Layers[0] with { Visible = false };
        var (pixels, _, _) = new PdfRenderer(MarkupFile.RenderBytes(reloaded, new HashSet<string>())).Render(1, scale: 2);
        Assert.DoesNotContain(Enumerable.Range(0, pixels.Length / 4), i => pixels[i * 4 + 3] > 128 && pixels[i * 4] < 128);
    }

    [Fact]
    public void Cad_entities_stay_on_the_cad_layer_without_saying_so()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        MarkupFile.Save(MarkupFile.Load(source.FilePath),
            new Dictionary<int, List<Markup>> { [1] = [new CadCircleMarkup { Center = new(50, 50), Radius = 10 }] }, saved.FilePath);
        var reloaded = MarkupFile.Load(saved.FilePath);
        Assert.Equal("CAD", Assert.Single(reloaded.Layers).Name);
        var circle = Assert.Single(reloaded.MarkupsByPage[1]);
        Assert.Null(circle.Layer);
        Assert.Equal("CAD", PdfLayers.LayerOf(circle));
    }

    [Fact]
    public void The_drawing_on_a_layer_that_is_off_is_not_drawn()
    {
        using var file = new TestPdf();
        using (var document = new PdfSharp.Pdf.PdfDocument())
        {
            var page = document.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(200);
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(100);
            var group = new PdfSharp.Pdf.PdfDictionary(document) { Elements = { ["/Type"] = new PdfSharp.Pdf.PdfName("/OCG"), ["/Name"] = new PdfSharp.Pdf.PdfString("Walls") } };
            document.Internals.AddObject(group);
            document.Internals.Catalog.Elements["/OCProperties"] = new PdfSharp.Pdf.PdfDictionary(document)
            {
                Elements = { ["/OCGs"] = new PdfSharp.Pdf.PdfArray(document, group.Reference!), ["/D"] = new PdfSharp.Pdf.PdfDictionary(document) },
            };
            var resources = new PdfSharp.Pdf.PdfDictionary(document);
            resources.Elements["/Properties"] = new PdfSharp.Pdf.PdfDictionary(document) { Elements = { ["/L1"] = group.Reference! } };
            page.Elements["/Resources"] = resources;
            var content = new PdfSharp.Pdf.PdfDictionary(document);
            content.CreateStream(System.Text.Encoding.ASCII.GetBytes("/OC /L1 BDC 0 0 0 rg 10 10 150 80 re f EMC"));
            document.Internals.AddObject(content);
            page.Elements["/Contents"] = content.Reference!;
            document.Save(file.FilePath);
        }
        var loaded = MarkupFile.Load(file.FilePath);
        Assert.Equal("Walls", Assert.Single(loaded.Layers).Name);

        bool Dark(byte[] bytes)
        {
            var (pixels, _, _) = new PdfRenderer(bytes).Render(0, scale: 1);
            return Enumerable.Range(0, pixels.Length / 4).Any(i => pixels[i * 4 + 3] > 128 && pixels[i * 4] < 128);
        }
        Assert.True(Dark(MarkupFile.RenderBytes(loaded, new HashSet<string>())));
        loaded.Layers[0] = loaded.Layers[0] with { Visible = false };
        Assert.False(Dark(MarkupFile.RenderBytes(loaded, new HashSet<string>())));
    }

    [Fact]
    public void New_CAD_lines_go_on_the_active_layer_unless_the_drawing_has_only_one()
    {
        PdfLayer fromFile(string name, bool visible = true) => new(name, visible, FileObject: 7);
        // None picked, or the CAD layer picked: the CAD layer.
        Assert.Null(PdfLayers.ForNewCad([fromFile("Steel"), fromFile("Walls")], -1));
        Assert.Null(PdfLayers.ForNewCad([fromFile("Steel"), fromFile(PdfLayers.CadLayerName)], 1));
        // The drawing's own layers: the active one, when it has more than one.
        Assert.Equal("Walls", PdfLayers.ForNewCad([fromFile("Steel"), fromFile("Walls")], 1));
        // Only one layer of its own (the CAD layer not counted): the CAD layer.
        Assert.Null(PdfLayers.ForNewCad([fromFile("0")], 0));
        Assert.Null(PdfLayers.ForNewCad([fromFile("0"), fromFile(PdfLayers.CadLayerName)], 0));
        // A layer the user made always wins, even as the only one.
        Assert.Equal("Mine", PdfLayers.ForNewCad([new PdfLayer("Mine", Visible: true)], 0));
        Assert.Equal("Mine", PdfLayers.ForNewCad([fromFile("0"), new PdfLayer("Mine", Visible: true)], 1));
        // A layer that is off: the CAD layer, so the new line shows.
        Assert.Null(PdfLayers.ForNewCad([fromFile("Steel"), fromFile("Walls", visible: false)], 1));
    }

    [Fact]
    public void A_CAD_line_on_another_layer_reads_back_on_it()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.Layers.Add(new PdfLayer("Steel", Visible: true));
        loaded.MarkupsByPage[1] = [new CadLineMarkup { Points = [new(10, 10), new(150, 80)], Layer = "Steel" }];
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath);
        Assert.Equal("Steel", Assert.Single(reloaded.MarkupsByPage[1]).Layer);
        Assert.DoesNotContain(reloaded.Layers, layer => layer.Name == PdfLayers.CadLayerName);
    }
}
