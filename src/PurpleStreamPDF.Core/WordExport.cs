using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Export ▸ Word document: a report PDF as an editable Word file. <see cref="ReportLayout"/> rebuilds paragraphs,
/// headings, simple tables and pictures from the pages; this writes them with Word's own heading styles, so the
/// navigation pane and a table of contents work on the result.
/// </summary>
public static class WordExport
{
    /// <summary>A page longer than A3 on its long side: a drawing sheet, not a report page.</summary>
    const double LargestReportPage = 1200;

    const long EmusPerPoint = 12700;
    const int TwipsPerPoint = 20;

    /// <summary>Whether any page is bigger than A3, so the file is probably a drawing, which doesn't turn into a Word file well.</summary>
    public static bool LooksLikeDrawing(PdfRenderer pdf) =>
        Enumerable.Range(0, pdf.PageCount).Any(index => pdf.PageSize(index) is var (width, height) && Math.Max(width, height) > LargestReportPage);

    /// <summary>Reads every page and rebuilds the report. <paramref name="progress"/> gets the number of pages read so far.</summary>
    public static ReportDocument Read(PdfRenderer pdf, IProgress<int>? progress = null, CancellationToken cancellation = default)
    {
        var pages = new List<ReportPage>(pdf.PageCount);
        for (int index = 0; index < pdf.PageCount; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            pages.Add(pdf.ReadReportPage(index));
            progress?.Report(index + 1);
        }
        return ReportLayout.Build(pages);
    }

    /// <summary>Writes the Word file next to the target and swaps it in at the end, so a failed export never damages an existing file.</summary>
    public static void Save(ReportDocument report, string filePath)
    {
        string temporaryPath = filePath + ".saving";
        try
        {
            File.WriteAllBytes(temporaryPath, ToDocx(report));
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public static byte[] ToDocx(ReportDocument report)
    {
        using var stream = new MemoryStream();
        using (var word = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = word.AddMainDocumentPart();
            main.AddNewPart<StyleDefinitionsPart>().Styles = Styles(report);
            var body = new Body();
            int pictureId = 1;
            double textWidth = report.PageWidth - report.Margins.Left - report.Margins.Right;
            foreach (var block in report.Blocks)
            {
                body.Append(block switch
                {
                    ReportParagraph paragraph => Paragraph(paragraph, report),
                    ReportTable table => Table(table, report),
                    ReportPicture picture => Picture(main, picture.Image, pictureId++, textWidth),
                    _ => throw new NotSupportedException(block.GetType().Name),
                });
            }
            body.Append(Section(report));
            main.Document = new Document(body);
        }
        return stream.ToArray();
    }

    // ---- Font names ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The font family a PDF font name stands for, as Word names it: "ABCDEF+TimesNewRomanPS-BoldMT" is "Times New Roman",
    /// "Calibri,Bold" is "Calibri".
    /// </summary>
    public static string FontFamily(string pdfFontName)
    {
        string name = pdfFontName;
        int plus = name.IndexOf('+');
        if (plus == 6) name = name[(plus + 1)..]; // a subset prefix
        int cut = name.IndexOfAny([',', '-']);
        if (cut > 0) name = name[..cut];
        foreach (var suffix in new[] { "PSMT", "MT", "PS" })
            if (name.Length > suffix.Length + 2 && name.EndsWith(suffix, StringComparison.Ordinal)) { name = name[..^suffix.Length]; break; }
        var spaced = new System.Text.StringBuilder(name.Length + 4);
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1])) spaced.Append(' ');
            spaced.Append(name[i]);
        }
        return spaced.ToString().Trim();
    }

    /// <summary>Whether the style part of a PDF font name ("Arial-BoldMT", "Calibri,Bold") says bold.</summary>
    public static bool NameSaysBold(string pdfFontName)
    {
        int cut = pdfFontName.IndexOfAny([',', '-']);
        string style = cut > 0 ? pdfFontName[cut..] : pdfFontName;
        return new[] { "Bold", "Black", "Heavy", "Semibold", "Demi" }.Any(word => style.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    // ---- Styles -------------------------------------------------------------------------------------------------

    static string HalfPoints(double points) => ((int)Math.Round(points * 2)).ToString();

    static Styles Styles(ReportDocument report)
    {
        var fonts = report.BodyFont.Length > 0
            ? new RunFonts { Ascii = report.BodyFont, HighAnsi = report.BodyFont, ComplexScript = report.BodyFont, EastAsia = report.BodyFont }
            : new RunFonts();
        var styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(new RunPropertiesBaseStyle(fonts,
                    new FontSize { Val = HalfPoints(report.BodyFontSize) }, new FontSizeComplexScript { Val = HalfPoints(report.BodyFontSize) })),
                new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                    new SpacingBetweenLines { After = "120", Line = "264", LineRule = LineSpacingRuleValues.Auto }))),
            new Style(new StyleName { Val = "Normal" }, new PrimaryStyle()) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });

        for (int level = 1; level <= report.HeadingLevelCount; level++)
        {
            styles.Append(new Style(
                new StyleName { Val = $"heading {level}" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new PrimaryStyle(),
                new StyleParagraphProperties(
                    new KeepNext(),
                    new SpacingBetweenLines { Before = level == 1 ? "360" : "240", After = "120" },
                    new OutlineLevel { Val = level - 1 }),
                new StyleRunProperties(new Bold(), new FontSize { Val = HalfPoints(report.HeadingSize(level)) }, new FontSizeComplexScript { Val = HalfPoints(report.HeadingSize(level)) }))
            { Type = StyleValues.Paragraph, StyleId = $"Heading{level}" });
        }

        static T Border<T>() where T : BorderType, new() => new() { Val = BorderValues.Single, Size = 4, Space = 0, Color = "auto" };
        styles.Append(new Style(
            new StyleName { Val = "Table Grid" },
            new StyleTableProperties(
                new TableBorders(Border<TopBorder>(), Border<LeftBorder>(), Border<BottomBorder>(), Border<RightBorder>(),
                    Border<InsideHorizontalBorder>(), Border<InsideVerticalBorder>()),
                new TableCellMarginDefault(
                    new TopMargin { Width = "29", Type = TableWidthUnitValues.Dxa }, new TableCellLeftMargin { Width = 86, Type = TableWidthValues.Dxa },
                    new BottomMargin { Width = "29", Type = TableWidthUnitValues.Dxa }, new TableCellRightMargin { Width = 86, Type = TableWidthValues.Dxa })))
        { Type = StyleValues.Table, StyleId = "TableGrid" });
        return styles;
    }

    // ---- Paragraphs and tables ----------------------------------------------------------------------------------

    static Paragraph Paragraph(ReportParagraph paragraph, ReportDocument report)
    {
        var result = new Paragraph();
        var properties = new ParagraphProperties();
        if (paragraph.HeadingLevel > 0) properties.Append(new ParagraphStyleId { Val = $"Heading{paragraph.HeadingLevel}" });
        if (paragraph.Centred) properties.Append(new Justification { Val = JustificationValues.Center });
        if (properties.HasChildren) result.Append(properties);
        AppendRuns(result, paragraph.Runs, report, styleBold: paragraph.HeadingLevel > 0, styleSize: report.HeadingSize(paragraph.HeadingLevel));
        return result;
    }

    static void AppendRuns(Paragraph paragraph, IEnumerable<TextRun> runs, ReportDocument report, bool styleBold, double styleSize)
    {
        foreach (var run in runs)
        {
            var properties = new RunProperties();
            if (run.Font.Length > 0 && run.Font != report.BodyFont)
                properties.Append(new RunFonts { Ascii = run.Font, HighAnsi = run.Font, ComplexScript = run.Font });
            if (run.Bold != styleBold) properties.Append(new Bold { Val = OnOffValue.FromBoolean(run.Bold) });
            if (run.Italic) properties.Append(new Italic());
            if (!IsNearlyBlack(run.Colour)) properties.Append(new Color { Val = run.Colour.ToString("X6") });
            if (Math.Abs(run.FontSize - styleSize) >= 0.5) properties.Append(new FontSize { Val = HalfPoints(run.FontSize) });

            var wordRun = new Run();
            if (properties.HasChildren) wordRun.Append(properties);
            var parts = run.Text.Split('\t');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) wordRun.Append(new TabChar());
                if (parts[i].Length > 0) wordRun.Append(new Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
            }
            paragraph.Append(wordRun);
        }
    }

    static bool IsNearlyBlack(uint colour) => ((colour >> 16) & 0xFF) < 40 && ((colour >> 8) & 0xFF) < 40 && (colour & 0xFF) < 40;

    static Table Table(ReportTable table, ReportDocument report)
    {
        int columns = table.ColumnCount;
        var result = new Table(
            new TableProperties(new TableStyle { Val = "TableGrid" }, new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }),
            new TableGrid(Enumerable.Range(0, columns).Select(_ => new GridColumn())));
        foreach (var row in table.Rows)
        {
            var tableRow = new TableRow();
            for (int column = 0; column < columns; column++)
            {
                var paragraph = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "0" }));
                if (column < row.Count) AppendRuns(paragraph, row[column], report, styleBold: false, styleSize: report.BodyFontSize);
                tableRow.Append(new TableCell(paragraph)); // a cell must hold a paragraph, even when empty
            }
            result.Append(tableRow);
        }
        return result;
    }

    // ---- Pictures -----------------------------------------------------------------------------------------------

    /// <summary>A paragraph holding the picture at its size on the page, made smaller to fit between the margins.</summary>
    static Paragraph Picture(MainDocumentPart main, ReportImage image, int id, double textWidth)
    {
        var imagePart = main.AddImagePart(ImagePartType.Png);
        using (var png = new MemoryStream(image.Png)) imagePart.FeedData(png);
        string relationshipId = main.GetIdOfPart(imagePart);

        double width = image.Box.Width, height = image.Box.Height;
        if (width > textWidth && textWidth > 0) (width, height) = (textWidth, height * textWidth / width);
        long cx = (long)(width * EmusPerPoint), cy = (long)(height * EmusPerPoint);
        string name = $"Picture {id}";

        var inline = new DW.Inline(
            new DW.Extent { Cx = cx, Cy = cy },
            new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DW.DocProperties { Id = (uint)id, Name = name },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            new A.Graphic(new A.GraphicData(
                new PIC.Picture(
                    new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = 0, Name = $"{name}.png" }, new PIC.NonVisualPictureDrawingProperties()),
                    new PIC.BlipFill(new A.Blip { Embed = relationshipId }, new A.Stretch(new A.FillRectangle())),
                    new PIC.ShapeProperties(
                        new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                        new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
            { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
        { DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0 };
        return new Paragraph(new Run(new Drawing(inline)));
    }

    // ---- Page setup ---------------------------------------------------------------------------------------------

    static SectionProperties Section(ReportDocument report)
    {
        var margins = report.Margins;
        return new SectionProperties(
            new PageSize
            {
                Width = (uint)Math.Round(report.PageWidth * TwipsPerPoint),
                Height = (uint)Math.Round(report.PageHeight * TwipsPerPoint),
                Orient = report.PageWidth > report.PageHeight ? PageOrientationValues.Landscape : PageOrientationValues.Portrait,
            },
            new PageMargin
            {
                Left = (uint)(margins.Left * TwipsPerPoint), Right = (uint)(margins.Right * TwipsPerPoint),
                Top = (int)(margins.Top * TwipsPerPoint), Bottom = (int)(margins.Bottom * TwipsPerPoint),
                Header = 720, Footer = 720, Gutter = 0,
            });
    }
}
