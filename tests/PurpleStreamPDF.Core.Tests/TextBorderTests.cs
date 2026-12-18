using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF.Core.Tests;

public class TextBorderTests
{
    [Fact]
    public void Picking_a_line_style_gives_a_text_box_that_border_and_none_takes_it_off()
    {
        var text = new TextMarkup { Text = "Note" };
        Assert.Equal(AreaLineStyle.None, text.Outline); // no border to start with

        Assert.True(text.SetOutline(AreaLineStyle.Dashed));
        Assert.True(text.HasBorder);
        Assert.Equal(AreaLineStyle.Dashed, text.Outline);
        Assert.False(text.SetOutline(AreaLineStyle.Dashed)); // already so

        Assert.True(text.SetOutline(AreaLineStyle.None));
        Assert.False(text.HasBorder);
        Assert.True(text.SetOutline(AreaLineStyle.Solid));
        Assert.Equal(AreaLineStyle.Solid, text.Outline);
    }

    [Theory]
    [InlineData(AreaLineStyle.Solid)]
    [InlineData(AreaLineStyle.Dashed)]
    [InlineData(AreaLineStyle.DashDot)]
    [InlineData(AreaLineStyle.Cloud)]
    [InlineData(AreaLineStyle.None)]
    public void A_text_box_keeps_its_border_style_when_saved(AreaLineStyle style)
    {
        var reloaded = SaveAndReload(Boxed(style), out _);
        Assert.Equal(style, reloaded.Outline);
    }

    [Fact]
    public void A_turned_text_box_keeps_its_dashed_border()
    {
        var text = Boxed(AreaLineStyle.DashDot);
        text.Rotation = 30;
        Assert.Equal(AreaLineStyle.DashDot, SaveAndReload(text, out _).Outline);
    }

    [Fact]
    public void The_saved_appearance_draws_the_border_in_its_style()
    {
        SaveAndReload(Boxed(AreaLineStyle.Solid), out var solid);
        SaveAndReload(Boxed(AreaLineStyle.Dashed), out var dashed);
        SaveAndReload(Boxed(AreaLineStyle.Cloud), out var cloud);
        SaveAndReload(Boxed(AreaLineStyle.None), out var none);

        Assert.Contains(" re S", solid);
        Assert.Matches(@"\[[\d. ]+\] [\d.]+ d", dashed); // a dash pattern
        Assert.DoesNotContain(" re S", dashed);
        Assert.Contains(" c", cloud); // the cloud's bumps
        Assert.DoesNotContain(" re S", none);
        Assert.Contains("0 0.5333 0.898 RG 1.5 w", dashed); // in the text's colour and weight
    }

    [Fact]
    public void Match_properties_copies_the_border_style()
    {
        var source = Boxed(AreaLineStyle.Cloud);
        var target = new TextMarkup { Text = "Other" };
        Assert.True(StyleMatch.Apply(source, target));
        Assert.Equal(AreaLineStyle.Cloud, target.Outline);
    }

    static TextMarkup Boxed(AreaLineStyle style)
    {
        var text = new TextMarkup { TextPosition = new(100, 500), Text = "Boxed note", FontSize = 12, LineWidth = 1.5, Color = "#0088E5" };
        text.SetOutline(style);
        return text;
    }

    static TextMarkup SaveAndReload(TextMarkup text, out string appearance)
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [1] = [text] }, saved.FilePath);
        appearance = AppearanceOf(saved.FilePath, 1);
        return Assert.IsType<TextMarkup>(MarkupFile.Load(saved.FilePath).MarkupsByPage[1].Last());
    }

    static string AppearanceOf(string filePath, int pageIndex)
    {
        using var document = PdfReader.Open(filePath, PdfDocumentOpenMode.Import);
        var annotations = (PdfArray)document.Pages[pageIndex].Elements.GetObject("/Annots")!;
        var annotation = annotations.Elements.Select(item => (item as PdfSharp.Pdf.Advanced.PdfReference)?.Value as PdfDictionary ?? (PdfDictionary)item)
            .Single(annotation => annotation.Elements.GetName("/Subtype") == "/FreeText");
        var form = (PdfDictionary)((PdfDictionary)annotation.Elements.GetObject("/AP")!).Elements.GetObject("/N")!;
        return System.Text.Encoding.Latin1.GetString(form.Stream.UnfilteredValue);
    }
}
