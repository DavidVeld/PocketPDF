namespace PurpleStreamPDF.Core;

public static partial class ReportLayout
{
    /// <summary>A page with fewer lines than this is not judged free: too little to tell.</summary>
    const int MinFreePageLines = 6;

    /// <summary>
    /// Whether the page is laid out freely, like an organisation chart or a diagram, rather than as running text: its
    /// lines are short and scattered over the page, not lined up at a margin or two. Such a page goes into the Word file
    /// as text boxes where its text sits, because flowed as paragraphs it falls apart.
    /// </summary>
    static bool IsFreePage(List<Line> lines, double pageWidth)
    {
        var parts = lines.SelectMany(line => line.Segments.Select(PartBox)).ToList();
        if (parts.Count < MinFreePageLines) return false;
        double textLeft = parts.Min(part => part.Left), textRight = parts.Max(part => part.Right), width = textRight - textLeft;
        if (width < pageWidth / 3) return false;
        // Running text has long lines; a chart's are names and titles.
        int longParts = parts.Count(part => part.Width > 0.4 * width);
        if (longParts > 0.15 * parts.Count) return false;
        // Running text, lists and tables line up at a few left edges; a chart's boxes are centred all over the page.
        var lefts = parts.GroupBy(part => Math.Round(part.Left / 3)).Select(group => group.Count()).OrderDescending().ToList();
        int lined = lefts.Take(2).Sum();
        return lined < 0.4 * parts.Count;
    }

    static ViewRect PartBox(List<StyledCharacter> part) => ViewRect.Around(part.Where(c => c.HasBox).SelectMany(c => c.Box.Corners()));

    /// <summary>
    /// A freely laid out page as it is: lines that sit under each other, lined up at the left, right or middle, go in
    /// one text box; each other piece of text in a box of its own. Its lines and shapes and its pictures keep their places.
    /// </summary>
    static ReportFreePage FreePage(ReportPage page, int pageIndex)
    {
        var figures = page.Images.Where(image => image.IsFigure).Select(image => image.Box).ToList();
        bool UnderFigure(ViewRect box) => figures.Any(figure => Contains(figure, box));
        var images = page.Images.Where(image => image.IsFigure || !UnderFigure(image.Box)).ToList();
        var shapes = page.PathList.Where(path => !UnderFigure(path.Box)).ToList();
        var characters = page.Characters.Where(c => !c.HasBox || !UnderFigure(c.Box)).ToList();

        var parts = SplitLines(characters, pageIndex)
            .SelectMany(line => line.Segments.Select(segment => (Box: PartBox(segment), Characters: segment, line.Size)))
            .OrderBy(part => part.Box.Top).ThenBy(part => part.Box.Left).ToList();
        var blocks = new List<List<(ViewRect Box, List<StyledCharacter> Characters, double Size)>>();
        foreach (var part in parts)
        {
            var block = blocks.FirstOrDefault(block =>
            {
                var last = block[^1];
                double gap = part.Box.Top - last.Box.Bottom;
                if (gap < -0.25 * part.Size || gap > 0.7 * Math.Max(part.Size, last.Size)) return false;
                double middle = (part.Box.Left + part.Box.Right) / 2, lastMiddle = (last.Box.Left + last.Box.Right) / 2;
                return Math.Abs(middle - lastMiddle) <= 3 || Math.Abs(part.Box.Left - last.Box.Left) <= 2 || Math.Abs(part.Box.Right - last.Box.Right) <= 2;
            });
            if (block != null) block.Add(part);
            else blocks.Add([part]);
        }

        var boxes = new List<ReportTextBox>();
        foreach (var block in blocks)
        {
            var box = ViewRect.Around(block.SelectMany(part => part.Box.Corners()));
            var alignment = ReportAlignment.Left;
            if (block.Count > 1)
            {
                bool SameAll(Func<ViewRect, double> edge, double tolerance) => block.All(part => Math.Abs(edge(part.Box) - edge(block[0].Box)) <= tolerance);
                if (!SameAll(part => part.Left, 2) && SameAll(part => (part.Left + part.Right) / 2, 3)) alignment = ReportAlignment.Centre;
                else if (!SameAll(part => part.Left, 2) && SameAll(part => part.Right, 2)) alignment = ReportAlignment.Right;
            }
            double height = block[0].Box.Height;
            var pitches = block.Skip(1).Select((part, i) => part.Box.Top - block[i].Box.Top).Order().ToList();
            double pitch = Math.Round((pitches.Count > 0 ? pitches[pitches.Count / 2] : height) * 20) / 20;
            // Word puts a line's spare height above its text, so a box with lines further apart than they are high starts higher.
            double top = box.Top - Math.Max(0, pitch - height);
            // Word's font may set the text a little wider: room to the side the text grows into, so it never wraps.
            double room = 0.2 * box.Width + block.Max(part => part.Size);
            var (left, right) = alignment switch
            {
                ReportAlignment.Centre => (box.Left - room / 2, box.Right + room / 2),
                ReportAlignment.Right => (box.Left - room, box.Right),
                _ => (box.Left, box.Right + room),
            };
            var frame = new ViewRect(Math.Max(0, left), top, Math.Min(page.Width, right), top + pitch * block.Count);
            var paragraphs = block.Select(part => new ReportParagraph(0, RunsOf(part.Characters)) { Alignment = alignment }).ToList();
            boxes.Add(new ReportTextBox(frame, paragraphs, pitch));
        }
        return new ReportFreePage(page.Width, page.Height, boxes, images, shapes);
    }

    sealed class FreePageItem(ReportFreePage page, int pageIndex) : Item(pageIndex)
    {
        public ReportFreePage Page { get; } = page;
        public override double Top => 0;
        public override double Bottom => Page.Height;
    }
}
