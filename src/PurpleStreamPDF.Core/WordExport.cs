using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Export ▸ Word document: a report PDF as an editable Word file. <see cref="ReportLayout"/> rebuilds paragraphs,
/// headings, lists, tables, pictures and the header and footer from the pages; this writes them with Word's own
/// heading styles, numbering, tab stops and page fields, so the navigation pane, a table of contents and the page
/// numbers work on the result.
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

    /// <summary>Charts and sketches are drawn into the Word file at this many dots per inch.</summary>
    const double FigureDpi = 150;

    /// <summary>
    /// Reads every page and rebuilds the report. Charts and sketches drawn with lines are rendered as pictures first
    /// (<see cref="ReportLayout.FigureAreas"/>). <paramref name="progress"/> gets the number of pages read so far.
    /// </summary>
    public static ReportDocument Read(PdfRenderer pdf, IProgress<int>? progress = null, CancellationToken cancellation = default)
    {
        var pages = new List<ReportPage>(pdf.PageCount);
        for (int index = 0; index < pdf.PageCount; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var page = pdf.ReadReportPage(index);
            var figures = ReportLayout.FigureAreas(page).Select(area => RenderFigure(pdf, index, area)).OfType<ReportImage>().ToList();
            if (figures.Count > 0) page = page with { Images = [.. page.Images, .. figures] };
            pages.Add(page);
            progress?.Report(index + 1);
        }
        return ReportLayout.Build(pages);
    }

    static ReportImage? RenderFigure(PdfRenderer pdf, int pageIndex, ViewRect area)
    {
        double scale = FigureDpi / 72;
        var pixels = new PixelArea((int)(area.Left * scale), (int)(area.Top * scale), (int)Math.Ceiling(area.Width * scale), (int)Math.Ceiling(area.Height * scale));
        if (pixels.Width <= 0 || pixels.Height <= 0) return null;
        var (bgra, width, height) = pdf.Render(pageIndex, scale, includeAnnotations: false, area: pixels);
        var rgba = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            rgba[i] = bgra[i + 2];
            rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i];
            rgba[i + 3] = bgra[i + 3];
        }
        return new ReportImage(area, PngEncoder.Encode(rgba, width, height), width, height, IsFigure: true);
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
            new Writer(word, report).Write();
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

    // ---- Writing ------------------------------------------------------------------------------------------------

    static string HalfPoints(double points) => ((int)Math.Round(points * 2)).ToString();

    static string Twips(double points) => ((int)Math.Round(points * TwipsPerPoint)).ToString();

    /// <summary>Writes one report: its styles, list numbering, header and footer, then the blocks.</summary>
    sealed class Writer(WordprocessingDocument word, ReportDocument report)
    {
        readonly MainDocumentPart _main = word.AddMainDocumentPart();
        readonly List<AbstractNum> _abstractNumbers = [];
        readonly List<NumberingInstance> _numberings = [];
        readonly Dictionary<(string Format, string Pattern), int> _abstractIds = [];
        readonly Dictionary<(string Format, string Pattern), int> _currentNumbering = [];
        int _pictureId = 1;

        public void Write()
        {
            _main.AddNewPart<StyleDefinitionsPart>().Styles = Styles();
            var body = new Body();
            bool newPage = false;
            foreach (var block in report.Blocks)
            {
                if (block is ReportPageBreak)
                {
                    newPage = true;
                    continue;
                }
                if (newPage && block is ReportParagraph)
                {
                    var first = Paragraph((ReportParagraph)block, inCell: false);
                    (first.ParagraphProperties ?? first.PrependChild(new ParagraphProperties())).PageBreakBefore = new PageBreakBefore();
                    body.Append(first);
                    newPage = false;
                    continue;
                }
                if (newPage) body.Append(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                newPage = false;
                body.Append(block switch
                {
                    ReportParagraph paragraph => Paragraph(paragraph, inCell: false),
                    ReportTable table => Table(table),
                    ReportPicture picture => Picture(picture.Image),
                    _ => throw new NotSupportedException(block.GetType().Name),
                });
            }
            var section = Section();
            if (report.Header.Count > 0)
            {
                var part = _main.AddNewPart<HeaderPart>();
                part.Header = new Header(report.Header.Select(paragraph => Paragraph(paragraph, inCell: true)));
                section.PrependChild(new HeaderReference { Type = HeaderFooterValues.Default, Id = _main.GetIdOfPart(part) });
            }
            if (report.Footer.Count > 0)
            {
                var part = _main.AddNewPart<FooterPart>();
                part.Footer = new Footer(report.Footer.Select(paragraph => Paragraph(paragraph, inCell: true)));
                var after = section.GetFirstChild<HeaderReference>();
                var reference = new FooterReference { Type = HeaderFooterValues.Default, Id = _main.GetIdOfPart(part) };
                if (after != null) section.InsertAfter(reference, after);
                else section.PrependChild(reference);
            }
            body.Append(section);
            _main.Document = new Document(body);
            if (_abstractNumbers.Count > 0)
            {
                var numbering = new Numbering();
                foreach (var abstractNumber in _abstractNumbers) numbering.Append(abstractNumber);
                foreach (var instance in _numberings) numbering.Append(instance);
                _main.AddNewPart<NumberingDefinitionsPart>().Numbering = numbering;
            }
        }

        // ---- Styles ---------------------------------------------------------------------------------------------

        Styles Styles()
        {
            var fonts = report.BodyFont.Length > 0
                ? new RunFonts { Ascii = report.BodyFont, HighAnsi = report.BodyFont, ComplexScript = report.BodyFont, EastAsia = report.BodyFont }
                : new RunFonts();
            var styles = new Styles(
                new DocDefaults(
                    new RunPropertiesDefault(new RunPropertiesBaseStyle(fonts,
                        new FontSize { Val = HalfPoints(report.BodyFontSize) }, new FontSizeComplexScript { Val = HalfPoints(report.BodyFontSize) })),
                    new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                        new SpacingBetweenLines { Before = "0", After = "0", Line = ((int)Math.Round(240 * report.LineSpacing)).ToString(), LineRule = LineSpacingRuleValues.Auto }))),
                new Style(new StyleName { Val = "Normal" }, new PrimaryStyle()) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });

            for (int level = 1; level <= report.HeadingLevelCount; level++)
            {
                styles.Append(new Style(
                    new StyleName { Val = $"heading {level}" },
                    new BasedOn { Val = "Normal" },
                    new NextParagraphStyle { Val = "Normal" },
                    new PrimaryStyle(),
                    new StyleParagraphProperties(new KeepNext(), new OutlineLevel { Val = level - 1 }),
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

        // ---- Paragraphs -----------------------------------------------------------------------------------------

        Paragraph Paragraph(ReportParagraph paragraph, bool inCell)
        {
            var result = new Paragraph();
            var properties = new ParagraphProperties();
            if (paragraph.HeadingLevel > 0) properties.Append(new ParagraphStyleId { Val = $"Heading{paragraph.HeadingLevel}" });
            if (paragraph.List is { } list) properties.Append(new NumberingProperties(new NumberingLevelReference { Val = list.Level }, new NumberingId { Val = NumberingId(list) }));
            if (paragraph.TabStops.Count > 0)
                properties.Append(new Tabs(paragraph.TabStops.Select(stop => new TabStop
                {
                    Val = stop.Kind switch { ReportTabKind.Centre => TabStopValues.Center, ReportTabKind.Right => TabStopValues.Right, _ => TabStopValues.Left },
                    Position = (int)Math.Round(stop.Position * TwipsPerPoint),
                    Leader = stop.DotLeader ? TabStopLeaderCharValues.Dot : TabStopLeaderCharValues.None,
                })));
            if (!inCell && paragraph.SpaceBefore > 0) properties.Append(new SpacingBetweenLines { Before = Twips(paragraph.SpaceBefore) });
            if (paragraph.LeftIndent != 0 || paragraph.FirstLineIndent != 0 || paragraph.List != null)
            {
                var indentation = new Indentation { Left = Twips(paragraph.LeftIndent) };
                if (paragraph.FirstLineIndent > 0) indentation.FirstLine = Twips(paragraph.FirstLineIndent);
                else if (paragraph.FirstLineIndent < 0) indentation.Hanging = Twips(-paragraph.FirstLineIndent);
                else indentation.Hanging = "0";
                properties.Append(indentation);
            }
            if (paragraph.Alignment != ReportAlignment.Left)
                properties.Append(new Justification
                {
                    Val = paragraph.Alignment switch
                    {
                        ReportAlignment.Centre => JustificationValues.Center,
                        ReportAlignment.Right => JustificationValues.Right,
                        _ => JustificationValues.Both,
                    },
                });
            if (properties.HasChildren) result.Append(properties);
            AppendRuns(result, paragraph.Runs, styleBold: paragraph.HeadingLevel > 0, styleSize: report.HeadingSize(paragraph.HeadingLevel));
            return result;
        }

        void AppendRuns(Paragraph paragraph, IEnumerable<TextRun> runs, bool styleBold, double styleSize)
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
                // A field shows the text from the PDF until Word works it out.
                paragraph.Append(run.Field is { } field ? new SimpleField(wordRun) { Instruction = $" {field} " } : wordRun);
            }
        }

        // ---- Lists ----------------------------------------------------------------------------------------------

        /// <summary>The numbering for a list item: one definition per marker style, and a new instance where the numbering starts again.</summary>
        int NumberingId(ReportList list)
        {
            var key = (list.Format, list.Pattern);
            if (!_abstractIds.TryGetValue(key, out int abstractId))
            {
                abstractId = _abstractIds[key] = _abstractNumbers.Count;
                _abstractNumbers.Add(AbstractNumber(abstractId, list.Format, list.Pattern));
            }
            if (list.Restart || !_currentNumbering.TryGetValue(key, out int numberingId))
            {
                numberingId = _currentNumbering[key] = _numberings.Count + 1;
                var instance = new NumberingInstance(new AbstractNumId { Val = abstractId }) { NumberID = numberingId };
                if (list.Format != "bullet")
                    instance.Append(new LevelOverride(new StartOverrideNumberingValue { Val = list.Number }) { LevelIndex = list.Level });
                _numberings.Add(instance);
            }
            return numberingId;
        }

        static AbstractNum AbstractNumber(int id, string format, string pattern)
        {
            string[] bullets = ["•", "◦", "▪"];
            var abstractNumber = new AbstractNum(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel }) { AbstractNumberId = id };
            for (int level = 0; level < 9; level++)
            {
                var numberFormat = format switch
                {
                    "bullet" => NumberFormatValues.Bullet,
                    "lowerLetter" => NumberFormatValues.LowerLetter,
                    "upperLetter" => NumberFormatValues.UpperLetter,
                    "lowerRoman" => NumberFormatValues.LowerRoman,
                    _ => NumberFormatValues.Decimal,
                };
                string text = format == "bullet" ? bullets[level % bullets.Length] : pattern.Replace("%1", $"%{level + 1}");
                abstractNumber.Append(new Level(
                    new StartNumberingValue { Val = 1 },
                    new NumberingFormat { Val = numberFormat },
                    new LevelText { Val = text },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = (360 * (level + 1)).ToString(), Hanging = "360" }))
                { LevelIndex = level });
            }
            return abstractNumber;
        }

        // ---- Tables ---------------------------------------------------------------------------------------------

        Table Table(ReportTable table)
        {
            int columns = table.ColumnCount;
            var widths = table.ColumnWidths;
            var result = new Table(
                new TableProperties(
                    new TableStyle { Val = "TableGrid" },
                    widths != null
                        ? new TableWidth { Type = TableWidthUnitValues.Dxa, Width = Twips(Math.Min(widths.Sum(), report.TextWidth)) }
                        : new TableWidth { Type = TableWidthUnitValues.Pct, Width = "5000" }),
                new TableGrid(Enumerable.Range(0, columns).Select(column => widths != null ? new GridColumn { Width = Twips(widths[column] * Shrink(widths)) } : new GridColumn())));

            // Where each cell starts in the grid, so a cell can see whether the one below carries it on.
            var starts = table.Rows.Select(row =>
            {
                int column = 0;
                return row.Select(cell => { int at = column; column += cell.ColumnSpan; return at; }).ToList();
            }).ToList();
            for (int r = 0; r < table.Rows.Count; r++)
            {
                var row = table.Rows[r];
                var tableRow = new TableRow();
                for (int c = 0; c < row.Count; c++)
                {
                    var cell = row[c];
                    var properties = new TableCellProperties();
                    if (widths != null)
                        properties.Append(new TableCellWidth { Type = TableWidthUnitValues.Dxa, Width = Twips(widths.Skip(starts[r][c]).Take(cell.ColumnSpan).Sum() * Shrink(widths)) });
                    if (cell.ColumnSpan > 1) properties.Append(new GridSpan { Val = cell.ColumnSpan });
                    bool carriedOn = r + 1 < table.Rows.Count && starts[r + 1].IndexOf(starts[r][c]) is var below && below >= 0 && table.Rows[r + 1][below].ContinuesAbove;
                    if (cell.ContinuesAbove) properties.Append(new VerticalMerge { Val = MergedCellValues.Continue });
                    else if (carriedOn) properties.Append(new VerticalMerge { Val = MergedCellValues.Restart });

                    var tableCell = new TableCell();
                    if (properties.HasChildren) tableCell.Append(properties);
                    // A cell must hold a paragraph, even when empty.
                    if (cell.Paragraphs.Count == 0) tableCell.Append(new Paragraph());
                    foreach (var paragraph in cell.Paragraphs) tableCell.Append(Paragraph(paragraph, inCell: true));
                    tableRow.Append(tableCell);
                }
                result.Append(tableRow);
            }
            return result;
        }

        /// <summary>How much to shrink a table's columns to fit between the margins.</summary>
        double Shrink(IReadOnlyList<double> widths) => Math.Min(1, report.TextWidth / Math.Max(1, widths.Sum()));

        // ---- Pictures -------------------------------------------------------------------------------------------

        /// <summary>A paragraph holding the picture at its size on the page, made smaller to fit between the margins.</summary>
        Paragraph Picture(ReportImage image)
        {
            var imagePart = _main.AddImagePart(ImagePartType.Png);
            using (var png = new MemoryStream(image.Png)) imagePart.FeedData(png);
            string relationshipId = _main.GetIdOfPart(imagePart);

            double textWidth = report.TextWidth, width = image.Box.Width, height = image.Box.Height;
            if (width > textWidth && textWidth > 0) (width, height) = (textWidth, height * textWidth / width);
            long cx = (long)(width * EmusPerPoint), cy = (long)(height * EmusPerPoint);
            int id = _pictureId++;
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
            // Pictures stand left, as most reports place them; a picture wider than half the text is centred.
            var paragraph = new Paragraph(new Run(new Drawing(inline)));
            double offset = image.Box.Left - report.Margins.Left;
            if (offset > 6 && Math.Abs(image.Box.Left + image.Box.Width / 2 - (report.Margins.Left + textWidth / 2)) < 12)
                paragraph.PrependChild(new ParagraphProperties(new Justification { Val = JustificationValues.Center }));
            return paragraph;
        }

        // ---- Page setup -----------------------------------------------------------------------------------------

        SectionProperties Section()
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
                    Header = (uint)(margins.Header * TwipsPerPoint), Footer = (uint)(margins.Footer * TwipsPerPoint), Gutter = 0,
                });
        }
    }

    static bool IsNearlyBlack(uint colour) => ((colour >> 16) & 0xFF) < 40 && ((colour >> 8) & 0xFF) < 40 && (colour & 0xFF) < 40;
}
