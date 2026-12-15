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
        List<Line> removed, IReadOnlyList<ReportPage> pages, ReportMargins margins, IReadOnlyList<PageLabel?> labels)
    {
        if (removed.Count == 0) return ([], [], null, null);
        int pageIndex = FurniturePage(removed, []);
        var label = labels[pageIndex] ?? new PageLabel("decimal", pageIndex + 1);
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
                return new ReportParagraph(0, WithPageFields(RunsOf(zones[used[0]]), label, pages.Count))
                {
                    Alignment = used[0] switch { 0 => ReportAlignment.Left, 1 => ReportAlignment.Centre, _ => ReportAlignment.Right },
                };
            var characters = new List<StyledCharacter>(zones[used[0]]);
            var style = zones[used[0]][0];
            for (int zone = used[0] + 1; zone <= used[^1]; zone++)
            {
                characters.Add(style with { Char = '\t', Box = default, Background = null });
                characters.AddRange(zones[zone]);
            }
            return new ReportParagraph(0, WithPageFields(RunsOf(characters), label, pages.Count))
            {
                TabStops = [new ReportTabStop(textWidth / 2, ReportTabKind.Centre), new ReportTabStop(textWidth, ReportTabKind.Right)],
            };
        }).ToList();

        return (Paragraphs(top), Paragraphs(bottom),
            top.Count > 0 ? top.Min(line => line.Box.Top) : null, bottom.Count > 0 ? bottom.Max(line => line.Box.Bottom) : null);
    }

    /// <summary>The page the header and footer are taken from: the second, as the first is often a cover, or the first that has them.</summary>
    static int FurniturePage(List<Line> removed, List<(int Page, ReportImage Image)> pictures)
    {
        var pagesWith = removed.Select(line => line.PageIndex).Concat(pictures.Select(picture => picture.Page)).ToList();
        return pagesWith.Count == 0 ? 0 : pagesWith.Contains(1) ? 1 : pagesWith.Min();
    }

    /// <summary>A page number as printed on the page: decimal or lowerRoman, and its value.</summary>
    internal sealed record PageLabel(string Format, int Value);

    /// <summary>
    /// The page number printed in the header or footer of each page, null where there is none: the number in the
    /// repeating lines that changes from page to page (so not the "of 12" in "Page 3 of 12").
    /// </summary>
    static List<PageLabel?> PageLabels(List<Line> removed, int pageCount)
    {
        var labels = new PageLabel?[pageCount];
        var slots = new Dictionary<(string Key, int Index), Dictionary<int, PageLabel>>();
        foreach (var line in removed.OrderBy(line => line.Box.Top).ThenBy(line => line.Box.Left))
        {
            var matches = PageNumberPattern().Matches(line.Text);
            for (int i = 0; i < matches.Count; i++)
            {
                var slot = (Key(line), i);
                if (!slots.TryGetValue(slot, out var values)) slots[slot] = values = [];
                values.TryAdd(line.PageIndex, ParseLabel(matches[i].Value));
            }
        }
        var pageSlot = slots.Values.FirstOrDefault(values => values.Count >= 2 && values.Values.Distinct().Count() > 1);
        if (pageSlot != null)
            foreach (var (page, value) in pageSlot) labels[page] = value;
        return [.. labels];
    }

    static PageLabel ParseLabel(string text) => char.IsDigit(text[0])
        ? new PageLabel("decimal", int.TryParse(text, out int number) ? number : 0)
        : new PageLabel("lowerRoman", RomanValue(text.Replace(" ", "")));

    /// <summary>
    /// The pages where the page numbering starts again, with the numbering from there: none when the pages are simply
    /// numbered 1, 2, 3 from the first, or carry no numbers.
    /// </summary>
    static Dictionary<int, ReportPageNumbering> Sections(List<PageLabel?> labels)
    {
        var starts = new List<(int Page, ReportPageNumbering Numbering)>();
        for (int page = 0; page < labels.Count; page++)
        {
            if (labels[page] is not { } label) continue;
            if (starts.Count > 0 && starts[^1].Numbering is var current && current.Format == label.Format && current.Start + page - starts[^1].Page == label.Value) continue;
            int from = starts.Count == 0 ? 0 : page;
            starts.Add((from, new ReportPageNumbering(label.Format, Math.Max(1, label.Value - (page - from)))));
        }
        if (starts.Count == 0 || (starts.Count == 1 && starts[0].Numbering == new ReportPageNumbering("decimal", 1))) return [];
        return starts.ToDictionary(start => start.Page, start => start.Numbering);
    }

    /// <summary>
    /// The runs with the first number that is the page number (<paramref name="label"/>, roman or not) made a PAGE field,
    /// and a later one that is the page count a NUMPAGES field.
    /// </summary>
    static List<TextRun> WithPageFields(List<TextRun> runs, PageLabel label, int pageCount)
    {
        var result = new List<TextRun>();
        bool pageDone = false;
        foreach (var run in runs)
        {
            int at = 0;
            foreach (Match match in PageNumberPattern().Matches(run.Text))
            {
                var number = ParseLabel(match.Value);
                string? field = !pageDone && number == label ? "PAGE" : pageDone && number == new PageLabel("decimal", pageCount) ? "NUMPAGES" : null;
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
