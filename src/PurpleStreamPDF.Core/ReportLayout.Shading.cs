namespace PurpleStreamPDF.Core;

public static partial class ReportLayout
{
    /// <summary>
    /// Shapes filled with colour that text can sit on: highlights, shaded table cells and rows, bands behind headings.
    /// Rectangles only, not rules, not white, and not most of the page.
    /// </summary>
    static List<ReportPath> Shadings(ReportPage page) => page.PathList.Where(path => path.Filled && path.FillColour is { } colour
        && !IsNearlyWhite(colour) && !path.IsThin && path.IsAllStraightAcrossOrDown && path.Segments.Count <= 8
        && path.Box.Width * path.Box.Height < 0.5 * page.Width * page.Height).ToList();

    static bool IsNearlyWhite(uint colour) => ((colour >> 16) & 0xFF) >= 245 && ((colour >> 8) & 0xFF) >= 245 && (colour & 0xFF) >= 245;

    /// <summary>The smallest fill under the middle of <paramref name="box"/>, if any.</summary>
    static ReportPath? FillUnder(List<ReportPath> fills, ViewRect box)
    {
        ReportPath? best = null;
        foreach (var fill in fills)
            if (Contains(fill.Box, box) && (best == null || fill.Box.Width * fill.Box.Height < best.Box.Width * best.Box.Height)) best = fill;
        return best;
    }

    /// <summary>The characters with the colour of the fill each sits on.</summary>
    static List<StyledCharacter> WithBackgrounds(List<StyledCharacter> characters, List<ReportPath> fills)
    {
        if (fills.Count == 0) return characters;
        return characters.Select(c => c.HasBox && FillUnder(fills, c.Box) is { } fill ? c with { Background = fill.FillColour } : c).ToList();
    }

    /// <summary>
    /// Lines sitting on a band of colour that runs across at least half the page and well past the text, like a heading
    /// on a coloured bar: the band is the line's shading, not a highlight of its words.
    /// </summary>
    static List<Line> Bands(List<Line> lines, List<ReportPath> fills, double pageWidth)
    {
        if (fills.Count == 0) return lines;
        var result = new List<Line>(lines.Count);
        foreach (var line in lines)
        {
            var boxed = line.Characters.Where(c => c.HasBox).ToList();
            var colour = boxed[0].Background;
            bool onBand = colour != null && boxed.All(c => c.Background == colour) && FillUnder(fills, line.Box) is { } fill
                && fill.FillColour == colour && fill.Box.Width >= 0.5 * pageWidth && fill.Box.Right - line.Box.Right > 2 * line.Size;
            if (!onBand)
            {
                result.Add(line);
                continue;
            }
            result.Add(new Line(line.PageIndex, line.Characters.Select(c => c with { Background = null }).ToList()) { Shading = colour });
        }
        return result;
    }

    /// <summary>The colour most of the thin rules inside <paramref name="box"/> are drawn in, unless black.</summary>
    static uint? RuleColour(IReadOnlyList<ReportPath> paths, ViewRect box)
    {
        var colours = paths.Where(path => path.IsThin && Inside(box.Inflate(RuleTolerance), path.Box))
            .Select(path => path.Filled ? path.FillColour : path.StrokeColour).OfType<uint>().ToList();
        if (colours.Count == 0) return null;
        uint colour = colours.GroupBy(c => c).MaxBy(group => group.Count())!.Key;
        return ((colour >> 16) & 0xFF) < 40 && ((colour >> 8) & 0xFF) < 40 && (colour & 0xFF) < 40 ? null : colour;
    }

    /// <summary>
    /// The extra space between letters in points, from the gaps between the boxes of letters next to each other: PDFium's
    /// boxes run the width of each letter, so a gap is spacing the writer added. Zero when the letters sit as the font sets them.
    /// </summary>
    static double LetterSpacing(List<StyledCharacter> characters)
    {
        var gaps = new List<double>();
        for (int i = 1; i < characters.Count; i++)
        {
            var (a, b) = (characters[i - 1], characters[i]);
            if (!a.HasBox || !b.HasBox || !char.IsLetterOrDigit(a.Char) || !char.IsLetterOrDigit(b.Char)) continue;
            double gap = b.Box.Left - a.Box.Right;
            if (Math.Abs(b.Box.Top - a.Box.Top) > 1 || gap < -0.3 * a.FontSize || gap > 0.3 * a.FontSize) continue;
            gaps.Add(gap);
        }
        if (gaps.Count < 4) return 0;
        double median = gaps.Order().ElementAt(gaps.Count / 2);
        return Math.Abs(median) >= 0.25 ? Math.Round(median * 10) / 10 : 0;
    }
}
