using System.Text.RegularExpressions;

namespace PurpleStreamPDF.Core;

/// <summary>
/// What an AI assistant connected to the app (over MCP) reads from a page and draws on it. Positions are in page points
/// as the page is shown: from its top-left corner, x to the right, y down, 72 to the inch, the same as the page text.
/// </summary>
public static class AssistantTools
{
    /// <summary>The most markups one request may add, so a runaway request can't bury the page.</summary>
    public const int MaxMarkups = 2000;

    /// <summary>A box on the page in page points, rounded to a tenth.</summary>
    public sealed record Box(double Left, double Top, double Right, double Bottom)
    {
        public static Box Of(ViewRect rect) => new(Math.Round(rect.Left, 1), Math.Round(rect.Top, 1), Math.Round(rect.Right, 1), Math.Round(rect.Bottom, 1));
    }

    /// <summary>Text found on the page: one box per line it covers.</summary>
    public sealed record TextHit(string Text, List<Box> Lines);

    /// <summary>
    /// A markup the assistant asks for. Points are [x, y] pairs in page points:
    /// highlight, rectangle: two opposite corners; cloud: two corners of a box, or three or more corners of a polygon;
    /// line: start and end; arrow: from and to, with the head at "to"; pen: two or more points of a freehand stroke;
    /// text: the top-left corner of the text, and optionally a second point a leader arrow points at.
    /// </summary>
    public sealed record MarkupSpec(
        string Type, List<double[]> Points, string? Text = null, string? Color = null, double? LineWidth = null, double? FontSize = null, string? Subject = null);

    /// <summary>Every line of text on the page, with its box, in reading order.</summary>
    public static List<TextHit> Lines(PageText text)
    {
        var lines = new List<TextHit>();
        int start = 0;
        for (int i = 0; i < text.Characters.Count; i++)
        {
            if (text.Characters[i].Char != '\n' && i < text.Characters.Count - 1) continue;
            if (text.LineRects(start, i) is [var box, ..] && text.TextOf(start, i) is { Length: > 0 } line) lines.Add(new(line, [Box.Of(box)]));
            start = i + 1;
        }
        return lines;
    }

    /// <summary>Where the text is on the page: plain text, or a .NET regular expression (which may run over line ends).</summary>
    public static List<TextHit> FindText(PageText text, string query, bool isRegex, bool matchCase)
    {
        List<(int Start, int End)> hits;
        if (!isRegex) hits = text.Find(query, matchCase, wholeWords: false);
        else
        {
            var pageString = new string(text.Characters.Select(character => character.Char).ToArray()); // one char per character, so indexes match
            var options = matchCase ? RegexOptions.None : RegexOptions.IgnoreCase;
            // The pattern comes from outside the app: a time limit stops one that backtracks for ever.
            hits = new Regex(query, options, TimeSpan.FromSeconds(2)).Matches(pageString)
                .Where(match => match.Length > 0).Select(match => (match.Index, match.Index + match.Length - 1)).ToList();
        }
        return hits.Select(hit => new TextHit(text.TextOf(hit.Start, hit.End), text.LineRects(hit.Start, hit.End).Select(Box.Of).ToList()))
            .Where(hit => hit.Lines.Count > 0).ToList();
    }

    /// <summary>
    /// The markups asked for, checked and ready to add to the page, stamped as drawn now by <paramref name="author"/>.
    /// Throws <see cref="ArgumentException"/>, saying what is wrong, if any of them can't be drawn: then none are.
    /// </summary>
    public static List<Markup> ToMarkups(IReadOnlyList<MarkupSpec> specs, PageGeometry page, string author)
    {
        if (specs.Count > MaxMarkups) throw new ArgumentException($"At most {MaxMarkups} markups at a time.");
        return specs.Select((spec, i) =>
        {
            try
            {
                var markup = ToMarkup(spec, page);
                markup.StampNew();
                markup.Author = author;
                return markup;
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"Markup {i + 1} ({spec.Type}): {exception.Message}");
            }
        }).ToList();
    }

    static Markup ToMarkup(MarkupSpec spec, PageGeometry page)
    {
        var points = (spec.Points ?? []).Select(point => ToPoint(point, page)).ToList();
        void NeedPoints(int min, int max = int.MaxValue)
        {
            if (points.Count < min || points.Count > max)
                throw new ArgumentException(min == max ? $"needs {min} points, has {points.Count}." : $"needs {min} or more points, has {points.Count}.");
        }
        Markup markup;
        switch (spec.Type?.ToLowerInvariant())
        {
            case "highlight":
                NeedPoints(2, 2);
                markup = Highlight(ViewRect.Around(points), page);
                break;
            case "rectangle":
                NeedPoints(2, 2);
                markup = new RectangleMarkup { Corner1 = page.ToPdf(points[0]), Corner2 = page.ToPdf(points[1]) };
                break;
            case "cloud":
                NeedPoints(2);
                markup = new CloudMarkup
                {
                    Vertices = points.Select(page.ToPdf).ToList(),
                    Shape = points.Count == 2 ? AreaShape.Box : AreaShape.Polygon,
                    Style = AreaLineStyle.Cloud,
                };
                break;
            case "line":
            case "arrow":
                NeedPoints(2, 2);
                bool isArrow = spec.Type.Equals("arrow", StringComparison.OrdinalIgnoreCase);
                // The head goes on Start: an arrow's "to" point.
                markup = new LineMarkup
                {
                    Start = page.ToPdf(points[isArrow ? 1 : 0]),
                    End = page.ToPdf(points[isArrow ? 0 : 1]),
                    Ending = isArrow ? LineEnding.Arrow : LineEnding.None,
                };
                break;
            case "pen":
                NeedPoints(2);
                markup = new PenMarkup { Points = points.Select(page.ToPdf).ToList() };
                break;
            case "text":
                NeedPoints(1, 2);
                if (string.IsNullOrWhiteSpace(spec.Text)) throw new ArgumentException("needs text.");
                markup = new TextMarkup
                {
                    TextPosition = page.ToPdf(points[0]),
                    Text = spec.Text,
                    FontSize = Check(spec.FontSize ?? 12, 2, 200, "fontSize"),
                    ArrowTip = points.Count == 2 ? page.ToPdf(points[1]) : null,
                };
                break;
            default:
                throw new ArgumentException("unknown type: use highlight, rectangle, cloud, line, arrow, pen or text.");
        }
        if (spec.Text is { Length: > 2000 }) throw new ArgumentException("text is longer than 2000 characters.");
        if (spec.Color != null)
            markup.Color = Regex.IsMatch(spec.Color, "^#[0-9A-Fa-f]{6}$") ? spec.Color.ToUpperInvariant() : throw new ArgumentException("color must be #RRGGBB.");
        if (spec.LineWidth is { } lineWidth) markup.LineWidth = Check(lineWidth, 0.1, 20, "lineWidth");
        if (spec.Subject is { Length: > 0 } subject) markup.Subject = subject.Length <= 100 ? subject : throw new ArgumentException("subject is longer than 100 characters.");
        return markup;
    }

    static ViewPoint ToPoint(double[] point, PageGeometry page)
    {
        if (point is not [var x, var y] || !double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentException("each point must be [x, y].");
        if (x < 0 || y < 0 || x > page.ViewWidth || y > page.ViewHeight)
            throw new ArgumentException($"point [{x}, {y}] is off the page, which is {page.ViewWidth:0} by {page.ViewHeight:0} points.");
        return new(x, y);
    }

    static double Check(double value, double min, double max, string name) =>
        double.IsFinite(value) && value >= min && value <= max ? value : throw new ArgumentException($"{name} must be from {min} to {max}.");

    /// <summary>A highlighter stroke over a box of text: along its long side (text on turned sheets runs up the page), inset so the round ends stay on it.</summary>
    public static HighlightMarkup Highlight(ViewRect line, PageGeometry page)
    {
        bool isAcross = line.Width >= line.Height;
        double thickness = isAcross ? line.Height : line.Width;
        double inset = Math.Min(thickness / 2, (isAcross ? line.Width : line.Height) / 2);
        ViewPoint from = isAcross ? new(line.Left + inset, (line.Top + line.Bottom) / 2) : new((line.Left + line.Right) / 2, line.Top + inset);
        ViewPoint to = isAcross ? new(line.Right - inset, from.Y) : new(from.X, line.Bottom - inset);
        return new HighlightMarkup { Points = [page.ToPdf(from), page.ToPdf(to)], Thickness = Math.Max(thickness, 1) };
    }
}
