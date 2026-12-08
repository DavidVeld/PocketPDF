namespace PurpleStreamPDF.Core.Tests;

public class FillOpacityAndMatchTests
{
    [Fact]
    public void A_see_through_fill_saves_reads_back_and_shows_the_paper_through()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> markups =
        [
            new CadHatchMarkup { Boundary = [new(20, 20), new(80, 20), new(80, 80), new(20, 80)], Pattern = HatchPattern.Solid, Color = "#000000", FillOpacity = 0.5 },
            new RectangleMarkup { Corner1 = new(120, 20), Corner2 = new(180, 80), FillColor = "#000000", FillOpacity = 0.5 },
            new CadCircleMarkup { Center = new(100, 50), Radius = 5, FillColor = "#000000" }, // solid: no opacity kept
        ];
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [1] = markups }, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath).MarkupsByPage[1];
        Assert.Equal([0.5, 0.5, 1], reloaded.Select(markup => markup is CadHatchMarkup hatch ? hatch.FillOpacity : ((IFillable)markup).FillOpacity));

        // On the 200 x 100 page, black at half opacity comes out mid grey, over white paper or none.
        var (pixels, width, _) = new PdfRenderer(File.ReadAllBytes(saved.FilePath)).Render(1, scale: 1);
        double Grey(int x, int y)
        {
            int i = (y * width + x) * 4;
            double alpha = pixels[i + 3] / 255.0;
            return pixels[i] * alpha + 255 * (1 - alpha);
        }
        Assert.InRange(Grey(50, 50), 100, 160); // the hatch
        Assert.InRange(Grey(150, 50), 100, 160); // the rectangle's fill
        Assert.True(Grey(100, 50) < 40); // the solid circle
    }

    [Fact]
    public void A_hatched_shape_keeps_its_pattern_scale()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        var outline = new CadLineMarkup
        {
            Points = [new(20, 20), new(180, 20), new(180, 80), new(20, 80)], Closed = true,
            FillColor = "#000000", FillPattern = HatchPattern.Ansi31, FillScale = 2,
        };
        Assert.True(((IFillable)outline).FillStrokes(outline.Points).Count < ((IFillable)new CadLineMarkup { FillPattern = HatchPattern.Ansi31 }).FillStrokes(outline.Points).Count);
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [1] = [outline] }, saved.FilePath);
        Assert.Equal(2, ((IFillable)MarkupFile.Load(saved.FilePath).MarkupsByPage[1].Single()).FillScale);
    }

    [Fact]
    public void Match_properties_copies_line_to_line_and_fill_to_fill()
    {
        var line = new LineMarkup { Color = "#1E88E5", LineWidth = 2, Style = AreaLineStyle.Dashed };
        var box = new RectangleMarkup { Color = "#000000", LineWidth = 1, FillColor = "#FFFF00", FillOpacity = 0.5, FillPattern = HatchPattern.Crosshatch };
        Assert.True(StyleMatch.Apply(line, box));
        Assert.Equal(("#1E88E5", 2.0), (box.Color, box.LineWidth));
        Assert.Equal("#FFFF00", box.FillColor); // a line has no fill to give: the box keeps its own
        Assert.False(StyleMatch.Apply(line, box)); // nothing left to change

        var outline = new CadLineMarkup { Points = [new(0, 0), new(10, 0), new(10, 10)], Closed = true };
        Assert.True(StyleMatch.Apply(box, outline));
        Assert.Equal(("#FFFF00", HatchPattern.Crosshatch, 0.5), (outline.FillColor, outline.FillPattern, outline.FillOpacity));
        Assert.True(StyleMatch.Apply(line, outline));
        Assert.Equal(AreaLineStyle.Dashed, outline.Style);

        var hatch = new CadHatchMarkup { Color = "#43A047", Pattern = HatchPattern.Lines };
        Assert.True(StyleMatch.Apply(box, hatch)); // fill to hatch: the hatch takes the fill's colour, type and opacity
        Assert.Equal(("#FFFF00", HatchPattern.Crosshatch, 0.5), (hatch.Color, hatch.Pattern, hatch.FillOpacity));

        var revisionCloud = new CloudMarkup { Style = AreaLineStyle.Cloud };
        StyleMatch.Apply(revisionCloud, outline);
        Assert.Equal(AreaLineStyle.Dashed, outline.Style); // a CAD line can't take a cloud's bumps
    }

    [Fact]
    public void Match_properties_copies_text_to_text_and_leaves_masks_and_sheets_alone()
    {
        var heading = new TextMarkup { Text = "A", FontSize = 20, Font = "Arial Black", Align = TextAlign.Center, HasBorder = true };
        var note = new TextMarkup { Text = "B" };
        Assert.True(StyleMatch.Apply(heading, note));
        Assert.Equal((20.0, "Arial Black", TextAlign.Center, true), (note.FontSize, note.Font, note.Align, note.HasBorder));
        Assert.Equal("B", note.Text);

        var mask = new RectangleMarkup { HasOutline = false, FillColor = RectangleMarkup.MaskFill, FillPattern = HatchPattern.Solid };
        StyleMatch.Apply(new RectangleMarkup { FillColor = "#E53935", FillOpacity = 0.25 }, mask);
        Assert.Equal((RectangleMarkup.MaskFill, 1.0), (mask.FillColor, mask.FillOpacity)); // still hides what is under it
        Assert.False(StyleMatch.CanMatch(new CadDimensionMarkup()));
    }
}
