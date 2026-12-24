using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

/// <summary>What is on a layer that is off stays out of prints, pictures, flattened copies and placed sheets, and layers of one name stay apart.</summary>
public class HiddenLayerTests
{
    static byte[] Saved(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    /// <summary>A 200 pt square page with a black square on the first of the layers.</summary>
    static byte[] Layered(params (string Name, bool On)[] layers)
    {
        using var document = new PdfDocument();
        var groups = layers.Select(PdfItem (layer) =>
        {
            var group = new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/OCG"), ["/Name"] = new PdfString(layer.Name) } };
            document.Internals.AddObject(group);
            return group.Reference!;
        }).ToArray();
        var page = document.AddPage();
        page.Elements["/MediaBox"] = TestPdf.Box(0, 0, 200, 200);
        var content = new PdfDictionary(document);
        content.CreateStream(Encoding.ASCII.GetBytes("/OC /L0 BDC 0 g 50 50 100 100 re f EMC"));
        document.Internals.AddObject(content);
        page.Elements["/Contents"] = content.Reference!;
        page.Resources.Elements["/Properties"] = new PdfDictionary(document) { Elements = { ["/L0"] = groups[0] } };
        document.Internals.Catalog.Elements["/OCProperties"] = new PdfDictionary(document)
        {
            Elements =
            {
                ["/OCGs"] = new PdfArray(document, groups),
                ["/D"] = new PdfDictionary(document) { Elements = { ["/OFF"] = new PdfArray(document, groups.Where((_, i) => !layers[i].On).ToArray()) } },
            },
        };
        return Saved(document);
    }

    static int DarkPixels(byte[] pdf)
    {
        var (pixels, _, _) = new PdfRenderer(pdf).Render(0, 1);
        return Enumerable.Range(0, pixels.Length / 4).Count(i => pixels[i * 4 + 3] > 128 && pixels[i * 4] + pixels[i * 4 + 1] + pixels[i * 4 + 2] < 300);
    }

    static RectangleMarkup BlackBox(string? layer) => new() { Corner1 = new(5, 5), Corner2 = new(45, 45), Color = "#000000", FillColor = "#000000", Layer = layer };

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a layer added since the file was opened
    public void Markups_on_a_layer_that_is_off_are_not_shown_but_are_saved(bool newLayer)
    {
        var loaded = MarkupFile.Load(newLayer ? Layered(("Drawing", false)) : Layered(("Drawing", false), ("Notes", true)));
        if (newLayer) loaded.Layers.Add(new PdfLayer("Notes", true));
        loaded.MarkupsByPage[0].Add(BlackBox("Notes"));
        Assert.True(DarkPixels(MarkupFile.ShownToBytes(loaded)) > 1000);

        loaded.Layers[1] = loaded.Layers[1] with { Visible = false };
        var shown = MarkupFile.ShownToBytes(loaded);
        Assert.Equal(0, DarkPixels(shown));
        Assert.Equal(0, DarkPixels(PdfRenderer.Flatten(PageEditor.Rearrange(shown, [0]))));
        Assert.Equal("Notes", Assert.Single(MarkupFile.Load(MarkupFile.SaveToBytes(loaded)).MarkupsByPage[0]).Layer);
    }

    [Theory]
    [InlineData("/AnyOn", true)]
    [InlineData("/AllOn", false)]
    [InlineData("/AnyOff", true)]
    [InlineData("/AllOff", false)]
    public void A_markup_on_a_set_of_layers_shows_by_the_rule_of_the_set(string rule, bool shows)
    {
        var loaded = MarkupFile.Load(Layered(("Off", false), ("On", true)));
        loaded.MarkupsByPage[0].Add(BlackBox(null));
        using var document = PdfReader.Open(new MemoryStream(MarkupFile.SaveToBytes(loaded)), PdfDocumentOpenMode.Modify);
        var groups = (PdfArray)((PdfDictionary)document.Internals.Catalog.Elements.GetObject("/OCProperties")!).Elements.GetObject("/OCGs")!;
        ((PdfDictionary)((PdfReference)((PdfArray)document.Pages[0].Elements.GetObject("/Annots")!).Elements[0]).Value).Elements["/OC"] = new PdfDictionary(document)
        {
            Elements = { ["/Type"] = new PdfName("/OCMD"), ["/P"] = new PdfName(rule), ["/OCGs"] = new PdfArray(document, [.. groups.Elements]) },
        };
        Assert.Equal(shows, DarkPixels(MarkupFile.ShownToBytes(MarkupFile.Load(Saved(document)))) > 0);
    }

    [Fact]
    public void A_placed_page_keeps_its_layers_off()
    {
        Assert.Equal(0, DarkPixels(PlacedSheet.FromPdfPage(Layered(("Hidden", false), ("Shown", true)), 0)));
        Assert.True(DarkPixels(PlacedSheet.FromPdfPage(Layered(("Shown", true), ("Hidden", false)), 0)) > 9000);

        var loaded = MarkupFile.Load(Layered(("Hidden", false)));
        loaded.MarkupsByPage[0].Add(BlackBox("Hidden"));
        Assert.Equal(0, DarkPixels(PlacedSheet.FromPdfPage(MarkupFile.SaveToBytes(loaded), 0)));
    }

    [Fact]
    public void Layers_that_share_a_name_get_their_own_and_keep_their_markups()
    {
        var loaded = MarkupFile.Load(Layered(("Walls", false), ("Walls", true), ("Walls (2)", true)));
        Assert.Equal(["Walls", "Walls (3)", "Walls (2)"], loaded.Layers.Select(layer => layer.Name));

        loaded.MarkupsByPage[0].Add(BlackBox("Walls (3)"));
        var saved = MarkupFile.SaveToBytes(loaded);
        Assert.True(DarkPixels(MarkupFile.ShownToBytes(loaded)) > 1000);

        var reopened = MarkupFile.Load(saved);
        Assert.Equal(loaded.Layers.Select(layer => (layer.Name, layer.Visible)), reopened.Layers.Select(layer => (layer.Name, layer.Visible)));
        Assert.Equal("Walls (3)", Assert.Single(reopened.MarkupsByPage[0]).Layer);
        Assert.True(reopened.MarkupsByPage[0][0].IsUnchangedFromFile);
    }
}
