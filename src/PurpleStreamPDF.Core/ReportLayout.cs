using System.Text.RegularExpressions;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Turns the characters, pictures and paths of report pages back into paragraphs, headings, lists, tables and pictures.
/// A PDF only holds placed characters, so this is guesswork from the layout:
/// <list type="bullet">
/// <item>Lines come from PDFium's reading order and its line breaks. Side-by-side columns are found from the gap between
/// them, and read down the left column first.</item>
/// <item>Text bigger than the body text is a heading, one level per size, biggest first; a short line all in bold at body
/// size is the level below those.</item>
/// <item>Lines close below each other in the same style make one paragraph. A gap, an indent, a bullet or number, or a
/// short line ending a sentence starts a new one. A paragraph that runs on over a page break is joined back up. Its gap
/// above, indents and alignment are measured from the page.</item>
/// <item>A paragraph starting with a bullet or a number, letter or roman numeral is a list item, its level from how far
/// in the marker sits.</item>
/// <item>Ruling lines that cross to make a grid are a table, with merged cells where a rule is missing. Without rules,
/// two or more lines in a row split at wide gaps are a table, with columns where the parts line up and the lines under
/// a row that sit in its later columns added to that row's cells.</item>
/// <item>A cluster of paths (curves, or several shapes) with little text in it is a chart or sketch: it is drawn as a
/// picture, labels and all (<see cref="FigureAreas"/>).</item>
/// <item>A page whose text is short pieces scattered over it, not lined up at a margin, such as an organisation chart,
/// is kept as it is: its text in boxes where it sits, with its lines, shapes and pictures (<see cref="ReportFreePage"/>).</item>
/// <item>A line with dot leaders and a page number at its end is a contents entry.</item>
/// <item>Lines and pictures that repeat at the top or bottom of most pages are the header and footer, with the page
/// number as a field.</item>
/// </list>
/// </summary>
public static partial class ReportLayout
{
    /// <summary>A gap between characters wider than this many times the font size splits a line into parts (table cells, columns).</summary>
    const double CellGap = 1.5;

    /// <summary>Text at least this much bigger than the body text is a heading.</summary>
    const double HeadingRatio = 1.15;

    /// <summary>The top and bottom of the page, as a share of its height, where headers and footers are looked for.</summary>
    const double HeaderFooterZone = 0.1;

    /// <summary>The most heading levels made from font sizes.</summary>
    const int MaxSizeLevels = 5;

    /// <summary>Word's single line spacing as a multiple of the font size, near enough for the common fonts.</summary>
    const double SingleSpacing = 1.17;

    public static ReportDocument Build(IReadOnlyList<ReportPage> allPages)
    {
        var prepared = allPages.Select(Prepare).ToList();
        // Freely laid out pages (charts, diagrams) are written as they are; the rest of the work sees them as blank pages.
        var freePages = new Dictionary<int, ReportFreePage>();
        for (int index = 0; index < allPages.Count; index++)
            if (IsFreePage(prepared[index].Lines, allPages[index].Width))
            {
                freePages[index] = FreePage(allPages[index], index);
                prepared[index] = new PreparedPage([], [], []);
            }
        IReadOnlyList<ReportPage> pages = freePages.Count == 0 ? allPages
            : [.. allPages.Select((page, index) => freePages.ContainsKey(index) ? page with { Characters = [], Images = [], Paths = null } : page)];
        var linesByPage = prepared.Select(page => page.Lines).ToList();
        var (removed, removedPictures) = RemoveHeadersAndFooters(pages, prepared);
        var labels = PageLabels(removed, pages.Count);
        var sections = Sections(labels);
        var allLines = linesByPage.SelectMany(lines => lines).ToList();

        var (bodySize, bodyFont) = BodyStyle(allLines);
        var headingSizes = allLines.Where(line => line.Size >= bodySize * HeadingRatio).Select(line => line.Size)
            .Distinct().OrderDescending().Take(MaxSizeLevels).ToList();
        bool bodyIsBold = allLines.Where(line => line.Size == bodySize).Sum(line => line.BoldCount) * 2
            > allLines.Where(line => line.Size == bodySize).Sum(line => line.BoxedCount);
        foreach (var line in allLines)
        {
            line.IsContents = ContentsPattern().IsMatch(line.Text);
            line.Level = line.IsContents ? 0 : HeadingLevel(line, bodySize, headingSizes, bodyIsBold);
        }

        var margins = Margins(linesByPage, prepared.Select(page => page.Tables.Select(table => table.Box).Concat(page.Images.Select(image => image.Box)).ToList()).ToList(), pages);
        var firstFlowed = pages.Where((page, index) => !freePages.ContainsKey(index)).DefaultIfEmpty(pages.FirstOrDefault()).First();
        var (width, height) = firstFlowed != null ? (firstFlowed.Width, firstFlowed.Height) : (595.0, 842.0);
        double textWidth = width - margins.Left - margins.Right;

        var flows = linesByPage.Select(Flow.Of).ToList();
        double lineGap = TypicalLineGap(flows.Select(flow => flow.Lines));
        var items = new List<Item>();
        for (int pageIndex = 0; pageIndex < pages.Count; pageIndex++)
        {
            if (freePages.TryGetValue(pageIndex, out var freePage))
            {
                items.Add(new FreePageItem(freePage, pageIndex));
                continue;
            }
            var flow = flows[pageIndex];
            var pageItems = PageItems(flow.Lines, lineGap);
            int index = pageIndex;
            var objects = prepared[pageIndex].Tables.Select(table => (Item)new TableItem(table.Table, table.Box, index) { Key = flow.Key(table.Box) })
                .Concat(prepared[pageIndex].Images.Select(image => (Item)new PictureItem(image, index) { Key = flow.Key(image.Box) }))
                .OrderBy(item => item.Key);
            foreach (var item in objects)
            {
                int at = pageItems.FindIndex(other => Compare(other.Key, item.Key) > 0);
                if (at < 0) pageItems.Add(item);
                else pageItems.Insert(at, item);
            }
            if (items.LastOrDefault() is Paragraph last && pageItems.FirstOrDefault() is Paragraph first && !sections.ContainsKey(pageIndex) && RunsOnOverPage(last, first))
            {
                last.Lines.AddRange(first.Lines);
                pageItems.RemoveAt(0);
            }
            items.AddRange(pageItems);
        }

        var (gap, pitch) = LineGaps(items);
        var blocks = new List<ReportBlock>();
        var markerLefts = new Dictionary<ReportParagraph, double>(ReferenceEqualityComparer.Instance);
        var measured = new Dictionary<int, List<double>>(); // heading level to the gaps above its paragraphs, where they could be measured
        var unmeasured = new List<int>(); // blocks at the top of a page or column, with no gap to measure
        double? previousBottom = null;
        int previousPage = -1;
        foreach (var item in items)
        {
            double spaceBefore = 0;
            bool newPage = item.PageIndex != previousPage;
            bool canMeasure = previousBottom is { } bottom && !newPage && item.Top > bottom - 1;
            if (canMeasure) spaceBefore = Math.Clamp(Math.Round(item.Top - previousBottom!.Value - gap), 0, 72);
            // The first thing on a page sits as far down from the top margin as it did on the page.
            else if (newPage) spaceBefore = Math.Clamp(Math.Round(item.Top - margins.Top), 0, pages[item.PageIndex].Height / 2);
            // Each page of the PDF starts a page in Word, so the pages and their count match; where the page numbering
            // starts again, that is a new section.
            if (previousPage >= 0 && newPage && sections.TryGetValue(item.PageIndex, out var numbering)) blocks.Add(new ReportSectionBreak(numbering));
            else if (previousPage >= 0 && newPage) blocks.Add(new ReportPageBreak());
            (previousBottom, previousPage) = (item.Bottom, item.EndPageIndex);
            ReportBlock block = item switch
            {
                Paragraph paragraph => ToParagraph(paragraph, textWidth, spaceBefore, pitch),
                TableItem table => table.Table,
                PictureItem picture => new ReportPicture(picture.Image),
                FreePageItem free => free.Page,
                _ => throw new InvalidOperationException(),
            };
            if (block is ReportParagraph { Runs.Count: 0 }) continue;
            if (block is ReportParagraph { List: not null } listItem) markerLefts[listItem] = ((Paragraph)item).Lines[0].Box.Left;
            if (block is ReportParagraph measuredParagraph)
            {
                if (canMeasure) (measured.TryGetValue(measuredParagraph.HeadingLevel, out var list) ? list : measured[measuredParagraph.HeadingLevel] = []).Add(spaceBefore);
                else if (!newPage) unmeasured.Add(blocks.Count);
            }
            blocks.Add(block);
        }
        // At the top of a page or column, give a paragraph the gap its kind usually has above it, so a heading still stands apart.
        foreach (int index in unmeasured)
        {
            var paragraph = (ReportParagraph)blocks[index];
            if (index == 0) continue;
            if (measured.TryGetValue(paragraph.HeadingLevel, out var gaps)) blocks[index] = paragraph with { SpaceBefore = gaps.Order().ElementAt(gaps.Count / 2) };
            else if (paragraph.HeadingLevel > 0) blocks[index] = paragraph with { SpaceBefore = 12 };
        }
        SetListLevels(blocks, markerLefts);

        var (header, footer, headerTop, footerBottom) = Furniture(removed, pages, margins, labels);
        int furniturePage = FurniturePage(removed, removedPictures);
        var pictures = removedPictures.Where(picture => picture.Page == furniturePage).Select(picture => picture.Image).ToList();
        var headerPictures = pictures.Where(picture => picture.Box.Bottom < height / 2).ToList();
        var footerPictures = pictures.Where(picture => picture.Box.Bottom >= height / 2).ToList();
        if (headerPictures.Count > 0) headerTop = Math.Min(headerTop ?? double.MaxValue, headerPictures.Min(picture => picture.Box.Top));
        if (footerPictures.Count > 0) footerBottom = Math.Max(footerBottom ?? 0, footerPictures.Max(picture => picture.Box.Bottom));
        if (headerTop is { } top) margins = margins with { Header = Math.Clamp(Math.Round(top), 18, Math.Max(18, margins.Top - 6)) };
        if (footerBottom is { } footerEdge) margins = margins with { Footer = Math.Clamp(Math.Round(height - footerEdge), 18, Math.Max(18, margins.Bottom - 6)) };

        return new ReportDocument(blocks, width, height, margins, bodySize, bodyFont, headingSizes)
        {
            LineSpacing = Math.Clamp(Math.Round(pitch / SingleSpacing * 20) / 20, 1, 3),
            LinePitch = Math.Round(pitch * bodySize * 20) / 20,
            Header = header,
            Footer = footer,
            HeaderPictures = headerPictures,
            FooterPictures = footerPictures,
            PageNumbering = sections.Count > 0 ? sections.GetValueOrDefault(0, new ReportPageNumbering("decimal", 1)) : null,
        };
    }

    // ---- Pages --------------------------------------------------------------------------------------------------

    sealed record PreparedPage(List<Line> Lines, List<(ReportTable Table, ViewRect Box)> Tables, List<ReportImage> Images);

    /// <summary>The page with the text under figures dropped and ruled tables taken out, and the rest split into lines.</summary>
    static PreparedPage Prepare(ReportPage page, int pageIndex)
    {
        var figures = page.Images.Where(image => image.IsFigure).Select(image => image.Box).ToList();
        bool UnderFigure(ViewRect box) => figures.Any(figure => Contains(figure, box));
        var images = page.Images.Where(image => image.IsFigure || !UnderFigure(image.Box)).ToList();
        var fills = Shadings(page).Where(fill => !UnderFigure(fill.Box)).ToList();
        var characters = WithBackgrounds(page.Characters.Where(c => !c.HasBox || !UnderFigure(c.Box)).ToList(), fills);

        var tables = new List<(ReportTable, ViewRect)>();
        foreach (var grid in FindGrids(page.PathList).Where(grid => !UnderFigure(grid.Box)))
        {
            var inside = characters.Where(c => c.HasBox && Contains(grid.Box, c.Box)).ToList();
            if (RuledTable(grid, inside, pageIndex, fills) is not { } table) continue;
            tables.Add((table with { BorderColour = RuleColour(page.PathList, grid.Box) }, grid.Box));
            var taken = inside.ToHashSet();
            characters.RemoveAll(taken.Contains);
        }
        return new PreparedPage(Bands(SplitLines(characters, pageIndex), fills, page.Width), tables, images);
    }

    /// <summary>Whether the middle of <paramref name="inner"/> is inside <paramref name="outer"/>.</summary>
    static bool Contains(ViewRect outer, ViewRect inner)
    {
        double x = (inner.Left + inner.Right) / 2, y = (inner.Top + inner.Bottom) / 2;
        return x >= outer.Left && x <= outer.Right && y >= outer.Top && y <= outer.Bottom;
    }

    // ---- Lines --------------------------------------------------------------------------------------------------

    internal sealed class Line
    {
        public Line(int pageIndex, List<StyledCharacter> characters)
        {
            PageIndex = pageIndex;
            Characters = characters;
            var boxed = characters.Where(c => c.HasBox).ToList();
            Box = ViewRect.Around(boxed.SelectMany(c => c.Box.Corners()));
            BoxedCount = boxed.Count;
            BoldCount = boxed.Count(c => c.Bold);
            Size = boxed.GroupBy(c => c.FontSize).MaxBy(group => group.Count())!.Key;
            Segments = SplitSegments(characters, Size);
            Chars = [.. Segments[0]];
            foreach (var segment in Segments.Skip(1)) Chars.AddRange([segment[0] with { Char = '\t', Box = default }, .. segment]);
            Text = new string(Chars.Select(c => c.Char).ToArray());
            Frame = (Box.Left, Box.Right);
        }

        public int PageIndex { get; }

        /// <summary>The characters in PDFium's order, PDFium's spaces included.</summary>
        public List<StyledCharacter> Characters { get; }

        /// <summary>The parts of the line split at wide gaps: the cells, if the line is a table row.</summary>
        public List<List<StyledCharacter>> Segments { get; }

        /// <summary>The parts joined with tabs: the line's text as it goes into the Word file.</summary>
        public List<StyledCharacter> Chars { get; }

        /// <summary><see cref="Chars"/> as text, one character each, so indexes match.</summary>
        public string Text { get; }

        public ViewRect Box { get; }
        public int BoxedCount { get; }
        public int BoldCount { get; }

        /// <summary>The font size most of the line is in.</summary>
        public double Size { get; }

        public int Level { get; set; }
        public bool IsContents { get; set; }

        /// <summary>The colour of a band the line sits on, across the page.</summary>
        public uint? Shading { get; set; }

        /// <summary>The left and right edges of the text the line is in: the page's text, a column of it, or a table cell.</summary>
        public (double Left, double Right) Frame { get; set; }

        public (int Section, int Column, double Top) Key { get; set; }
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
            if (current.Count > 0) lines.Add(new Line(pageIndex, current));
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

    static List<List<StyledCharacter>> SplitSegments(List<StyledCharacter> characters, double size)
    {
        var segments = new List<List<StyledCharacter>>();
        var segment = new List<StyledCharacter>();
        StyledCharacter? previous = null;
        foreach (var character in characters)
        {
            if (character.HasBox)
            {
                if (previous is { } before && character.Box.Left - before.Box.Right > CellGap * size && segment.Count > 0)
                {
                    segments.Add(Trimmed(segment));
                    segment = [];
                }
                previous = character;
            }
            segment.Add(character);
        }
        if (segment.Count > 0) segments.Add(Trimmed(segment));
        segments.RemoveAll(part => part.Count == 0);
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

    /// <summary>
    /// Takes out lines near the top or bottom of the page whose text, numbers aside, is on at least half the pages (two
    /// or more), and pictures of the same size and place there. Returns the lines and pictures taken out.
    /// </summary>
    static (List<Line> Lines, List<(int Page, ReportImage Image)> Pictures) RemoveHeadersAndFooters(IReadOnlyList<ReportPage> pages, List<PreparedPage> prepared)
    {
        var removed = new List<Line>();
        var removedPictures = new List<(int, ReportImage)>();
        if (pages.Count < 2) return (removed, removedPictures);
        bool InZone(ViewRect box, int pageIndex) => box.Bottom < pages[pageIndex].Height * HeaderFooterZone
            || box.Top > pages[pageIndex].Height * (1 - HeaderFooterZone);
        int needed = Math.Max(2, (pages.Count + 1) / 2);

        var pagesByKey = prepared.SelectMany(page => page.Lines).Where(line => InZone(line.Box, line.PageIndex))
            .GroupBy(Key).ToDictionary(group => group.Key, group => group.Select(line => line.PageIndex).Distinct().Count());
        bool Repeats(Line line) => InZone(line.Box, line.PageIndex) && pagesByKey[Key(line)] >= needed;
        foreach (var page in prepared)
        {
            removed.AddRange(page.Lines.Where(Repeats));
            page.Lines.RemoveAll(Repeats);
        }

        static (int, int, int, int) ImageKey(ReportImage image) =>
            ((int)Math.Round(image.Box.Left / 2), (int)Math.Round(image.Box.Top / 2), (int)Math.Round(image.Box.Width / 2), (int)Math.Round(image.Box.Height / 2));
        var imagePages = prepared.SelectMany((page, index) => page.Images.Where(image => InZone(image.Box, index)).Select(image => (Key: ImageKey(image), Page: index)))
            .GroupBy(pair => pair.Key).ToDictionary(group => group.Key, group => group.Select(pair => pair.Page).Distinct().Count());
        for (int index = 0; index < prepared.Count; index++)
        {
            int pageIndex = index;
            bool Repeated(ReportImage image) => InZone(image.Box, pageIndex) && imagePages[ImageKey(image)] >= needed;
            removedPictures.AddRange(prepared[index].Images.Where(Repeated).Select(image => (pageIndex, image)));
            prepared[index].Images.RemoveAll(Repeated);
        }
        return (removed, removedPictures);
    }

    /// <summary>A header or footer line's text with its numbers, roman ones too, as #, so the lines of every page match.</summary>
    static string Key(Line line) => PageNumberPattern().Replace(line.Text, "#").Trim();

    [GeneratedRegex(@"\d+")]
    private static partial Regex DigitsPattern();

    /// <summary>A number, or a lower-case roman numeral standing on its own (which may have a gap in it, "ii i").</summary>
    [GeneratedRegex(@"\d+|(?<![A-Za-z])[ivxlc]+(?: [ivxlc]+)*(?![A-Za-z])")]
    private static partial Regex PageNumberPattern();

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
            && !line.Text.TrimEnd().EndsWith('.') && !MarkerStart().IsMatch(line.Text);
        return boldHeading ? headingSizes.Count + 1 : 0;
    }

    // ---- Paragraphs ---------------------------------------------------------------------------------------------

    abstract class Item(int pageIndex)
    {
        public int PageIndex { get; } = pageIndex;
        public virtual int EndPageIndex => PageIndex;
        public (int Section, int Column, double Top) Key { get; set; }
        public abstract double Top { get; }
        public abstract double Bottom { get; }
    }

    sealed class Paragraph : Item
    {
        public Paragraph(Line first) : base(first.PageIndex)
        {
            Lines = [first];
            Key = first.Key;
            if (first.Level == 0 && !first.IsContents) Marker = ParseMarker(first);
        }

        public List<Line> Lines { get; }
        public int Level => Lines[0].Level;
        public bool IsContents => Lines[0].IsContents;
        public ListMarker? Marker { get; }
        public override int EndPageIndex => Lines[^1].PageIndex;
        public override double Top => Lines[0].Box.Top;
        public override double Bottom => Lines[^1].Box.Bottom;
    }

    sealed class TableItem(ReportTable table, ViewRect box, int pageIndex) : Item(pageIndex)
    {
        public ReportTable Table { get; } = table;
        public override double Top => box.Top;
        public override double Bottom => box.Bottom;
    }

    sealed class PictureItem(ReportImage image, int pageIndex) : Item(pageIndex)
    {
        public ReportImage Image { get; } = image;
        public override double Top => Image.Box.Top;
        public override double Bottom => Image.Box.Bottom;
    }

    static int Compare((int Section, int Column, double Top) a, (int Section, int Column, double Top) b) =>
        a.Section != b.Section ? a.Section.CompareTo(b.Section) : a.Column != b.Column ? a.Column.CompareTo(b.Column) : a.Top.CompareTo(b.Top);

    static List<Item> PageItems(List<Line> lines, double lineGap)
    {
        var items = new List<Item>();
        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!line.IsContents && line.Segments.Count > 1 && TextTable(lines, i, lineGap) is { } found)
            {
                items.Add(new TableItem(found.Table, found.Box, line.PageIndex) { Key = line.Key });
                i += found.LineCount - 1;
                continue;
            }
            if (SideBySide(lines, i) is { } blocks)
            {
                items.Add(new TableItem(blocks.Table, blocks.Box, line.PageIndex) { Key = line.Key });
                i += blocks.LineCount - 1;
                continue;
            }
            if (items.LastOrDefault() is Paragraph paragraph && Joins(paragraph, line, lineGap)) paragraph.Lines.Add(line);
            else items.Add(new Paragraph(line));
        }
        return items;
    }

    /// <summary>
    /// Whether <paramref name="next"/> carries on <paramref name="paragraph"/>. <paramref name="lineGap"/> is the usual
    /// gap between the lines of a paragraph in this document, so text set with open line spacing still joins up.
    /// </summary>
    static bool Joins(Paragraph paragraph, Line next, double lineGap)
    {
        var previous = paragraph.Lines[^1];
        if (previous.IsContents || next.IsContents || previous.Segments.Count > 1 || next.Segments.Count > 1) return false;
        if (previous.Level != next.Level || Math.Abs(previous.Size - next.Size) > 0.6 || previous.Frame != next.Frame || previous.Shading != next.Shading) return false;
        double size = previous.Size;
        if (next.Box.Top < previous.Box.Top + 0.3 * size) return false; // not below it: another column or a jump back
        if (next.Box.Top - previous.Box.Bottom > lineGap + 0.4 * size) return false; // a gap between paragraphs
        if (previous.Level > 0) return true; // a heading over two lines
        if (MarkerStart().IsMatch(next.Text)) return false;
        if (paragraph.Marker is { } marker)
        {
            // A list item's later lines line up with its text, or with its marker.
            bool underText = Math.Abs(next.Box.Left - marker.TextLeft) <= 0.75 * size;
            bool underMarker = Math.Abs(next.Box.Left - paragraph.Lines[0].Box.Left) <= 0.75 * size;
            if (!underText && !underMarker) return false;
        }
        else if (next.Box.Left - previous.Box.Left > size) return false; // the first line of a new, indented paragraph
        bool endsSentence = previous.Text.TrimEnd() is { Length: > 0 } text && text[^1] is '.' or ':' or '!' or '?';
        if (endsSentence && previous.Box.Right < next.Frame.Right - 3 * size) return false; // a short last line
        return !BrokenByHand(previous, next, next.Frame.Right);
    }

    /// <summary>
    /// Whether <paramref name="previous"/> was ended by hand, as the lines of an address or a signature are: both lines
    /// are short, and the first word of <paramref name="next"/> would have fitted on the first with room to spare.
    /// </summary>
    static bool BrokenByHand(Line previous, Line next, double right)
    {
        if (previous.Text.TrimEnd() is { Length: > 0 } text && text[^1] is '-' or '\u00AD' or '\u0002' or '\uFFFE') return false; // a word split over the lines
        double half = (right - next.Frame.Left) / 2;
        if (previous.Box.Width > half || next.Box.Width > half) return false;
        var first = next.Chars.TakeWhile(c => c.HasBox && c.Char != ' ').ToList();
        if (first.Count == 0) return false;
        double word = first[^1].Box.Right - first[0].Box.Left, space = 0.3 * previous.Size;
        return previous.Box.Right + space + word < right - previous.Size;
    }

    /// <summary>
    /// Two blocks of short lines side by side, like the recipient's address on the left of a letter and the sender's on
    /// the right, starting at <paramref name="start"/>: a table of one row with no rules, a cell for each block, so each
    /// keeps its lines and they sit level. Null unless both blocks have two lines or more and run alongside each other.
    /// </summary>
    static (ReportTable Table, ViewRect Box, int LineCount)? SideBySide(List<Line> lines, int start)
    {
        var first = lines[start];
        var (frameLeft, frameRight) = first.Frame;
        double width = frameRight - frameLeft, middle = (frameLeft + frameRight) / 2;
        bool Short(Line line) => !line.IsContents && line.Level == 0 && line.Segments.Count == 1 && line.Box.Width < 0.45 * width
            && line.Frame == first.Frame && (line.Box.Right < middle || line.Box.Left > middle);
        if (!Short(first)) return null;
        var left = new List<Line>();
        var right = new List<Line>();
        double bottom = first.Box.Top;
        int end = start;
        for (; end < lines.Count && Short(lines[end]); end++)
        {
            var line = lines[end];
            var side = line.Box.Right < middle ? left : right;
            double gap = line.Box.Top - (side.Count > 0 ? side[^1].Box.Bottom : bottom);
            if (line.Box.Top - bottom > 1.5 * line.Size || gap > 1.5 * line.Size) break;
            side.Add(line);
            bottom = Math.Max(bottom, line.Box.Bottom);
        }
        if (left.Count < 2 || right.Count < 2) return null;
        double Top(List<Line> side) => side[0].Box.Top;
        double Bottom(List<Line> side) => side.Max(line => line.Box.Bottom);
        double overlap = Math.Min(Bottom(left), Bottom(right)) - Math.Max(Top(left), Top(right));
        if (overlap < 0.5 * Math.Min(Bottom(left) - Top(left), Bottom(right) - Top(right))) return null;

        // The right block's cell ends at the right edge of its text, so right-aligned lines stay right-aligned.
        double rightEdge = right.Max(line => line.Box.Right) + RuleTolerance;
        // Each line of an address block is a line of its own, so it becomes a paragraph of its own.
        List<ReportParagraph> Cell(List<Line> side, double from, double to) =>
            [.. side.SelectMany(line => CellParagraphs([.. line.Characters.Where(c => c.HasBox)], (from - RuleTolerance, to), first.PageIndex))];
        var cells = new List<ReportCell> { new(Cell(left, frameLeft, middle)), new(Cell(right, middle, rightEdge)) };
        var box = new ViewRect(frameLeft, Math.Min(Top(left), Top(right)), rightEdge, Math.Max(Bottom(left), Bottom(right)));
        return (new ReportTable([cells], [middle - frameLeft, rightEdge - middle]) { Borderless = true }, box, end - start);
    }

    /// <summary>Whether the last paragraph of a page carries on as the first of the next: same style, and no sentence end.</summary>
    static bool RunsOnOverPage(Paragraph last, Paragraph first)
    {
        if (last.Level != 0 || first.Level != 0 || last.IsContents || first.IsContents || first.Marker != null) return false;
        var (end, start) = (last.Lines[^1], first.Lines[0]);
        if (start.Segments.Count > 1 || end.Segments.Count > 1 || Math.Abs(end.Size - start.Size) > 0.6) return false;
        return end.Text.TrimEnd() is { Length: > 0 } text && text[^1] is not ('.' or ':' or '!' or '?' or ';');
    }

    /// <summary>
    /// The usual gap, in points, between a line that runs to the right edge of its text and the line under it in the same
    /// style: lines that wrap, so inside a paragraph whatever the paragraphs' spacing. The most common, to half a point.
    /// </summary>
    static double TypicalLineGap(IEnumerable<List<Line>> pages)
    {
        var gaps = new List<double>();
        foreach (var lines in pages)
            for (int i = 1; i < lines.Count; i++)
            {
                var (above, below) = (lines[i - 1], lines[i]);
                if (above.Level != 0 || below.Level != 0 || above.Segments.Count > 1 || below.Segments.Count > 1 || above.Frame != below.Frame
                    || Math.Abs(above.Size - below.Size) > 0.6 || above.Box.Right < above.Frame.Right - 3 * above.Size) continue;
                double gap = below.Box.Top - above.Box.Bottom;
                if (gap > -0.3 * above.Size && gap < 1.5 * above.Size) gaps.Add(Math.Max(0, Math.Round(gap * 2) / 2));
            }
        return gaps.Count < 3 ? 0 : gaps.GroupBy(gap => gap).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).First().Key;
    }

    /// <summary>The distance from the top of one line to the next in these lines, in points, when they are two or more on one page.</summary>
    static double? LinePitch(List<Line> lines)
    {
        var pitches = Enumerable.Range(1, Math.Max(0, lines.Count - 1)).Where(i => lines[i].PageIndex == lines[i - 1].PageIndex)
            .Select(i => lines[i].Box.Top - lines[i - 1].Box.Top).Where(pitch => pitch > 0).Order().ToList();
        return pitches.Count == 0 ? null : Math.Round(pitches[pitches.Count / 2] * 20) / 20;
    }

    /// <summary>The usual gap between the lines of a paragraph, and the line pitch as a multiple of the font size.</summary>
    static (double Gap, double Pitch) LineGaps(List<Item> items)
    {
        var gaps = new List<double>();
        var pitches = new List<double>();
        foreach (var paragraph in items.OfType<Paragraph>().Where(paragraph => paragraph.Level == 0))
            for (int i = 1; i < paragraph.Lines.Count; i++)
            {
                var (above, below) = (paragraph.Lines[i - 1], paragraph.Lines[i]);
                if (above.PageIndex != below.PageIndex) continue;
                gaps.Add(below.Box.Top - above.Box.Bottom);
                pitches.Add((below.Box.Top - above.Box.Top) / above.Size);
            }
        static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
        return gaps.Count == 0 ? (0, SingleSpacing) : (Math.Max(0, Median(gaps)), Median(pitches));
    }

    // ---- Paragraph properties -----------------------------------------------------------------------------------

    /// <summary>The paragraph's text and look. <paramref name="pitch"/> is the document's line pitch as a multiple of the font size.</summary>
    static ReportParagraph ToParagraph(Paragraph paragraph, double textWidth, double spaceBefore, double pitch)
    {
        var first = paragraph.Lines[0];
        double? linePitch = LinePitch(paragraph.Lines) is { } own && Math.Abs(own - pitch * paragraph.Lines.Max(line => line.Size)) > 0.5 ? own : null;
        double left = first.Frame.Left;
        if (paragraph.IsContents)
            return new ReportParagraph(0, ContentsRuns(first))
            {
                LeftIndent = Snap(first.Box.Left - left),
                SpaceBefore = spaceBefore,
                IsContentsEntry = true,
                TabStops = [new ReportTabStop(textWidth, ReportTabKind.Right, DotLeader: true)],
            };

        var alignment = Alignment(paragraph.Lines);
        double leftIndent = 0, firstLineIndent = 0;
        if (paragraph.Marker is { } marker)
        {
            leftIndent = marker.TextLeft - left;
            firstLineIndent = -(marker.TextLeft - first.Box.Left);
        }
        else if (alignment is ReportAlignment.Left or ReportAlignment.Justify)
        {
            double rest = paragraph.Lines.Count > 1 ? paragraph.Lines.Skip(1).Min(line => line.Box.Left) : first.Box.Left;
            leftIndent = rest - left;
            firstLineIndent = first.Box.Left - rest;
        }
        return new ReportParagraph(paragraph.Level, Runs(paragraph.Lines, paragraph.Marker?.Length ?? 0))
        {
            Alignment = alignment,
            LeftIndent = Math.Max(0, Snap(leftIndent)),
            FirstLineIndent = Snap(firstLineIndent),
            SpaceBefore = spaceBefore,
            Shading = first.Shading,
            LinePitch = linePitch,
            List = paragraph.Marker is { } listMarker ? new ReportList(listMarker.Format, listMarker.Pattern, 0, listMarker.Number, false) : null,
        };
    }

    static double Snap(double points) => Math.Abs(points) < 3 ? 0 : Math.Round(points * 2) / 2;

    /// <summary>Centred, right-aligned or justified, from where the lines start and end in their frame.</summary>
    static ReportAlignment Alignment(List<Line> lines)
    {
        var first = lines[0];
        var (left, right) = first.Frame;
        double size = first.Size, middle = (left + right) / 2;
        if (lines.All(line => Math.Abs((line.Box.Left + line.Box.Right) / 2 - middle) < size) && first.Box.Left > left + 2 * size)
            return ReportAlignment.Centre;
        if (lines.All(line => Math.Abs(line.Box.Right - right) < 1.5) && first.Box.Left > left + (right - left) * 0.25)
            return ReportAlignment.Right;
        if (lines.Count >= 3 && lines.Take(lines.Count - 1).All(line => Math.Abs(line.Box.Right - right) < 1.5))
            return ReportAlignment.Justify;
        return ReportAlignment.Left;
    }

    // ---- Lists --------------------------------------------------------------------------------------------------

    /// <summary>A list marker: a bullet, or a number, letter or roman numeral with a stop or brackets, or set apart from its text by a tab.</summary>
    sealed record ListMarker(string Format, string Pattern, int Number, int Length, double TextLeft);

    [GeneratedRegex(@"^\s*([•·▪◦‣○■□●\-–—*]|\(?\d{1,3}(\.\d{1,3})*[.)]|\(?[a-z][.)]|\(?[ivx]{1,4}\))\s")]
    private static partial Regex MarkerStart();

    [GeneratedRegex(@"^(?:(?<bullet>[•·▪◦‣○■□●\-–—*])|\((?<number>\d{1,3})\)|(?<number>\d{1,3})(?<close>[.)])|\((?<roman>[ivx]{1,4})\)|(?<roman>[ivx]{1,4})\)|\((?<letter>[a-z])\)|(?<letter>[a-z])(?<close>[.)])|(?<number>\d{1,3})(?<close>)(?=\t)|(?<letter>[a-z])(?<close>)(?=\t))\s+")]
    private static partial Regex ListMarkerPattern();

    [GeneratedRegex(@"^(?:(?<number>\d{1,3})(?<close>)|(?<letter>[a-z])(?<close>))\s+")]
    private static partial Regex BareMarkerPattern();

    static ListMarker? ParseMarker(Line line)
    {
        var match = ListMarkerPattern().Match(line.Text);
        if (!match.Success)
        {
            // A bare number or letter counts when it stands well apart from its text, wider than a space.
            match = BareMarkerPattern().Match(line.Text);
            if (!match.Success) return null;
            int markerEnd = match.Groups["number"].Success ? match.Groups["number"].Length : 1;
            int next = line.Chars.FindIndex(markerEnd, c => c.HasBox);
            if (next < 0 || line.Chars[next].Box.Left - line.Chars[markerEnd - 1].Box.Right < 0.6 * line.Size) return null;
        }
        int textStart = line.Chars.FindIndex(match.Length, c => c.HasBox);
        if (textStart < 0) return null;
        double textLeft = line.Chars[textStart].Box.Left;
        bool parenthesised = match.Value.StartsWith('(');
        string Pattern(string close) => parenthesised ? "(%1)" : "%1" + close;
        if (match.Groups["bullet"].Success) return new ListMarker("bullet", "•", 1, match.Length, textLeft);
        if (match.Groups["number"].Success)
            return new ListMarker("decimal", Pattern(match.Groups["close"].Value), int.Parse(match.Groups["number"].Value), match.Length, textLeft);
        if (match.Groups["roman"].Success)
            return new ListMarker("lowerRoman", Pattern(")"), RomanValue(match.Groups["roman"].Value), match.Length, textLeft);
        string letter = match.Groups["letter"].Value;
        return new ListMarker("lowerLetter", Pattern(match.Groups["close"].Value), letter[0] - 'a' + 1, match.Length, textLeft);
    }

    static int RomanValue(string roman)
    {
        static int Value(char c) => c switch { 'i' => 1, 'v' => 5, 'x' => 10, 'l' => 50, _ => 100 };
        int total = 0;
        for (int i = 0; i < roman.Length; i++)
        {
            int value = Value(roman[i]);
            total += i + 1 < roman.Length && value < Value(roman[i + 1]) ? -value : value;
        }
        return Math.Max(1, total);
    }

    /// <summary>
    /// List levels from how far in each marker sits, among the items of one list (list items in a row), and where the
    /// numbering starts again: a new list, a deeper level, another style, or a number not following on.
    /// </summary>
    static void SetListLevels(List<ReportBlock> blocks, Dictionary<ReportParagraph, double> markerLefts)
    {
        for (int start = 0; start < blocks.Count; start++)
        {
            if (blocks[start] is not ReportParagraph { List: not null }) continue;
            int end = start;
            while (end + 1 < blocks.Count && blocks[end + 1] is ReportParagraph { List: not null }) end++;
            var listLefts = Enumerable.Range(start, end - start + 1).Select(i => markerLefts.GetValueOrDefault((ReportParagraph)blocks[i])).ToList();
            var levels = new List<double>();
            foreach (var left in listLefts.Order())
                if (levels.Count == 0 || left - levels[^1] > 4) levels.Add(left);

            var lastAtLevel = new Dictionary<int, ReportList>();
            int previousLevel = -1;
            for (int i = start; i <= end; i++)
            {
                var paragraph = (ReportParagraph)blocks[i];
                double markerLeft = listLefts[i - start];
                int level = Math.Min(8, Math.Max(0, levels.FindLastIndex(left => left <= markerLeft + 4)));
                var list = paragraph.List! with { Level = level };
                bool restart = level > previousLevel || !lastAtLevel.TryGetValue(level, out var before)
                    || before.Format != list.Format || before.Pattern != list.Pattern || (list.Format != "bullet" && list.Number <= before.Number);
                list = list with { Restart = restart };
                foreach (var deeper in lastAtLevel.Keys.Where(key => key > level).ToList()) lastAtLevel.Remove(deeper);
                lastAtLevel[level] = list;
                previousLevel = level;
                blocks[i] = paragraph with { List = list };
            }
            start = end;
        }
    }

    // ---- Contents -----------------------------------------------------------------------------------------------

    /// <summary>A contents line: a title, at least three leader dots, a page number.</summary>
    [GeneratedRegex(@"^(?<title>.*?[^.\s·…])\s*(?:[.·…]\s*){3,}(?<page>\d{1,4}|[ivxlc]{1,6})\s*$")]
    private static partial Regex ContentsPattern();

    static List<TextRun> ContentsRuns(Line line)
    {
        var match = ContentsPattern().Match(line.Text);
        var title = match.Groups["title"];
        var page = match.Groups["page"];
        var characters = line.Chars.GetRange(0, title.Length);
        characters.Add(characters[^1] with { Char = '\t', Box = default });
        characters.AddRange(line.Chars.GetRange(page.Index, page.Length));
        return RunsOf(characters);
    }

    // ---- Runs ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// The lines' text as runs of one style, less the first <paramref name="skip"/> characters (a list marker). Lines
    /// are joined with a space, or straight on after a hyphen that splits a word.
    /// </summary>
    static List<TextRun> Runs(List<Line> lines, int skip = 0)
    {
        var characters = new List<StyledCharacter>();
        foreach (var line in lines)
        {
            var chars = characters.Count == 0 && skip > 0 ? line.Chars.Skip(skip).SkipWhile(c => !c.HasBox).ToList() : line.Chars;
            if (chars.Count == 0) continue;
            if (characters.Count > 0)
            {
                var last = characters[^1];
                char next = chars[0].Char;
                bool splitWord = last.Char is '-' or '­' && characters.Count >= 2 && char.IsLetter(characters[^2].Char) && char.IsLower(next);
                if (splitWord) characters.RemoveAt(characters.Count - 1);
                else if (last.Char is '￾' or '\u0002') characters.RemoveAt(characters.Count - 1); // PDFium's mark for a soft hyphen
                else characters.Add(last with { Char = ' ', Box = default });
            }
            characters.AddRange(chars);
        }
        return RunsOf(characters);
    }

    /// <summary>
    /// Characters grouped into runs of one style, with the spacing between their letters. Spaces between styles go in the
    /// plainer run, and out of a highlight.
    /// </summary>
    internal static List<TextRun> RunsOf(List<StyledCharacter> characters)
    {
        var runs = new List<TextRun>();
        var text = new System.Text.StringBuilder();
        var runCharacters = new List<StyledCharacter>();
        StyledCharacter? style = null;
        void EndRun()
        {
            if (text.Length > 0 && style is { } s)
                runs.Add(new TextRun(text.ToString(), s.Bold, s.Italic, s.FontSize, s.Font, s.Colour, Shading: s.Background, CharacterSpacing: LetterSpacing(runCharacters)));
            text.Clear();
            runCharacters.Clear();
        }
        foreach (var character in characters)
        {
            char c = character.Char;
            if (c is '￾' or '￿' or '­' || (char.IsControl(c) && c != '\t')) continue;
            if (character.HasBox)
            {
                if (style is { } s && (s.Bold != character.Bold || s.Italic != character.Italic || s.FontSize != character.FontSize
                    || s.Font != character.Font || s.Colour != character.Colour || s.Background != character.Background))
                {
                    // Spaces before a change of style go with the plainer side, so "in good condition" has "good" italic, not "good ".
                    int spaces = text.Length - text.ToString().TrimEnd(' ').Length;
                    bool spacesGoNext = s.Bold || s.Italic || s.Background != null;
                    if (spacesGoNext) text.Length -= spaces;
                    EndRun();
                    if (spacesGoNext) text.Append(' ', spaces);
                }
                style = character;
            }
            else if (c == '\t' && style is { Background: not null } highlighted)
            {
                // A tab moves on to the next part of the line: a highlight on the text before it stops there.
                EndRun();
                style = highlighted with { Background = null };
            }
            text.Append(c);
            runCharacters.Add(character);
        }
        EndRun();
        if (runs.Count > 0) runs[^1] = runs[^1] with { Text = runs[^1].Text.TrimEnd() };
        return runs;
    }

    // ---- Page setup ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Margins around the text, tables and pictures on the pages, between a quarter of an inch and an inch and a half,
    /// the bottom one less a line's worth so the lowest line fits, and at most half an inch.
    /// </summary>
    static ReportMargins Margins(List<List<Line>> linesByPage, List<List<ViewRect>> objectsByPage, IReadOnlyList<ReportPage> pages)
    {
        var boxes = linesByPage.SelectMany(lines => lines.Select(line => (Page: line.PageIndex, line.Box)))
            .Concat(objectsByPage.SelectMany((boxes, page) => boxes.Select(box => (Page: page, Box: box)))).ToList();
        if (boxes.Count == 0) return new ReportMargins(72, 72, 72, 72);
        static double Clamp(double value) => Math.Clamp(Math.Round(value), 18, 108);
        // Room below the lowest text for the space Word gives a line below its letters, so the last line still fits.
        double slack = linesByPage.SelectMany(lines => lines).GroupBy(line => line.Size).MaxBy(group => group.Count())?.Key ?? 0;
        return new ReportMargins(
            Clamp(boxes.Min(item => item.Box.Left)),
            Clamp(boxes.Min(item => item.Box.Top)),
            // The right margin from the text alone: a picture or table wider than the text is made to fit.
            Clamp(linesByPage.SelectMany(lines => lines).Select(line => pages[line.PageIndex].Width - line.Box.Right).DefaultIfEmpty(72).Min()),
            // Each PDF page starts a Word page, so the bottom margin is only room to spare: no more than half an inch, so a
            // line that wraps once more in Word than in the PDF still fits on its page. Word keeps the text above a footer.
            Clamp(Math.Min(36, boxes.Min(item => pages[item.Page].Height - item.Box.Bottom) - slack)));
    }
}
