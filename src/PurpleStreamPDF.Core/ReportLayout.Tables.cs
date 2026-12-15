namespace PurpleStreamPDF.Core;

public static partial class ReportLayout
{
    /// <summary>Rules closer than this, in points, are the same rule or meet.</summary>
    const double RuleTolerance = 2;

    /// <summary>Shorter rules are left out: specks, ticks, bullets.</summary>
    const double MinRuleLength = 4;

    /// <summary>More rules than this on a page is a drawing, not tables: they are not searched for a grid.</summary>
    const int MaxRules = 4000;

    /// <summary>A straight rule across (<see cref="At"/> is its y) or down (its x), from one point to another along it.</summary>
    readonly record struct Rule(double At, double From, double To);

    /// <summary>
    /// Rules that cross into a grid: the column edges, the row edges, and the rules themselves for finding merged cells.
    /// Without <paramref name="HasRowRules"/> the grid is ruled only round the outside, and its rows come from shading.
    /// </summary>
    sealed record Grid(ViewRect Box, List<double> Xs, List<double> Ys, List<Rule> Across, List<Rule> Down, bool HasRowRules = true);

    // ---- Ruled tables -------------------------------------------------------------------------------------------

    /// <summary>
    /// Grids of crossing rules with at least two columns, from thin lines and the straight edges of outlined shapes. A grid
    /// ruled only across its top and bottom gets its rows from where the rules down it stop and start (some writers draw
    /// them a row at a time) and from the edges of the shading of its rows.
    /// </summary>
    static List<Grid> FindGrids(IReadOnlyList<ReportPath> paths)
    {
        var across = new List<Rule>();
        var down = new List<Rule>();
        foreach (var path in paths)
        {
            var box = path.Box;
            if (box.Width <= ReportPath.ThinSize && box.Height >= MinRuleLength) down.Add(new Rule((box.Left + box.Right) / 2, box.Top, box.Bottom));
            else if (box.Height <= ReportPath.ThinSize && box.Width >= MinRuleLength) across.Add(new Rule((box.Top + box.Bottom) / 2, box.Left, box.Right));
            else if (path.Stroked)
                foreach (var segment in path.Segments)
                {
                    if (segment.IsHorizontal && Math.Abs(segment.A.X - segment.B.X) >= MinRuleLength)
                        across.Add(new Rule((segment.A.Y + segment.B.Y) / 2, Math.Min(segment.A.X, segment.B.X), Math.Max(segment.A.X, segment.B.X)));
                    else if (segment.IsVertical && Math.Abs(segment.A.Y - segment.B.Y) >= MinRuleLength)
                        down.Add(new Rule((segment.A.X + segment.B.X) / 2, Math.Min(segment.A.Y, segment.B.Y), Math.Max(segment.A.Y, segment.B.Y)));
                }
        }
        if (across.Count + down.Count > MaxRules) return [];
        var pieces = down.ToList();
        across = MergeRules(across);
        down = MergeRules(down);

        // Rules that cross or meet belong to the same grid.
        var parent = Enumerable.Range(0, across.Count + down.Count).ToArray();
        int Root(int i) => parent[i] == i ? i : parent[i] = Root(parent[i]);
        for (int a = 0; a < across.Count; a++)
            for (int d = 0; d < down.Count; d++)
            {
                var (h, v) = (across[a], down[d]);
                if (v.At >= h.From - RuleTolerance && v.At <= h.To + RuleTolerance && h.At >= v.From - RuleTolerance && h.At <= v.To + RuleTolerance)
                    parent[Root(a)] = Root(across.Count + d);
            }

        var grids = new List<Grid>();
        foreach (var group in Enumerable.Range(0, parent.Length).GroupBy(Root))
        {
            var groupAcross = group.Where(i => i < across.Count).Select(i => across[i]).ToList();
            var groupDown = group.Where(i => i >= across.Count).Select(i => down[i - across.Count]).ToList();
            if (groupAcross.Count < 2 || groupDown.Count < 2) continue;
            var xs = Cluster(groupDown.Select(rule => rule.At));
            var ys = Cluster(groupAcross.Select(rule => rule.At));
            if (xs.Count < 3 || ys.Count < 2) continue; // one column: a box round some text
            var box = new ViewRect(xs[0], ys[0], xs[^1], ys[^1]);
            bool hasRowRules = ys.Count > 2;
            if (!hasRowRules)
            {
                var rows = RowEdges(box, xs, pieces, paths);
                ys = Cluster(ys.Concat(rows));
                groupAcross = [.. groupAcross, .. rows.Select(y => new Rule(y, xs[0], xs[^1]))];
            }
            grids.Add(new Grid(box, xs, ys, groupAcross, groupDown, hasRowRules));
        }
        return grids;
    }

    /// <summary>
    /// Row edges inside a grid with no rules across it: the ends of the pieces of its rules down, and the top and bottom
    /// of shading that fills a cell from rule to rule (not a highlight on a word, nor a strip behind one line of a cell).
    /// </summary>
    static List<double> RowEdges(ViewRect box, List<double> xs, List<Rule> pieces, IReadOnlyList<ReportPath> paths)
    {
        var edges = pieces.Where(piece => xs.Any(x => Math.Abs(x - piece.At) <= RuleTolerance)).SelectMany(piece => new[] { piece.From, piece.To }).ToList();
        foreach (var path in paths)
        {
            if (!path.Filled || path.IsThin || !Inside(box.Inflate(RuleTolerance), path.Box)) continue;
            bool ruleToRule = xs.Any(x => Math.Abs(x - path.Box.Left) <= RuleTolerance) && xs.Any(x => Math.Abs(x - path.Box.Right) <= RuleTolerance);
            if (ruleToRule) edges.AddRange([path.Box.Top, path.Box.Bottom]);
        }
        return Cluster(edges.Where(y => y > box.Top + RuleTolerance && y < box.Bottom - RuleTolerance));
    }

    static double Overlap(ViewRect a, ViewRect b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));

    /// <summary>Rules on the same line that overlap or touch, as one.</summary>
    static List<Rule> MergeRules(List<Rule> rules)
    {
        var merged = new List<Rule>();
        foreach (var rule in rules.OrderBy(rule => Math.Round(rule.At / RuleTolerance)).ThenBy(rule => rule.From))
        {
            int at = merged.FindLastIndex(other => Math.Abs(other.At - rule.At) <= RuleTolerance && rule.From <= other.To + RuleTolerance);
            if (at >= 0) merged[at] = merged[at] with { To = Math.Max(merged[at].To, rule.To) };
            else merged.Add(rule);
        }
        return merged;
    }

    /// <summary>The values sorted, with those within the rule tolerance of the one before merged.</summary>
    static List<double> Cluster(IEnumerable<double> values)
    {
        var clustered = new List<double>();
        foreach (var value in values.Order())
            if (clustered.Count == 0 || value - clustered[^1] > RuleTolerance) clustered.Add(value);
        return clustered;
    }

    /// <summary>
    /// The grid as a table, with the characters inside it in its cells. A cell spans the columns between rules missing
    /// down its row, and carries on the cell above where the rule between them is missing. A cell is shaded with the
    /// fill that covers most of it. Null if too few cells have text: then the rules are a chart's grid or a frame, not a table.
    /// </summary>
    static ReportTable? RuledTable(Grid grid, List<StyledCharacter> characters, int pageIndex, List<ReportPath>? fills = null)
    {
        var (xs, ys) = (grid.Xs, grid.Ys);
        int rowCount = ys.Count - 1, columnCount = xs.Count - 1;
        bool DownRuleAt(double x, double y) => grid.Down.Any(rule => Math.Abs(rule.At - x) <= RuleTolerance && y >= rule.From - RuleTolerance && y <= rule.To + RuleTolerance);
        bool AcrossRuleAt(double y, double x) => grid.Across.Any(rule => Math.Abs(rule.At - y) <= RuleTolerance && x >= rule.From - RuleTolerance && x <= rule.To + RuleTolerance);

        // Cells: (row, first column, span), and the cell each carries on from, if any.
        var cells = new List<(int Row, int Column, int Span)>();
        var owner = new Dictionary<(int Row, int Column), (int Row, int Column)>();
        for (int row = 0; row < rowCount; row++)
        {
            double middle = (ys[row] + ys[row + 1]) / 2;
            for (int column = 0; column < columnCount;)
            {
                int span = 1;
                while (column + span < columnCount && !DownRuleAt(xs[column + span], middle)) span++;
                cells.Add((row, column, span));
                bool continues = row > 0 && cells.Contains((row - 1, column, span)) && !AcrossRuleAt(ys[row], (xs[column] + xs[column + span]) / 2);
                owner[(row, column)] = continues ? owner[(row - 1, column)] : (row, column);
                column += span;
            }
        }

        var contents = cells.ToDictionary(cell => (cell.Row, cell.Column), _ => new List<StyledCharacter>());
        foreach (var character in characters)
        {
            double x = (character.Box.Left + character.Box.Right) / 2, y = (character.Box.Top + character.Box.Bottom) / 2;
            int row = Math.Clamp(ys.FindLastIndex(edge => edge <= y), 0, rowCount - 1);
            int column = Math.Clamp(xs.FindLastIndex(edge => edge <= x), 0, columnCount - 1);
            var cell = cells.Last(c => c.Row == row && c.Column <= column);
            contents[owner[(cell.Row, cell.Column)]].Add(character);
        }
        int withText = contents.Values.Count(list => list.Count > 0);
        if (withText < 2 || withText * 4 < cells.Count) return null;

        var rows = new List<IReadOnlyList<ReportCell>>();
        for (int row = 0; row < rowCount; row++)
        {
            var rowCells = new List<ReportCell>();
            foreach (var (_, column, span) in cells.Where(cell => cell.Row == row))
            {
                bool continues = owner[(row, column)] != (row, column);
                var box = new ViewRect(xs[column], ys[row], xs[column + span], ys[row + 1]);
                uint? shading = fills?.Where(fill => Contains(fill.Box, box) && Overlap(fill.Box, box) >= 0.5 * box.Width * box.Height)
                    .MinBy(fill => fill.Box.Width * fill.Box.Height)?.FillColour;
                var inside = contents[(row, column)];
                // The cell's own shading is not a highlight on its text.
                var text = inside.Select(c => c.Background == shading ? c with { Background = null } : c).ToList();
                var paragraphs = continues ? [] : CellParagraphs(text, (xs[column], xs[column + span]), pageIndex);
                bool centred = false;
                if (!continues && text.Count > 0)
                {
                    double top = text.Min(c => c.Box.Top), bottom = text.Max(c => c.Box.Bottom), size = text.Max(c => c.FontSize);
                    centred = top - box.Top > 0.5 * size && Math.Abs((top + bottom) / 2 - (box.Top + box.Bottom) / 2) < 0.15 * box.Height;
                }
                rowCells.Add(new ReportCell(paragraphs, span, continues) { Shading = shading, CentredDown = centred });
            }
            rows.Add(rowCells);
        }
        // Every line in the cells at the pitch of the table's wrapped lines (or a little over its font size), so no row
        // grows in Word past its height on the page.
        var pitches = rows.SelectMany(row => row).SelectMany(cell => cell.Paragraphs).Select(paragraph => paragraph.LinePitch).OfType<double>().Order().ToList();
        double? tablePitch = pitches.Count > 0 ? pitches[pitches.Count / 2] : null;
        rows = rows.Select(row => (IReadOnlyList<ReportCell>)row.Select(cell => cell with
        {
            Paragraphs = cell.Paragraphs.Select(paragraph => paragraph.LinePitch != null ? paragraph
                : paragraph with { LinePitch = Math.Max(tablePitch ?? 0, Math.Round(1.2 * paragraph.Runs.Select(run => run.FontSize).DefaultIfEmpty(10).Max() * 20) / 20) }).ToList(),
        }).ToList()).ToList();
        return new ReportTable(rows, Enumerable.Range(0, columnCount).Select(column => xs[column + 1] - xs[column]).ToList())
        {
            RowHeights = Enumerable.Range(0, rowCount).Select(row => ys[row + 1] - ys[row]).ToList(),
            HasRowRules = grid.HasRowRules,
        };
    }

    /// <summary>A cell's characters as paragraphs, aligned in the cell.</summary>
    static List<ReportParagraph> CellParagraphs(List<StyledCharacter> characters, (double Left, double Right) cell, int pageIndex)
    {
        // Spaces PDFium put between the characters are gone with the reading order: put them back from the gaps.
        var ordered = new List<StyledCharacter>();
        foreach (var character in characters.OrderBy(c => Math.Round((c.Box.Top + c.Box.Bottom) / 2 / Math.Max(1, c.FontSize * 0.6))).ThenBy(c => c.Box.Left))
        {
            if (ordered.Count > 0 && ordered[^1] is var before && before.HasBox)
            {
                bool newLine = character.Box.Top >= before.Box.Bottom - 0.3 * before.FontSize || character.Box.Left < before.Box.Left;
                if (newLine) ordered.Add(before with { Char = '\n', Box = default });
                else if (character.Box.Left - before.Box.Right > 0.15 * character.FontSize && character.Char != ' ' && before.Char != ' ')
                    ordered.Add(before with { Char = ' ', Box = default });
            }
            ordered.Add(character);
        }
        var lines = SplitLines(ordered, pageIndex);
        // The gap between lines that wrap, as the closest two lines in the cell, so open line spacing still joins up.
        double lineGap = Math.Max(0, Enumerable.Range(1, Math.Max(0, lines.Count - 1)).Select(i => lines[i].Box.Top - lines[i - 1].Box.Bottom).DefaultIfEmpty(0).Min());
        var paragraphs = new List<List<Line>>();
        foreach (var line in lines)
        {
            line.Frame = (cell.Left + RuleTolerance, cell.Right - RuleTolerance);
            var last = paragraphs.LastOrDefault()?.LastOrDefault();
            bool joins = last != null && line.Box.Top - last.Box.Bottom <= lineGap + 0.4 * line.Size && Math.Abs(line.Size - last.Size) <= 0.6
                && !MarkerStart().IsMatch(line.Text);
            if (joins) paragraphs[^1].Add(line);
            else paragraphs.Add([line]);
        }
        return paragraphs.Select(group =>
        {
            var alignment = Alignment(group);
            return new ReportParagraph(0, Runs(group)) { Alignment = alignment == ReportAlignment.Justify ? ReportAlignment.Left : alignment, LinePitch = LinePitch(group) };
        }).ToList();
    }

    // ---- Tables without rules -----------------------------------------------------------------------------------

    /// <summary>
    /// A table from lines split at wide gaps, starting at <paramref name="start"/>: rows are the split lines, and a line
    /// close under a row that sits right of its first column (or within it, when narrower) carries on that row's cells.
    /// Columns are where the parts of the rows overlap. Null with fewer than two rows or columns.
    /// </summary>
    static (ReportTable Table, ViewRect Box, int LineCount)? TextTable(List<Line> lines, int start, double lineGap)
    {
        var first = lines[start];
        double size = first.Size;
        var rows = new List<List<Line>> { new() { first } };
        double secondColumn = Span(first.Segments[1]).Left;
        var last = first;
        int end = start + 1;
        for (; end < lines.Count; end++)
        {
            var line = lines[end];
            if (line.IsContents || line.Level > 0 || line.Frame != first.Frame) break;
            double gap = line.Box.Top - last.Box.Bottom;
            if (gap < -0.3 * size || gap > lineGap + 1.5 * size) break;
            if (line.Segments.Count > 1)
            {
                rows.Add([line]);
                secondColumn = Math.Min(secondColumn, Span(line.Segments[1]).Left);
            }
            else if (gap <= lineGap + 0.6 * size && (line.Box.Left >= secondColumn - RuleTolerance || line.Box.Right < secondColumn - RuleTolerance)) rows[^1].Add(line);
            else break;
            last = line;
        }
        if (rows.Count < 2) return null;

        var spans = rows.SelectMany(row => row[0].Segments.Select(Span)).OrderBy(span => span.Left).ToList();
        var columns = new List<(double Left, double Right)>();
        foreach (var span in spans)
        {
            if (columns.Count > 0 && span.Left <= columns[^1].Right) columns[^1] = (columns[^1].Left, Math.Max(columns[^1].Right, span.Right));
            else columns.Add(span);
        }
        if (columns.Count < 2) return null;

        var table = new List<IReadOnlyList<ReportCell>>();
        foreach (var row in rows)
        {
            var cells = Enumerable.Range(0, columns.Count).Select(_ => new List<StyledCharacter>()).ToList();
            foreach (var segment in row.SelectMany(line => line.Segments))
            {
                var (left, right) = Span(segment);
                int column = columns.FindIndex(c => left < c.Right && right > c.Left);
                if (column < 0) column = columns.Select((c, index) => (Distance: Math.Abs((c.Left + c.Right) / 2 - (left + right) / 2), index)).MinBy(pair => pair.Distance).index;
                if (cells[column].Count > 0) cells[column].Add(segment[0] with { Char = ' ', Box = default });
                cells[column].AddRange(segment);
            }
            table.Add(cells.Select(cell => new ReportCell(cell.Count == 0 ? [] : [new ReportParagraph(0, RunsOf(cell))])).ToList());
        }
        var all = rows.SelectMany(row => row).ToList();
        var box = new ViewRect(all.Min(line => line.Box.Left), all.Min(line => line.Box.Top), all.Max(line => line.Box.Right), all.Max(line => line.Box.Bottom));
        return (new ReportTable(table), box, end - start);
    }
}
