namespace PurpleStreamPDF.Core;

public static partial class ReportLayout
{
    /// <summary>
    /// A page's lines in reading order. With two columns of text side by side, the left column is read down before the
    /// right, between the lines that run across both (a title over the columns, a wide table).
    /// </summary>
    sealed class Flow
    {
        /// <summary>The narrowest gap between columns, in points.</summary>
        const double MinGutter = 8;

        /// <summary>Lines in each column it takes to call a page two columns.</summary>
        const int MinColumnLines = 4;

        double _gutterLeft, _gutterRight;
        List<double> _fullWidthTops = [];

        public List<Line> Lines { get; private set; } = [];
        bool HasColumns => _gutterRight > _gutterLeft;

        /// <summary>Where something with this box comes in the reading order: section between lines across the page, column, top.</summary>
        public (int Section, int Column, double Top) Key(ViewRect box)
        {
            if (!HasColumns) return (0, 0, box.Top);
            bool across = box.Left < _gutterLeft - 1 && box.Right > _gutterRight + 1;
            int above = _fullWidthTops.Count(top => top < box.Top - 0.5);
            if (across) return (2 * above + 1, 0, box.Top);
            return (2 * above, (box.Left + box.Right) / 2 > (_gutterLeft + _gutterRight) / 2 ? 1 : 0, box.Top);
        }

        public static Flow Of(List<Line> lines)
        {
            var flow = new Flow();
            if (lines.Count == 0) return flow;
            double textLeft = lines.Min(line => line.Box.Left), textRight = lines.Max(line => line.Box.Right);
            double singleRight = lines.Where(line => line.Segments.Count == 1).Select(line => line.Box.Right).DefaultIfEmpty(textRight).Max();

            if (FindGutter(lines, textLeft, textRight) is { } gutter)
            {
                (flow._gutterLeft, flow._gutterRight) = gutter;
                flow.Lines = flow.SplitAtGutter(lines);
                flow._fullWidthTops = flow.Lines.Where(flow.IsAcross).Select(line => line.Box.Top).Order().ToList();
                foreach (var line in flow.Lines) line.Key = flow.Key(line.Box);
                flow.Lines = [.. flow.Lines.OrderBy(line => line.Key.Section).ThenBy(line => line.Key.Column).ThenBy(line => line.Key.Top)];
                var leftColumn = flow.Lines.Where(line => !flow.IsAcross(line) && line.Key.Column == 0).ToList();
                var rightColumn = flow.Lines.Where(line => !flow.IsAcross(line) && line.Key.Column == 1).ToList();
                (double, double) FrameOf(List<Line> column) => column.Count == 0 ? (textLeft, textRight)
                    : (column.Min(line => line.Box.Left), column.Where(line => line.Segments.Count == 1).Select(line => line.Box.Right).DefaultIfEmpty(column.Max(line => line.Box.Right)).Max());
                var (leftFrame, rightFrame) = (FrameOf(leftColumn), FrameOf(rightColumn));
                foreach (var line in flow.Lines)
                    line.Frame = flow.IsAcross(line) ? (textLeft, singleRight) : line.Key.Column == 0 ? leftFrame : rightFrame;
                return flow;
            }

            flow.Lines = lines = TopDown(lines);
            foreach (var line in lines)
            {
                line.Frame = (textLeft, singleRight);
                line.Key = (0, 0, line.Box.Top);
            }
            return flow;
        }

        bool IsAcross(Line line) => line.Segments.Any(segment => Span(segment) is var (left, right) && left < _gutterLeft - 1 && right > _gutterRight + 1);

        /// <summary>
        /// A gap down the middle half of the text that no part of a line crosses (parts as wide as most of the page,
        /// like a title over both columns, aside), with parts of running text on both sides of it.
        /// </summary>
        static (double Left, double Right)? FindGutter(List<Line> lines, double textLeft, double textRight)
        {
            double width = textRight - textLeft;
            if (width < 150) return null;
            var parts = lines.SelectMany(line => line.Segments).Select(Span).Where(span => span.Right - span.Left < 0.6 * width).ToList();
            var covered = new bool[(int)Math.Ceiling(width) + 1];
            foreach (var (left, right) in parts)
                for (int x = Math.Max(0, (int)Math.Floor(left - textLeft)); x <= Math.Min(covered.Length - 1, (int)Math.Ceiling(right - textLeft)); x++)
                    covered[x] = true;
            int from = (int)(width * 0.25), to = (int)(width * 0.75);
            (int Start, int Length) best = (0, 0);
            for (int x = from, start = -1; x <= to + 1; x++)
            {
                bool open = x <= to && !covered[x];
                if (open && start < 0) start = x;
                if (!open && start >= 0)
                {
                    if (x - start > best.Length) best = (start, x - start);
                    start = -1;
                }
            }
            if (best.Length < MinGutter) return null;
            double gutterLeft = textLeft + best.Start, gutterRight = textLeft + best.Start + best.Length;
            // Running text on both sides, not a table's short cells.
            int leftParts = parts.Count(span => span.Right <= gutterLeft + 1 && span.Right - span.Left >= 0.25 * width);
            int rightParts = parts.Count(span => span.Left >= gutterRight - 1 && span.Right - span.Left >= 0.25 * width);
            return leftParts >= MinColumnLines && rightParts >= MinColumnLines ? (gutterLeft, gutterRight) : null;
        }

        /// <summary>The lines, with any that PDFium read across both columns split into a line for each.</summary>
        List<Line> SplitAtGutter(List<Line> lines)
        {
            double middle = (_gutterLeft + _gutterRight) / 2;
            var result = new List<Line>();
            foreach (var line in lines)
            {
                bool hasLeft = line.Characters.Any(c => c.HasBox && c.Box.Right < middle), hasRight = line.Characters.Any(c => c.HasBox && c.Box.Left > middle);
                if (IsAcross(line) || !hasLeft || !hasRight)
                {
                    result.Add(line);
                    continue;
                }
                int split = line.Characters.FindIndex(c => c.HasBox && c.Box.Left > middle);
                var (left, right) = (line.Characters.GetRange(0, split), line.Characters.GetRange(split, line.Characters.Count - split));
                foreach (var part in new[] { left, right })
                {
                    var trimmed = Trimmed(part);
                    if (trimmed.Count > 0) result.Add(new Line(line.PageIndex, trimmed) { Level = line.Level, IsContents = line.IsContents });
                }
            }
            return result;
        }
    }

    /// <summary>
    /// The lines in PDFium's order, but with any line that sits wholly above lines read before it moved up before them:
    /// PDFium follows the order the page was written in, and some writers put the footer or a heading on a bar first.
    /// </summary>
    static List<Line> TopDown(List<Line> lines)
    {
        var result = new List<Line>(lines.Count);
        foreach (var line in lines)
        {
            int at = result.Count;
            while (at > 0 && result[at - 1].Box.Top >= line.Box.Bottom - 0.5) at--;
            result.Insert(at, line);
        }
        return result;
    }

    static (double Left, double Right) Span(List<StyledCharacter> segment) =>
        (segment.Where(c => c.HasBox).Min(c => c.Box.Left), segment.Where(c => c.HasBox).Max(c => c.Box.Right));
}
