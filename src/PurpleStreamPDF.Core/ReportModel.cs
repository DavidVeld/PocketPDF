namespace PurpleStreamPDF.Core;

/// <summary>
/// A character on a report page with its font, its box in view points. PDFium's own spaces and line breaks have an
/// empty box and no font. <paramref name="Background"/> is the colour of a shape filled behind it (a highlight, a
/// shaded cell or band), 0xRRGGBB.
/// </summary>
public readonly record struct StyledCharacter(char Char, ViewRect Box, double FontSize, bool Bold, bool Italic, string Font, uint Colour, uint? Background = null)
{
    public bool HasBox => Box.Width > 0 && Box.Height > 0;
}

/// <summary>A straight piece of a path, in view points.</summary>
public readonly record struct ViewSegment(ViewPoint A, ViewPoint B)
{
    public bool IsHorizontal => Math.Abs(A.Y - B.Y) < 0.75;
    public bool IsVertical => Math.Abs(A.X - B.X) < 0.75;
    public double Length => Math.Sqrt((A.X - B.X) * (A.X - B.X) + (A.Y - B.Y) * (A.Y - B.Y));
}

/// <summary>
/// One path drawn on a report page: table rules, chart lines and bars, boxes, shading. Curves come as short segments.
/// Colours are 0xRRGGBB, where PDFium could tell them. <paramref name="StrokeWidth"/> is in points, as drawn on the page.
/// </summary>
public sealed record ReportPath(ViewRect Box, IReadOnlyList<ViewSegment> Segments, bool Filled, bool Stroked, uint? FillColour = null, uint? StrokeColour = null, double StrokeWidth = 1)
{
    /// <summary>Thinner than this, in points, on one side: a rule, not a shape.</summary>
    public const double ThinSize = 2.5;

    public bool IsThin => Box.Width <= ThinSize || Box.Height <= ThinSize;
    public bool IsAllStraightAcrossOrDown => Segments.All(segment => segment.IsHorizontal || segment.IsVertical);
}

/// <summary>
/// A picture on a page: where it sits in view points, and the picture as PNG. A figure is an area of the page drawn as
/// a picture (a chart or sketch made of lines, with its labels), so the text inside it is part of the picture.
/// </summary>
public sealed record ReportImage(ViewRect Box, byte[] Png, int PixelWidth, int PixelHeight, bool IsFigure = false);

/// <summary>What <see cref="ReportLayout"/> needs from one page: its size, characters in reading order, pictures and paths.</summary>
public sealed record ReportPage(double Width, double Height, IReadOnlyList<StyledCharacter> Characters, IReadOnlyList<ReportImage> Images,
    IReadOnlyList<ReportPath>? Paths = null)
{
    public IReadOnlyList<ReportPath> PathList => Paths ?? [];
}

/// <summary>
/// Text in one style. Colours are 0xRRGGBB; <paramref name="Shading"/> is a highlight behind the text. A field (PAGE,
/// NUMPAGES) is filled in by Word; its text is what shows until then. <paramref name="CharacterSpacing"/> is the extra
/// space between letters, in points.
/// </summary>
public sealed record TextRun(string Text, bool Bold, bool Italic, double FontSize, string Font, uint Colour, string? Field = null,
    uint? Shading = null, double CharacterSpacing = 0);

/// <summary>A paragraph, table or picture of the rebuilt report, in reading order.</summary>
public abstract record ReportBlock;

public enum ReportAlignment { Left, Centre, Right, Justify }

public enum ReportTabKind { Left, Centre, Right }

/// <summary>A tab stop, in points from the left margin, with a dotted leader or none.</summary>
public readonly record struct ReportTabStop(double Position, ReportTabKind Kind, bool DotLeader = false);

/// <summary>
/// A list item. <paramref name="Format"/> is bullet, decimal, lowerLetter, upperLetter or lowerRoman;
/// <paramref name="Pattern"/> the marker with %1 for the number ("%1.", "(%1)"); <paramref name="Restart"/> starts the
/// numbering again at <paramref name="Number"/>.
/// </summary>
public sealed record ReportList(string Format, string Pattern, int Level, int Number, bool Restart);

/// <summary>A paragraph: <paramref name="HeadingLevel"/> 0 is body text, 1 the biggest heading, 2 the next, and so on.</summary>
public sealed record ReportParagraph(int HeadingLevel, IReadOnlyList<TextRun> Runs) : ReportBlock
{
    public ReportAlignment Alignment { get; init; }

    /// <summary>Points from the margin (or the column, or the cell) to the paragraph's lines.</summary>
    public double LeftIndent { get; init; }

    /// <summary>Points the first line starts right of the others; negative for a hanging first line.</summary>
    public double FirstLineIndent { get; init; }

    /// <summary>The gap above the paragraph, in points, beyond the usual gap between lines.</summary>
    public double SpaceBefore { get; init; }

    public ReportList? List { get; init; }

    /// <summary>A line of a contents page: title, tab, page number.</summary>
    public bool IsContentsEntry { get; init; }

    public IReadOnlyList<ReportTabStop> TabStops { get; init; } = [];

    /// <summary>The distance from one line's top to the next, in points, where it differs from the document's.</summary>
    public double? LinePitch { get; init; }

        /// <summary>The colour of a band filled behind the paragraph, across the text, 0xRRGGBB.</summary>
    public uint? Shading { get; init; }

    public bool Centred => Alignment == ReportAlignment.Centre;

    public string Text => string.Concat(Runs.Select(run => run.Text));
}

/// <summary>
/// A table cell: its paragraphs, how many grid columns it spans, whether it carries on the cell above (merged down), its
/// shading (0xRRGGBB) and whether its text sits in the middle of its height.
/// </summary>
public sealed record ReportCell(IReadOnlyList<ReportParagraph> Paragraphs, int ColumnSpan = 1, bool ContinuesAbove = false)
{
    public uint? Shading { get; init; }
    public bool CentredDown { get; init; }

    public string Text => string.Join("\n", Paragraphs.Select(paragraph => paragraph.Text));
}

/// <summary>A table: rows of cells. Column widths, in points, when the table's rules give them.</summary>
public sealed record ReportTable(IReadOnlyList<IReadOnlyList<ReportCell>> Rows, IReadOnlyList<double>? ColumnWidths = null) : ReportBlock
{
    /// <summary>The least height of each row, in points, when the table's rules or shading give them.</summary>
    public IReadOnlyList<double>? RowHeights { get; init; }

    /// <summary>The colour of the table's rules, 0xRRGGBB; null for black.</summary>
    public uint? BorderColour { get; init; }

    /// <summary>A table with no rules at all, only placing blocks of text side by side.</summary>
    public bool Borderless { get; init; }

    /// <summary>Whether rules run across between the rows. Without them, rows are told apart by shading alone.</summary>
    public bool HasRowRules { get; init; } = true;

    public int ColumnCount => ColumnWidths?.Count ?? (Rows.Count == 0 ? 0 : Rows.Max(row => row.Sum(cell => cell.ColumnSpan)));

    public string CellText(int row, int cell) => Rows[row][cell].Text;
}

public sealed record ReportPicture(ReportImage Image) : ReportBlock;

/// <summary>
/// Text placed at a spot on a page, as a text box: <paramref name="Box"/> is where the box sits, in points from the
/// page's top left. Each paragraph is a line, <paramref name="LinePitch"/> points high.
/// </summary>
public sealed record ReportTextBox(ViewRect Box, IReadOnlyList<ReportParagraph> Paragraphs, double LinePitch);

/// <summary>
/// A page laid out freely, such as an organisation chart or a diagram: its text in boxes where it sits on the page, its
/// lines and shapes, and its pictures, all placed on a page of its own size rather than in the flow of the text.
/// </summary>
public sealed record ReportFreePage(double Width, double Height, IReadOnlyList<ReportTextBox> TextBoxes,
    IReadOnlyList<ReportImage> Pictures, IReadOnlyList<ReportPath> Shapes) : ReportBlock;

/// <summary>A page break: the page before ended short, so what follows started a new page.</summary>
public sealed record ReportPageBreak : ReportBlock;

/// <summary>How a run of pages is numbered: decimal or lowerRoman, from <paramref name="Start"/>.</summary>
public sealed record ReportPageNumbering(string Format, int Start);

/// <summary>A new section on a new page, where the page numbering starts again (after roman-numbered front pages, say).</summary>
public sealed record ReportSectionBreak(ReportPageNumbering Numbering) : ReportBlock;

/// <summary>Page margins in points, and the distance of the header and footer from the page edge.</summary>
public readonly record struct ReportMargins(double Left, double Top, double Right, double Bottom, double Header = 36, double Footer = 36);

/// <summary>
/// A report rebuilt from its pages, ready to write as a Word file. <paramref name="HeadingSizes"/> holds the font size of
/// each heading level, biggest first; levels past its end are bold body text.
/// </summary>
public sealed record ReportDocument(
    IReadOnlyList<ReportBlock> Blocks, double PageWidth, double PageHeight, ReportMargins Margins,
    double BodyFontSize, string BodyFont, IReadOnlyList<double> HeadingSizes)
{
    public int HeadingLevelCount => HeadingSizes.Count + 1;

    public double HeadingSize(int level) => level >= 1 && level <= HeadingSizes.Count ? HeadingSizes[level - 1] : BodyFontSize;

    public double TextWidth => PageWidth - Margins.Left - Margins.Right;

    /// <summary>Line spacing as a multiple of the font's single spacing.</summary>
    public double LineSpacing { get; init; } = 1.0;

    /// <summary>The distance from one line's top to the next in the body text, in points; 0 when not known.</summary>
    public double LinePitch { get; init; }

    public IReadOnlyList<ReportParagraph> Header { get; init; } = [];
    public IReadOnlyList<ReportParagraph> Footer { get; init; } = [];

    /// <summary>Pictures that repeat in the header or footer of the pages, such as a logo.</summary>
    public IReadOnlyList<ReportImage> HeaderPictures { get; init; } = [];
    public IReadOnlyList<ReportImage> FooterPictures { get; init; } = [];

    /// <summary>The numbering of the first section's pages, when it isn't 1, 2, 3 from the first page.</summary>
    public ReportPageNumbering? PageNumbering { get; init; }
}
