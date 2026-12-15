namespace PurpleStreamPDF.Core;

public static partial class ReportLayout
{
    /// <summary>Paths this close, in points, belong to the same figure.</summary>
    const double FigureReach = 3;

    /// <summary>Text this close above or below a figure, or three times this to the side, is one of its labels.</summary>
    const double LabelReach = 6;

    /// <summary>A figure is at least this big on both sides, in points.</summary>
    const double MinFigureSize = 30;

    /// <summary>
    /// Areas of the page drawn with paths that make a chart, sketch or logo, to be saved as pictures, labels and all.
    /// A figure is a cluster of paths with curves or slanted lines, or with several shapes, and little text in it: less
    /// for straight shapes only, which could be a shaded table. Ruled tables, rules, page-size backgrounds and the
    /// header and footer zones are not figures.
    /// </summary>
    public static List<ViewRect> FigureAreas(ReportPage page)
    {
        double pageArea = page.Width * page.Height;
        var boxed = page.Characters.Where(c => c.HasBox).ToList();
        var tables = FindGrids(page.PathList)
            .Where(grid => RuledTable(grid, boxed.Where(c => Contains(grid.Box, c.Box)).ToList(), 0) != null)
            .Select(grid => grid.Box.Inflate(RuleTolerance)).ToList();
        var paths = page.PathList.Where(path => path.Box.Width * path.Box.Height < 0.5 * pageArea
            && !tables.Any(table => Inside(table, path.Box))).ToList();

        var areas = new List<ViewRect>();
        foreach (var cluster in Clusters(paths))
        {
            var box = ViewRect.Around(cluster.SelectMany(path => path.Box.Corners()));
            if (box.Width < MinFigureSize || box.Height < MinFigureSize) continue;
            if (box.Bottom < page.Height * HeaderFooterZone || box.Top > page.Height * (1 - HeaderFooterZone)) continue;
            bool curved = cluster.Any(path => !path.IsAllStraightAcrossOrDown);
            int shapes = cluster.Count(path => !path.IsThin);
            if (!curved && shapes < 3 && cluster.Sum(path => path.Segments.Count) < 24) continue;
            int text = boxed.Count(c => Contains(box, c.Box));
            if (text > (curved ? 400 : 80)) continue;
            // Labels round the edge (axis values, a key) go with it: text close to the box, a few steps out.
            for (int step = 0; step < 3; step++)
            {
                var reach = new ViewRect(box.Left - LabelReach * 3, box.Top - LabelReach, box.Right + LabelReach * 3, box.Bottom + LabelReach);
                var labels = boxed.Where(c => Overlaps(reach, c.Box) && !Contains(box, c.Box)).ToList();
                if (labels.Count == 0) break;
                box = ViewRect.Around(box.Corners().Concat(labels.SelectMany(c => c.Box.Corners())));
            }
            foreach (var image in page.Images.Where(image => Overlaps(image.Box, box)))
                box = ViewRect.Around(box.Corners().Concat(image.Box.Corners()));
            box = WholeWords(box, boxed);
            areas.Add(Clamp(box.Inflate(2), page));
        }

        // Figures that now overlap are one.
        for (bool merged = true; merged;)
        {
            merged = false;
            for (int i = 0; i < areas.Count && !merged; i++)
                for (int j = i + 1; j < areas.Count && !merged; j++)
                    if (Overlaps(areas[i], areas[j]))
                    {
                        areas[i] = ViewRect.Around(areas[i].Corners().Concat(areas[j].Corners()));
                        areas.RemoveAt(j);
                        merged = true;
                    }
        }
        return areas;
    }

    /// <summary>
    /// The box grown to take in the rest of any word it cuts through: letters on the same line as one inside it, and
    /// close enough to be the same word, so a caption isn't left behind without its first letter.
    /// </summary>
    static ViewRect WholeWords(ViewRect box, List<StyledCharacter> characters)
    {
        for (bool grew = true; grew;)
        {
            grew = false;
            var inside = characters.Where(c => Contains(box, c.Box)).ToList();
            foreach (var c in characters)
            {
                if (Contains(box, c.Box)) continue;
                bool sameWord = inside.Any(other => Math.Abs(other.Box.Top - c.Box.Top) < 1
                    && Math.Max(other.Box.Left - c.Box.Right, c.Box.Left - other.Box.Right) < 0.15 * c.FontSize);
                if (!sameWord) continue;
                box = ViewRect.Around(box.Corners().Concat(c.Box.Corners()));
                grew = true;
            }
        }
        return box;
    }

    /// <summary>Paths in groups that touch, within <see cref="FigureReach"/>, through a grid of cells so a busy chart stays quick.</summary>
    static List<List<ReportPath>> Clusters(List<ReportPath> paths)
    {
        const double Cell = 24;
        var parent = Enumerable.Range(0, paths.Count).ToArray();
        int Root(int i) => parent[i] == i ? i : parent[i] = Root(parent[i]);
        var cells = new Dictionary<(int, int), List<int>>();
        for (int i = 0; i < paths.Count; i++)
        {
            var box = paths[i].Box.Inflate(FigureReach);
            for (int x = (int)Math.Floor(box.Left / Cell); x <= (int)Math.Floor(box.Right / Cell); x++)
                for (int y = (int)Math.Floor(box.Top / Cell); y <= (int)Math.Floor(box.Bottom / Cell); y++)
                {
                    if (!cells.TryGetValue((x, y), out var members)) cells[(x, y)] = members = [];
                    foreach (int other in members)
                        if (Root(other) != Root(i) && Overlaps(box, paths[other].Box.Inflate(FigureReach))) parent[Root(other)] = Root(i);
                    members.Add(i);
                }
        }
        return Enumerable.Range(0, paths.Count).GroupBy(Root).Select(group => group.Select(i => paths[i]).ToList()).ToList();
    }

    static bool Overlaps(ViewRect a, ViewRect b) => a.Left <= b.Right && b.Left <= a.Right && a.Top <= b.Bottom && b.Top <= a.Bottom;

    static bool Inside(ViewRect outer, ViewRect inner) =>
        inner.Left >= outer.Left && inner.Right <= outer.Right && inner.Top >= outer.Top && inner.Bottom <= outer.Bottom;

    static ViewRect Clamp(ViewRect box, ReportPage page) =>
        new(Math.Max(0, box.Left), Math.Max(0, box.Top), Math.Min(page.Width, box.Right), Math.Min(page.Height, box.Bottom));
}
