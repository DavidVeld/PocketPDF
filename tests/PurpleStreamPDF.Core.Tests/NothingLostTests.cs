using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

/// <summary>Things that saving, replacing pages or accepting a comparison used to drop without a word.</summary>
public class NothingLostTests
{
    static byte[] Changed(byte[] pdfBytes, Action<PdfDocument> change)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Modify);
        change(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    static PdfDictionary Add(PdfDocument document, PdfDictionary dictionary)
    {
        document.Internals.AddObject(dictionary);
        return dictionary;
    }

    [Fact]
    public void Replacing_a_page_keeps_the_bookmark_named_destination_and_link_to_it()
    {
        using var source = TestPdf.Create();
        using var revision = TestPdf.Create();
        var bytes = Changed(File.ReadAllBytes(source.FilePath), document =>
        {
            PdfArray ToSecondPage() => new(document, document.Pages[1].Reference!, new PdfName("/Fit"));
            var catalog = document.Internals.Catalog;
            var outlines = Add(document, new PdfDictionary(document));
            var bookmark = Add(document, new PdfDictionary(document) { Elements = { ["/Title"] = new PdfString("Section"), ["/Parent"] = outlines.Reference!, ["/Dest"] = ToSecondPage() } });
            outlines.Elements["/First"] = outlines.Elements["/Last"] = bookmark.Reference!;
            outlines.Elements["/Count"] = new PdfInteger(1);
            catalog.Elements["/Outlines"] = outlines.Reference!;
            catalog.Elements["/Dests"] = new PdfDictionary(document) { Elements = { ["/Section"] = ToSecondPage() } };
            var link = Add(document, new PdfDictionary(document)
            {
                Elements =
                {
                    ["/Type"] = new PdfName("/Annot"), ["/Subtype"] = new PdfName("/Link"), ["/Rect"] = TestPdf.Box(0, 0, 10, 10),
                    ["/A"] = new PdfDictionary(document) { Elements = { ["/S"] = new PdfName("/GoTo"), ["/D"] = ToSecondPage() } },
                },
            });
            document.Pages[0].Elements["/Annots"] = new PdfArray(document, link.Reference!);
        });

        using var replaced = PdfReader.Open(new MemoryStream(PageEditor.Replace(bytes, [1], revision.FilePath)), PdfDocumentOpenMode.Import);

        int newPage = replaced.Pages[1].Reference!.ObjectNumber;
        int PageOf(PdfDictionary holder, string key) => ((PdfReference)((PdfArray)holder.Elements.GetObject(key)!).Elements[0]).ObjectNumber;
        static PdfDictionary Child(PdfDictionary holder, string key) => (PdfDictionary)holder.Elements.GetObject(key)!;
        var root = replaced.Internals.Catalog;
        Assert.Equal(newPage, PageOf(Child(Child(root, "/Outlines"), "/First"), "/Dest"));
        Assert.Equal(newPage, PageOf(Child(root, "/Dests"), "/Section"));
        var savedLink = (PdfDictionary)((PdfReference)Assert.Single(((PdfArray)replaced.Pages[0].Elements.GetObject("/Annots")!).Elements)).Value;
        Assert.Equal(newPage, PageOf(Child(savedLink, "/A"), "/D"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a field still to be signed
    public void A_signed_file_is_known_as_such(bool isSigned)
    {
        using var source = TestPdf.Create();
        Assert.False(MarkupFile.Load(source.FilePath).IsSigned);
        var bytes = Changed(File.ReadAllBytes(source.FilePath), document =>
        {
            // The type and the signature sit on the field, its box is a child of it.
            var field = Add(document, new PdfDictionary(document) { Elements = { ["/FT"] = new PdfName("/Sig"), ["/T"] = new PdfString("Signature") } });
            if (isSigned) field.Elements["/V"] = Add(document, new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/Sig") } }).Reference!;
            var group = Add(document, new PdfDictionary(document) { Elements = { ["/T"] = new PdfString("Group"), ["/Kids"] = new PdfArray(document, field.Reference!) } });
            document.Internals.Catalog.Elements["/AcroForm"] = new PdfDictionary(document) { Elements = { ["/Fields"] = new PdfArray(document, group.Reference!) } };
        });
        Assert.Equal(isSigned, MarkupFile.Load(bytes).IsSigned);
    }

    [Fact]
    public void Saving_again_keeps_a_markups_id_and_time_until_it_is_changed()
    {
        using var source = TestPdf.CreateWithText();
        using var saved = new TestPdf();
        var drawnAt = new DateTime(2026, 11, 20, 9, 30, 0);
        var line = new LineMarkup { Start = new(20, 20), End = new(80, 40), Author = "Person A", Created = drawnAt };
        var loaded = MarkupFile.Load(source.FilePath);
        loaded.MarkupsByPage[0].Add(line);
        (string Id, DateTime? Modified, string? By) Save()
        {
            MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);
            var markup = Assert.Single(MarkupFile.Load(saved.FilePath).MarkupsByPage[0]);
            return (Assert.Single(TestPdf.AnnotationsByName(saved.FilePath, 0)).Key, markup.Modified, markup.ModifiedBy);
        }

        var first = Save();
        Assert.Equal((drawnAt, null), (first.Modified, first.By));
        Assert.Equal(first, Save());

        line.MoveBy(5, 0);
        var changed = Save();
        Assert.Equal(first.Id, changed.Id);
        Assert.True(changed.Modified > drawnAt);
        Assert.Equal(Environment.UserName, changed.By);

        loaded.MarkupsByPage[0].Add(line.CopyMapped(point => point));
        MarkupFile.Save(loaded, loaded.MarkupsByPage, saved.FilePath);
        Assert.Equal(2, TestPdf.AnnotationsByName(saved.FilePath, 0).Count); // the copy has an id of its own
    }

    [Fact]
    public void An_overlay_takes_over_the_drawings_markups_with_their_layers_times_and_scale()
    {
        using var source = TestPdf.CreateWithText();
        using var blank = TestPdf.CreateWithText();
        var drawing = MarkupFile.Load(source.FilePath);
        drawing.Layers.AddRange([new("Drawing", true, FileObject: 5), new("Checks", false, FileObject: 6), new("Mine", true)]);
        var drawnAt = new DateTime(2026, 11, 20, 9, 30, 0);
        drawing.MarkupsByPage[0].Add(new LineMarkup { Start = new(20, 20), End = new(80, 40), Layer = "Checks", Created = drawnAt });
        drawing.MmPerPointByPage[0] = 2;
        MarkupFile.SaveToBytes(drawing); // stamps the line

        var overlay = MarkupFile.Load(blank.FilePath);
        OverlayExport.CarryOver(drawing, overlay);
        var reopened = MarkupFile.Load(MarkupFile.SaveToBytes(overlay));

        Assert.Equal([("Checks", false), ("Mine", true)], reopened.Layers.Select(layer => (layer.Name, layer.Visible)));
        var line = Assert.Single(reopened.MarkupsByPage[0]);
        Assert.Equal(("Checks", (DateTime?)drawnAt), (line.Layer, line.Modified));
        Assert.Equal(2, reopened.MmPerPointByPage[0], 6);
    }
}
