using System.Text.RegularExpressions;

namespace PurpleStreamPDF.Core;

public static partial class ReportLayout
{
    /// <summary>
    /// The header and footer for the Word file, from the repeating lines taken off the pages, as they are on the second
    /// page (the first is often a cover). A part at the left, middle or right of the line goes at a left, centre or right
    /// tab; the page number and page count become fields. Also the top of the header and the bottom of the footer.
    /// </summary>
    static (List<ReportParagraph> Header, List<ReportParagraph> Footer, double? HeaderTop, double? FooterBottom) Furniture(
        List<Line> removed, IReadOnlyList<ReportPage> pages, ReportMargins margins)
    {
        if (removed.Count == 0) return ([], [], null, null);
        int pageIndex = removed.Any(line => line.PageIndex == 1) ? 1 : removed.Min(line => line.PageIndex);
        var page = pages[pageIndex];
        var lines = removed.Where(line => line.PageIndex == pageIndex).OrderBy(line => line.Box.Top).ToList();
        var top = lines.Where(line => line.Box.Bottom < page.Height / 2).ToList();
        var bottom = lines.Where(line => line.Box.Bottom >= page.Height / 2).ToList();
        double textLeft = margins.Left, textWidth = page.Width - margins.Left - margins.Right;

        List<ReportParagraph> Paragraphs(List<Line> part) => part.Select(line =>
        {
            var zones = new List<StyledCharacter>[3] { [], [], [] };
            foreach (var segment in line.Segments)
            {
                var (left, right) = Span(segment);
                double middle = (left + right) / 2 - textLeft;
                int zone = middle < textWidth / 3 ? 0 : middle > textWidth * 2 / 3 ? 2 : 1;
                if (zones[zone].Count > 0) zones[zone].Add(segment[0] with { Char = ' ', Box = default });
                zones[zone].AddRange(segment);
            }
            var used = Enumerable.Range(0, 3).Where(zone => zones[zone].Count > 0).ToList();
            if (used.Count == 1)
                return new ReportParagraph(0, WithPageFields(RunsOf(zones[used[0]]), pageIndex + 1, pages.Count))
                {
                    Alignment = used[0] switch { 0 => ReportAlignment.Left, 1 => ReportAlignment.Centre, _ => ReportAlignment.Right },
                };
            var characters = new List<StyledCharacter>(zones[used[0]]);
            var style = zones[used[0]][0];
            for (int zone = used[0] + 1; zone <= used[^1]; zone++)
            {
                characters.Add(style with { Char = '\t', Box = default });
                characters.AddRange(zones[zone]);
            }
            return new ReportParagraph(0, WithPageFields(RunsOf(characters), pageIndex + 1, pages.Count))
            {
                TabStops = [new ReportTabStop(textWidth / 2, ReportTabKind.Centre), new ReportTabStop(textWidth, ReportTabKind.Right)],
            };
        }).ToList();

        return (Paragraphs(top), Paragraphs(bottom),
            top.Count > 0 ? top.Min(line => line.Box.Top) : null, bottom.Count > 0 ? bottom.Max(line => line.Box.Bottom) : null);
    }

    /// <summary>The runs with the first number that is the page number made a PAGE field, and a later one that is the page count a NUMPAGES field.</summary>
    static List<TextRun> WithPageFields(List<TextRun> runs, int pageNumber, int pageCount)
    {
        var result = new List<TextRun>();
        bool pageDone = false;
        foreach (var run in runs)
        {
            int at = 0;
            foreach (Match match in DigitsPattern().Matches(run.Text))
            {
                int number = int.Parse(match.Value);
                string? field = !pageDone && number == pageNumber ? "PAGE" : pageDone && number == pageCount ? "NUMPAGES" : null;
                if (field == null) continue;
                pageDone = true;
                if (match.Index > at) result.Add(run with { Text = run.Text[at..match.Index] });
                result.Add(run with { Text = match.Value, Field = field });
                at = match.Index + match.Length;
            }
            if (at < run.Text.Length) result.Add(run with { Text = run.Text[at..] });
        }
        return result;
    }
}
