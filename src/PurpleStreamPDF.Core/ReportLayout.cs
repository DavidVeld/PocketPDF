using System.Text.RegularExpressions;

namespace PurpleStreamPDF.Core;

/// <summary>
/// A character on a report page with its font, its box in view points. PDFium's own spaces and line breaks have an
/// empty box and no font.
/// </summary>
public readonly record struct StyledCharacter(char Char, ViewRect Box, double FontSize, bool Bold, bool Italic, string Font, uint Colour)
{
    public bool HasBox => Box.Width > 0 && Box.Height > 0;
}

/// <summary>A picture on a page: where it sits in view points, and the picture as PNG.</summary>
public sealed record ReportImage(ViewRect Box, byte[] Png, int PixelWidth, int PixelHeight);

/// <summary>What <see cref="ReportLayout"/> needs from one page: its size, characters in reading order, and pictures.</summary>
public sealed record ReportPage(double Width, double Height, IReadOnlyList<StyledCharacter> Characters, IReadOnlyList<ReportImage> Images);

/// <summary>Text in one style. Colour is 0xRRGGBB.</summary>
public sealed record TextRun(string Text, bool Bold, bool Italic, double FontSize, string Font, uint Colour);

/// <summary>A paragraph, table or picture of the rebuilt report, in reading order.</summary>
public abstract record ReportBlock;

/// <summary>A paragraph: <paramref name="HeadingLevel"/> 0 is body text, 1 the biggest heading, 2 the next, and so on.</summary>
public sealed record ReportParagraph(int HeadingLevel, IReadOnlyList<TextRun> Runs, bool Centred = false) : ReportBlock
{
    public string Text => string.Concat(Runs.Select(run => run.Text));
}

/// <summary>A table: rows of cells, each cell its runs (none when empty).</summary>
public sealed record ReportTable(IReadOnlyList<IReadOnlyList<IReadOnlyList<TextRun>>> Rows) : ReportBlock
{
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows.Max(row => row.Count);

    public string CellText(int row, int column) => string.Concat(Rows[row][column].Select(run => run.Text));
}

public sealed record ReportPicture(ReportImage Image) : ReportBlock;

public readonly record struct ReportMargins(double Left, double Top, double Right, double Bottom);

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
}

/// <summary>
/// Turns the characters of report pages back into paragraphs, headings, simple tables and pictures. A PDF only holds
/// placed characters, so this is guesswork from the layout:
/// <list type="bullet">
/// <item>Lines come from PDFium's reading order and its line breaks.</item>
/// <item>Text bigger than the body text is a heading, one level per size, biggest first; a short line all in bold at body
/// size is the level below those.</item>
/// <item>Lines close below each other in the same style make one paragraph. A gap, an indent, a bullet or number, or a
/// short line ending a sentence starts a new one. A paragraph that runs on over a page break is joined back up.</item>
/// <item>Two or more lines in a row with wide gaps between their parts are a table, with columns where the parts line up.</item>
/// <item>Lines that repeat at the top or bottom of most pages (headers, footers, page numbers) are left out.</item>
/// </list>
/// Not yet: lists as Word lists, table cells over several lines, side-by-side columns of text, headers and footers in
/// the Word file, and line work (charts drawn as lines are not pictures).
/// </summary>
public static partial class ReportLayout
{
    /// <summary>A gap between characters wider than this many times the font size splits a line into table cells.</summary>
    const double CellGap = 1.5;

    /// <summary>Text at least this much bigger than the body text is a heading.</summary>
    const double HeadingRatio = 1.15;

    /// <summary>The top and bottom of the page, as a share of its height, where headers and footers are looked for.</summary>
    const double HeaderFooterZone = 0.1;

    /// <summary>The most heading levels made from font sizes.</summary>
    const int MaxSizeLevels = 5;

    public static ReportDocument Build(IReadOnlyList<ReportPage> pages)
    {
        var linesByPage = pages.Select((page, index) => SplitLines(page.Characters, index)).ToList();
        RemoveHeadersAndFooters(pages, linesByPage);
        var allLines = linesByPage.SelectMany(lines => lines).ToList();

        var (bodySize, bodyFont) = BodyStyle(allLines);
        var headingSizes = allLines.Where(line => line.Size >= bodySize * HeadingRatio).Select(line => line.Size)
            .Distinct().OrderDescending().Take(MaxSizeLevels).ToList();
        bool bodyIsBold = allLines.Where(line => line.Size == bodySize).Sum(line => line.BoldCount) * 2
            > allLines.Where(line => line.Size == bodySize).Sum(line => line.BoxedCount);
        foreach (var line in allLines) line.Level = HeadingLevel(line, bodySize, headingSizes, bodyIsBold);

        var items = new List<object>(); // Paragraph builders, tables and pictures, in reading order
        for (int pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            var pageItems = PageItems(linesByPage[pageIndex]);
            InsertPictures(pageItems, pages[pageIndex].Images);
            if (items.LastOrDefault() is Paragraph last && pageItems.FirstOrDefault() is Paragraph first && RunsOnOverPage(last, first))
            {
                last.Lines.AddRange(first.Lines);
                pageItems.RemoveAt(0);
            }
            items.AddRange(pageItems);
        }

        var blocks = items.Select(item => item switch
        {
            Paragraph paragraph => new ReportParagraph(paragraph.Level, Runs(paragraph.Lines), paragraph.Centred),
            TableItem table => table.Table,
            ReportImage image => new ReportPicture(image),
            _ => (ReportBlock)null!,
        }).Where(block => block is not ReportParagraph { Runs.Count: 0 }).ToList();

        var (width, height) = pages.Count > 0 ? (pages[0].Width, pages[0].Height) : (595.0, 842.0);
        return new ReportDocument(blocks, width, height, Margins(linesByPage, pages), bodySize, bodyFont, headingSizes);
    }

    // ---- Lines --------------------------------------------------------------------------------------------------

    internal sealed class Line(int pageIndex, List<StyledCharacter> characters)
    {
        public int PageIndex { get; } = pageIndex;
        public List<StyledCharacter> Characters { get; } = characters;
        public ViewRect Box { get; } = ViewRect.Around(characters.Where(c => c.HasBox).SelectMany(c => c.Box.Corners()));
        public int BoxedCount { get; } = characters.Count(c => c.HasBox);
        public int BoldCount { get; } = characters.Count(c => c.HasBox && c.Bold);

        /// <summary>The font size most of the line is in.</summary>
        public double Size { get; } = characters.Where(c => c.HasBox).GroupBy(c => c.FontSize).MaxBy(group => group.Count())!.Key;

        public string Text { get; } = new string(characters.Select(c => c.Char).ToArray());
        public List<List<StyledCharacter>> Segments { get; set; } = [];
        public int Level { get; set; }
        public bool IsAllBold => BoldCount * 10 >= BoxedCount * 9;
    }

    /// <summary>The page's characters as lines, at PDFium's line breaks, or where the text jumps to another line without one.</summary>
    internal static List<Line> SplitLines(IReadOnlyList<StyledCharacter> characters, int pageIndex)
    {
        var lines = new List<Line>();
        var current = new List<StyledCharacter>();
        ViewRect? currentBox = null;
        void EndLine()
        {
            while (current.Count > 0 && !current[^1].HasBox) current.RemoveAt(current.Count - 1);
            while (current.Count > 0 && !current[0].HasBox) current.RemoveAt(0);
            if (current.Count > 0)
            {
                var line = new Line(pageIndex, current);
                line.Segments = Segments(line);
                lines.Add(line);
            }
            (current, currentBox) = ([], null);
        }
        foreach (var character in characters)
        {
            if (character.Char == '\n') { EndLine(); continue; }
            if (character.Char == '\r') continue;
            if (character.HasBox)
            {
                double middle = (character.Box.Top + character.Box.Bottom) / 2;
                if (currentBox is { } box && (middle < box.Top || middle > box.Bottom)) EndLine();
                currentBox = currentBox is { } around ? ViewRect.Around(around.Corners().Concat(character.Box.Corners())) : character.Box;
            }
            current.Add(character);
        }
        EndLine();
        return lines;
    }

    /// <summary>The line in parts split at wide gaps: the cells, if the line is a table row.</summary>
    static List<List<StyledCharacter>> Segments(Line line)
    {
        var segments = new List<List<StyledCharacter>>();
        var segment = new List<StyledCharacter>();
        StyledCharacter? previous = null;
        foreach (var character in line.Characters)
        {
            if (character.HasBox)
            {
                if (previous is { } before && character.Box.Left - before.Box.Right > CellGap * line.Size && segment.Count > 0)
                {
                    segments.Add(Trimmed(segment));
                    segment = [];
                }
                previous = character;
            }
            segment.Add(character);
        }
        if (segment.Count > 0) segments.Add(Trimmed(segment));
        // A bullet or number set apart from its text by a tab, as lists and numbered headings are, isn't a table cell.
        if (segments.Count >= 2 && MarkerPattern().IsMatch(new string(segments[0].Select(c => c.Char).ToArray())))
        {
            segments[0] = [.. segments[0], segments[0][^1] with { Char = '\t', Box = default }, .. segments[1]];
            segments.RemoveAt(1);
        }
        return segments;
    }

    /// <summary>A bullet, or a number like "3", "2.1", "4.2.", "a)", "(iv)", on its own.</summary>
    [GeneratedRegex(@"^([•·▪◦‣○■□●\-–—*]|\(?\d{1,3}(\.\d{1,3})*[.)]?|\(?[a-z][.)]|\(?[ivx]{1,4}\))$")]
    private static partial Regex MarkerPattern();

    static List<StyledCharacter> Trimmed(List<StyledCharacter> characters)
    {
        int start = characters.FindIndex(c => c.HasBox), end = characters.FindLastIndex(c => c.HasBox);
        return start < 0 ? [] : characters.GetRange(start, end - start + 1);
    }

    // ---- Headers and footers ------------------------------------------------------------------------------------

    /// <summary>Lines near the top or bottom of the page whose text, numbers aside, is on at least half the pages (two or more).</summary>
    static void RemoveHeadersAndFooters(IReadOnlyList<ReportPage> pages, List<List<Line>> linesByPage)
    {
        if (pages.Count < 2) return;
        bool InZone(Line line) => line.Box.Bottom < pages[line.PageIndex].Height * HeaderFooterZone
            || line.Box.Top > pages[line.PageIndex].Height * (1 - HeaderFooterZone);
        var pagesByKey = linesByPage.SelectMany(lines => lines).Where(InZone)
            .GroupBy(Key).ToDictionary(group => group.Key, group => group.Select(line => line.PageIndex).Distinct().Count());
        int needed = Math.Max(2, (pages.Count + 1) / 2);
        foreach (var lines in linesByPage) lines.RemoveAll(line => InZone(line) && pagesByKey[Key(line)] >= needed);
    }

    static string Key(Line line) => DigitsPattern().Replace(line.Text, "#").Trim();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsPattern();

    // ---- Styles -------------------------------------------------------------------------------------------------

    /// <summary>The font size and font most characters are in.</summary>
    static (double Size, string Font) BodyStyle(List<Line> lines)
    {
        var characters = lines.SelectMany(line => line.Characters).Where(c => c.HasBox).ToList();
        if (characters.Count == 0) return (11, "");
        double size = characters.GroupBy(c => c.FontSize).MaxBy(group => group.Count())!.Key;
        string font = characters.Where(c => c.FontSize == size).GroupBy(c => c.Font).MaxBy(group => group.Count())!.Key;
        return (size, font);
    }

    static int HeadingLevel(Line line, double bodySize, List<double> headingSizes, bool bodyIsBold)
    {
        if (line.Segments.Count > 1) return 0; // a table row
        int bySize = headingSizes.IndexOf(line.Size);
        if (bySize >= 0) return bySize + 1;
        bool boldHeading = !bodyIsBold && line.IsAllBold && Math.Abs(line.Size - bodySize) < 1 && line.Text.Length <= 120
            && !line.Text.TrimEnd().EndsWith('.');
        return boldHeading ? headingSizes.Count + 1 : 0;
    }

    // ---- Paragraphs and tables ----------------------------------------------------------------------------------

    sealed class Paragraph(Line first)
    {
        public List<Line> Lines { get; } = [first];
        public int Level => Lines[0].Level;
        public double Top => Lines[0].Box.Top;
        public bool Centred { get; set; }
    }

    sealed record TableItem(ReportTable Table, double Top);

    static List<object> PageItems(List<Line> lines)
    {
        var items = new List<object>();
        double textLeft = lines.Select(line => line.Box.Left).DefaultIfEmpty(0).Min();
        double textRight = lines.Where(line => line.Segments.Count == 1).Select(line => line.Box.Right).DefaultIfEmpty(0).Max();
        for (int i = 0; i < lines.Count; i++)
        {
            int rowCount = 0;
            while (i + rowCount < lines.Count && lines[i + rowCount].Segments.Count > 1) rowCount++;
            if (rowCount >= 2 && Table(lines.GetRange(i, rowCount)) is { } table)
            {
                items.Add(new TableItem(table, lines[i].Box.Top));
                i += rowCount - 1;
                continue;
            }
            var line = lines[i];
            if (items.LastOrDefault() is Paragraph paragraph && Joins(paragraph.Lines[^1], line, textRight)) paragraph.Lines.Add(line);
            else items.Add(new Paragraph(line));
        }
        // Centred: every line's middle at the middle of the page's text, and clear of its left edge.
        double middle = (textLeft + textRight) / 2;
        foreach (var paragraph in items.OfType<Paragraph>())
            paragraph.Centred = paragraph.Lines.All(line => Math.Abs((line.Box.Left + line.Box.Right) / 2 - middle) < line.Size
                && line.Box.Left > textLeft + 2 * line.Size);
        return items;
    }

    /// <summary>Whether <paramref name="next"/> carries on the paragraph that <paramref name="previous"/> ends.</summary>
    static bool Joins(Line previous, Line next, double textRight)
    {
        if (previous.Segments.Count > 1 || next.Segments.Count > 1) return false;
        if (previous.Level != next.Level || Math.Abs(previous.Size - next.Size) > 0.6) return false;
        double size = previous.Size;
        if (next.Box.Top < previous.Box.Top + 0.3 * size) return false; // not below it: another column or a jump back
        if (next.Box.Top - previous.Box.Bottom > 0.4 * size) return false; // a gap between paragraphs
        if (previous.Level > 0) return true; // a heading over two lines
        if (StartsListItem(next.Text)) return false;
        if (next.Box.Left - previous.Box.Left > size) return false; // the first line of a new, indented paragraph
        bool endsSentence = previous.Text.TrimEnd() is { Length: > 0 } text && text[^1] is '.' or ':' or '!' or '?';
        return !(endsSentence && previous.Box.Right < textRight - 3 * size); // a short last line
    }

    static bool StartsListItem(string text) => ListItemPattern().IsMatch(text);

    [GeneratedRegex(@"^\s*([•·▪◦‣○■□●\-–—*]|\(?\d{1,3}(\.\d{1,3})*[.)]|\(?[a-z][.)]|\(?[ivx]{1,4}\))\s")]
    private static partial Regex ListItemPattern();

    /// <summary>
    /// Rows of cells from lines split at wide gaps. Columns are where the cells' spans overlap, so a cell is put in the
    /// column it sits under. Null if that gives fewer than two columns.
    /// </summary>
    static ReportTable? Table(List<Line> rows)
    {
        var spans = rows.SelectMany(row => row.Segments.Select(segment => Span(segment))).OrderBy(span => span.Left).ToList();
        var columns = new List<(double Left, double Right)>();
        foreach (var span in spans)
        {
            if (columns.Count > 0 && span.Left <= columns[^1].Right) columns[^1] = (columns[^1].Left, Math.Max(columns[^1].Right, span.Right));
            else columns.Add(span);
        }
        if (columns.Count < 2) return null;

        var table = new List<IReadOnlyList<IReadOnlyList<TextRun>>>();
        foreach (var row in rows)
        {
            var cells = Enumerable.Range(0, columns.Count).Select(_ => new List<StyledCharacter>()).ToList();
            foreach (var segment in row.Segments)
            {
                var span = Span(segment);
                int column = columns.FindIndex(c => span.Left < c.Right && span.Right > c.Left);
                if (cells[column].Count > 0) cells[column].Add(segment[0] with { Char = ' ', Box = default });
                cells[column].AddRange(segment);
            }
            table.Add(cells.Select(cell => (IReadOnlyList<TextRun>)RunsOf(cell)).ToList());
        }
        return new ReportTable(table);
    }

    static (double Left, double Right) Span(List<StyledCharacter> segment) =>
        (segment.Where(c => c.HasBox).Min(c => c.Box.Left), segment.Where(c => c.HasBox).Max(c => c.Box.Right));

    /// <summary>Whether the last paragraph of a page carries on as the first of the next: same style, and no sentence end.</summary>
    static bool RunsOnOverPage(Paragraph last, Paragraph first)
    {
        if (last.Level != 0 || first.Level != 0) return false;
        var (end, start) = (last.Lines[^1], first.Lines[0]);
        if (start.Segments.Count > 1 || end.Segments.Count > 1 || Math.Abs(end.Size - start.Size) > 0.6 || StartsListItem(start.Text)) return false;
        return end.Text.TrimEnd() is { Length: > 0 } text && text[^1] is not ('.' or ':' or '!' or '?' or ';');
    }

    /// <summary>Puts each picture before the first paragraph or table that starts below its top, on its page.</summary>
    static void InsertPictures(List<object> items, IReadOnlyList<ReportImage> images)
    {
        static double Top(object item) => item switch { Paragraph p => p.Top, TableItem t => t.Top, ReportImage i => i.Box.Top, _ => 0 };
        foreach (var image in images.OrderBy(image => image.Box.Top))
        {
            int at = items.FindIndex(item => Top(item) >= image.Box.Top - 1 && item is not ReportImage);
            if (at < 0) items.Add(image);
            else items.Insert(at, image);
        }
    }

    // ---- Runs ---------------------------------------------------------------------------------------------------

    /// <summary>The lines' text as runs of one style, lines joined with a space, or straight on after a hyphen that splits a word.</summary>
    static List<TextRun> Runs(List<Line> lines)
    {
        var characters = new List<StyledCharacter>();
        foreach (var line in lines)
        {
            if (characters.Count > 0)
            {
                var last = characters[^1];
                char next = line.Characters[0].Char;
                bool splitWord = last.Char is '-' or '­' && characters.Count >= 2 && char.IsLetter(characters[^2].Char) && char.IsLower(next);
                if (splitWord) characters.RemoveAt(characters.Count - 1);
                else if (last.Char is '￾' or '\u0002') characters.RemoveAt(characters.Count - 1); // PDFium's mark for a soft hyphen
                else characters.Add(last with { Char = ' ', Box = default });
            }
            characters.AddRange(line.Characters);
        }
        return RunsOf(characters);
    }

    /// <summary>Characters grouped into runs of one style. Spaces between styles go in the plainer run.</summary>
    static List<TextRun> RunsOf(List<StyledCharacter> characters)
    {
        var runs = new List<TextRun>();
        var text = new System.Text.StringBuilder();
        StyledCharacter? style = null;
        void EndRun()
        {
            if (text.Length > 0 && style is { } s) runs.Add(new TextRun(text.ToString(), s.Bold, s.Italic, s.FontSize, s.Font, s.Colour));
            text.Clear();
        }
        foreach (var character in characters)
        {
            char c = character.Char;
            if (c is '￾' or '￿' or '­' || (char.IsControl(c) && c != '\t')) continue;
            if (character.HasBox)
            {
                if (style is { } s && (s.Bold != character.Bold || s.Italic != character.Italic || s.FontSize != character.FontSize
                    || s.Font != character.Font || s.Colour != character.Colour))
                {
                    // Spaces before a change of style go with the plainer side, so "in good condition" has "good" italic, not "good ".
                    int spaces = text.Length - text.ToString().TrimEnd(' ').Length;
                    bool spacesGoNext = s.Bold || s.Italic;
                    if (spacesGoNext) text.Length -= spaces;
                    EndRun();
                    if (spacesGoNext) text.Append(' ', spaces);
                }
                style = character;
            }
            text.Append(c);
        }
        EndRun();
        if (runs.Count > 0) runs[^1] = runs[^1] with { Text = runs[^1].Text.TrimEnd() };
        return runs;
    }

    // ---- Page setup ---------------------------------------------------------------------------------------------

    /// <summary>Margins around the text on the pages, between half an inch and an inch and a half.</summary>
    static ReportMargins Margins(List<List<Line>> linesByPage, IReadOnlyList<ReportPage> pages)
    {
        var lines = linesByPage.SelectMany(lines => lines).ToList();
        if (lines.Count == 0) return new ReportMargins(72, 72, 72, 72);
        static double Clamp(double value) => Math.Clamp(Math.Round(value), 36, 108);
        return new ReportMargins(
            Clamp(lines.Min(line => line.Box.Left)),
            Clamp(lines.Min(line => line.Box.Top)),
            Clamp(lines.Min(line => pages[line.PageIndex].Width - line.Box.Right)),
            Clamp(lines.Min(line => pages[line.PageIndex].Height - line.Box.Bottom)));
    }
}
