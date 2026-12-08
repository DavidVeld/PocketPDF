using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;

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
    /// text: the top-left corner of the text, and optionally a point a leader arrow points at, or a break point and then that point;
    /// cadLine: two or more points of a line or polyline on the CAD layer, Closed to join the last to the first;
    /// cadCircle: the centre and a point on the circle, on the CAD layer;
    /// cadDimension: the two points measured and a point the dimension line runs through, on the CAD layer (FontSize is its text height);
    /// cadHatch: three or more corners of the area hatched, on the CAD layer, in Pattern (lines, crosshatch, solid or ansi31 to ansi38) with
    /// lines Spacing points apart at AngleDegrees.
    /// </summary>
    public sealed record MarkupSpec(
        string Type, List<double[]> Points, string? Text = null, string? Color = null, double? LineWidth = null, double? FontSize = null, string? Subject = null,
        bool? Closed = null, string? Pattern = null, double? Spacing = null, double? AngleDegrees = null);

    /// <summary>A library symbol to place: its name (as list_symbols gives it), where its middle goes in page points, turned anticlockwise by quarter turns.</summary>
    public sealed record SymbolSpec(string Name, double X, double Y, int QuarterTurns = 0, double? Length = null, double? Depth = null);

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
    /// <param name="dimensionStyle">What a new dimension starts as: the page's scale and the dimension style. Null for the defaults at 1:1.</param>
    public static List<Markup> ToMarkups(IReadOnlyList<MarkupSpec> specs, PageGeometry page, string author, CadDimensionMarkup? dimensionStyle = null)
    {
        if (specs.Count > MaxMarkups) throw new ArgumentException($"At most {MaxMarkups} markups at a time.");
        return specs.Select((spec, i) =>
        {
            try
            {
                var markup = ToMarkup(spec, page, dimensionStyle);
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

    static Markup ToMarkup(MarkupSpec spec, PageGeometry page, CadDimensionMarkup? dimensionStyle)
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
                // From the tail to the head, as drawn with two clicks.
                markup = new LineMarkup { Start = page.ToPdf(points[0]), End = page.ToPdf(points[1]), Ending = isArrow ? LineEnding.Arrow : LineEnding.None };
                if (isArrow) markup.LineWidth = LabelGeometry.LeaderWidth; // an assistant's arrows are leaders, mostly
                break;
            case "pen":
                NeedPoints(2);
                markup = new PenMarkup { Points = points.Select(page.ToPdf).ToList() };
                break;
            case "text":
                NeedPoints(1, 3);
                if (string.IsNullOrWhiteSpace(spec.Text)) throw new ArgumentException("needs text.");
                var text = new TextMarkup
                {
                    TextPosition = page.ToPdf(points[0]),
                    Text = spec.Text,
                    FontSize = Check(spec.FontSize ?? 12, 2, 200, "fontSize"),
                };
                if (points.Count >= 2)
                {
                    // As a tag drawn in the app: the leader leaves the box at the point nearest where it heads, and is thin.
                    text.Leaders = [new TextLeader(page.ToPdf(points[^1]), points.Count == 3 ? page.ToPdf(points[1]) : null,
                        LabelGeometry.NearestBoxPoint(LabelGeometry.Frame(text, page), points[1]))];
                    text.LineWidth = LabelGeometry.LeaderWidth;
                }
                markup = text;
                break;
            case "cadline":
                NeedPoints(2);
                markup = new CadLineMarkup { Points = points.Select(page.ToPdf).ToList(), Closed = spec.Closed == true && points.Count >= 3 };
                break;
            case "cadcircle":
                NeedPoints(2, 2);
                double radius = Math.Sqrt(Math.Pow(points[1].X - points[0].X, 2) + Math.Pow(points[1].Y - points[0].Y, 2));
                markup = new CadCircleMarkup { Center = page.ToPdf(points[0]), Radius = radius >= 0.1 ? radius : throw new ArgumentException("the point on the circle is on its centre.") };
                break;
            case "caddimension":
                NeedPoints(3, 3);
                if (CloudGeometry.Distance(points[0], points[1]) < 0.1) throw new ArgumentException("the two points measured are the same.");
                var dimension = (CadDimensionMarkup)(dimensionStyle?.Clone() ?? new CadDimensionMarkup());
                (dimension.Start, dimension.End) = (page.ToPdf(points[0]), page.ToPdf(points[1]));
                dimension.Offset = dimension.OffsetTo(page.ToPdf(points[2]));
                if (spec.FontSize is { } textSize) dimension.TextSize = Check(textSize, 2, 200, "fontSize");
                markup = dimension;
                break;
            case "cadhatch":
                NeedPoints(3);
                markup = new CadHatchMarkup
                {
                    Boundary = points.Select(page.ToPdf).ToList(),
                    Pattern = spec.Pattern == null ? HatchPattern.Lines
                        : Enum.TryParse<HatchPattern>(spec.Pattern, ignoreCase: true, out var pattern) && Enum.IsDefined(pattern) ? pattern
                        : throw new ArgumentException("pattern must be lines, crosshatch, solid or ansi31 to ansi38."),
                    Spacing = Check(spec.Spacing ?? CadHatchMarkup.DefaultSpacing, 1, 100, "spacing"),
                    AngleDegrees = Check(spec.AngleDegrees ?? 45, -360, 360, "angleDegrees"),
                    MmPerPoint = dimensionStyle?.MmPerPoint, // the page's scale: an ANSI pattern at its real size
                    LineWidth = IFillable.PatternLineWidth,
                };
                break;
            default:
                throw new ArgumentException("unknown type: use highlight, rectangle, cloud, line, arrow, pen, text, cadLine, cadCircle, cadDimension or cadHatch.");
        }
        if (spec.Text is { Length: > 2000 }) throw new ArgumentException("text is longer than 2000 characters.");
        if (spec.Color != null)
            markup.Color = Regex.IsMatch(spec.Color, "^#[0-9A-Fa-f]{6}$") ? spec.Color.ToUpperInvariant() : throw new ArgumentException("color must be #RRGGBB.");
        if (spec.LineWidth is { } lineWidth) markup.LineWidth = Check(lineWidth, 0.1, 20, "lineWidth");
        if (spec.Subject is { Length: > 0 } subject) markup.Subject = subject.Length <= 100 ? subject : throw new ArgumentException("subject is longer than 100 characters.");
        return markup;
    }

    /// <summary>
    /// A library symbol as CAD markups, placed as the tool palette places it (centre lines, hatch) with the middle of its
    /// extents at <paramref name="middle"/>, and the box it covers. Throws <see cref="ArgumentException"/> if it is off the page.
    /// </summary>
    public static (List<CadMarkup> Markups, Box Bounds) PlaceSymbol(DxfDrawing symbol, PageGeometry page, ViewPoint middle, double mmPerPoint,
        int quarterTurns, string color, double lineWidth)
    {
        ToPoint([middle.X, middle.Y], page);
        var placed = DxfPlacement.ToMarkups(DxfPlacement.AsSymbol(symbol), page, page.ToPdf(middle), symbol.Paper ? DrawingScale.PaperMmPerPoint : mmPerPoint,
            quarterTurns, color, Math.Min(symbol.LineWidth ?? lineWidth, lineWidth));
        if (placed.Count == 0) throw new ArgumentException("the symbol has no line work.");
        var bounds = Extents(placed, page);
        double dx = middle.X - (bounds.Left + bounds.Right) / 2, dy = middle.Y - (bounds.Top + bounds.Bottom) / 2;
        foreach (var markup in placed) markup.Map(point => { var view = page.ToView(point); return page.ToPdf(new ViewPoint(view.X + dx, view.Y + dy)); });
        bounds = Extents(placed, page);
        if (bounds.Left < 0 || bounds.Top < 0 || bounds.Right > page.ViewWidth || bounds.Bottom > page.ViewHeight)
            throw new ArgumentException("it would run off the page.");
        return (placed, Box.Of(bounds));
    }

    static ViewRect Extents(IEnumerable<CadMarkup> markups, PageGeometry page) => ViewRect.Around(markups.SelectMany(markup =>
    {
        var points = new List<ViewPoint>();
        markup.Clone().Map(point => { points.Add(page.ToView(point)); return point; });
        if (markup is CadCircleMarkup circle) // its centre, and its edge each way
            return points.SelectMany(centre => new[] { new ViewPoint(centre.X - circle.Radius, centre.Y - circle.Radius), new ViewPoint(centre.X + circle.Radius, centre.Y + circle.Radius) });
        return points;
    }).ToList());

    static ViewPoint ToPoint(double[] point, PageGeometry page)
    {
        if (point is not [var x, var y] || !double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentException("each point must be [x, y].");
        if (x < 0 || y < 0 || x > page.ViewWidth || y > page.ViewHeight)
            throw new ArgumentException($"point [{x}, {y}] is off the page, which is {page.ViewWidth:0} by {page.ViewHeight:0} points.");
        return new(x, y);
    }

    static double Check(double value, double min, double max, string name) =>
        double.IsFinite(value) && value >= min && value <= max ? value : throw new ArgumentException($"{name} must be from {min} to {max}.");

    // ---- Reading and changing markups already on the page ----

    // Ids live as long as the markup object: undo and redo put copies back, which get new ids.
    static readonly ConditionalWeakTable<Markup, string> Ids = new();
    static int _lastId;

    /// <summary>The markup's id for an assistant ("m12"), the same for as long as the markup is.</summary>
    public static string IdOf(Markup markup) => Ids.GetValue(markup, _ => $"m{Interlocked.Increment(ref _lastId)}");

    /// <summary>A markup as an assistant sees it. Points are in the order add_markups takes them, for the types it knows.</summary>
    public sealed record MarkupInfo(
        string Id, int Page, string Type, string Color, string? Subject, string? Text,
        string? Author, DateTime? Created, string? ModifiedBy, DateTime? Modified, Box Bounds, List<double[]> Points);

    /// <summary>A change to a markup: only the values given change. MoveBy is [dx, dy] in page points, y down.</summary>
    public sealed record MarkupChange(
        string Id, string? Color = null, double? LineWidth = null, string? Subject = null, string? Text = null, double? FontSize = null, double[]? MoveBy = null);

    /// <summary>The markups on one page, or every page, that match the filters (any left null matches all), in stacking order.</summary>
    public static List<MarkupInfo> ListMarkups(LoadedPdf loaded, int? pageIndex, string? type = null, string? subject = null, string? author = null) =>
        loaded.MarkupsByPage.Where(entry => pageIndex == null || entry.Key == pageIndex).OrderBy(entry => entry.Key)
            .SelectMany(entry => entry.Value.Select(markup => Describe(markup, entry.Key, loaded.Pages[entry.Key])))
            .Where(info => type == null || info.Type.Equals(type, StringComparison.OrdinalIgnoreCase))
            .Where(info => subject == null || string.Equals(info.Subject, subject, StringComparison.OrdinalIgnoreCase))
            .Where(info => author == null || (info.Author ?? "").Contains(author, StringComparison.OrdinalIgnoreCase)
                || (info.ModifiedBy ?? "").Contains(author, StringComparison.OrdinalIgnoreCase))
            .ToList();

    static MarkupInfo Describe(Markup markup, int pageIndex, PageGeometry page)
    {
        var points = new List<ViewPoint>();
        markup.Clone().Map(point => { points.Add(page.ToView(point)); return point; }); // every point of any kind of markup
        // add_markups takes an arrow from its tail to its head, and a circle from its centre
        if (markup is LineMarkup { StartEnding: LineEnding.Arrow, Ending: not LineEnding.Arrow } or CadCircleMarkup) points.Reverse(); // its head on the start (older files)
        if (markup is CadDimensionMarkup dimension) points.Add(page.ToView(dimension.LineMiddle())); // and a point its line runs through
        var bounds = markup switch
        {
            TextMarkup text => ViewRect.Around([.. points, .. LabelGeometry.Frame(text, page).Corners()]),
            HighlightMarkup highlight => ViewRect.Around(points).Inflate(highlight.Thickness / 2),
            _ => ViewRect.Around(points),
        };
        string type = markup switch
        {
            LineMarkup line => line.Ending == LineEnding.Arrow || line.StartEnding == LineEnding.Arrow ? "arrow" : "line",
            _ => char.ToLowerInvariant(markup.GetType().Name[0]) + markup.GetType().Name[1..^"Markup".Length], // measure, cadLine, placedSheet…
        };
        return new(IdOf(markup), pageIndex + 1, type, markup.Color, markup.Subject, markup switch { TextMarkup text => text.Text, CloudMarkup cloud => cloud.Text, _ => null },
            markup.Author, markup.Created, markup.ModifiedBy, markup.Modified, Box.Of(bounds),
            points.Select(point => new[] { Math.Round(point.X, 1), Math.Round(point.Y, 1) }).ToList());
    }

    /// <summary>
    /// Makes the changes, stamped as made now by <paramref name="author"/>, and returns the pages changed. Throws
    /// <see cref="ArgumentException"/>, saying what is wrong, if any change can't be made: then none are.
    /// </summary>
    public static List<int> UpdateMarkups(LoadedPdf loaded, IReadOnlyList<MarkupChange> changes, string author)
    {
        var found = Find(loaded, changes.Select(change => change.Id));
        // Changed copies first, so a bad change leaves every markup as it was.
        var changed = changes.Select((change, i) =>
        {
            var (pageIndex, index) = found[change.Id];
            try
            {
                return (pageIndex, index, Changed(loaded.MarkupsByPage[pageIndex][index], change, loaded.Pages[pageIndex], author));
            }
            catch (ArgumentException exception)
            {
                throw new ArgumentException($"Change {i + 1} ({change.Id}): {exception.Message}");
            }
        }).ToList();
        foreach (var (pageIndex, index, markup) in changed)
        {
            Ids.AddOrUpdate(markup, IdOf(loaded.MarkupsByPage[pageIndex][index])); // the copy keeps the id
            loaded.MarkupsByPage[pageIndex][index] = markup;
        }
        return changed.Select(change => change.pageIndex).Distinct().ToList();
    }

    static Markup Changed(Markup original, MarkupChange change, PageGeometry page, string author)
    {
        var markup = original.Clone(); // still the same file annotation
        if (change.Color != null) markup.Color = Regex.IsMatch(change.Color, "^#[0-9A-Fa-f]{6}$") ? change.Color.ToUpperInvariant() : throw new ArgumentException("color must be #RRGGBB.");
        if (change.LineWidth is { } lineWidth) markup.LineWidth = Check(lineWidth, 0.1, 20, "lineWidth");
        if (change.Subject != null) markup.Subject = change.Subject.Length == 0 ? null : change.Subject.Length <= 100 ? change.Subject : throw new ArgumentException("subject is longer than 100 characters.");
        if (change.Text != null)
        {
            if (change.Text.Length > 2000) throw new ArgumentException("text is longer than 2000 characters.");
            if (markup is TextMarkup text) text.Text = change.Text.Length > 0 ? change.Text : throw new ArgumentException("text can't be empty: delete the markup instead.");
            else if (markup is CloudMarkup cloud) cloud.Text = change.Text;
            else throw new ArgumentException("only text and clouds have text.");
        }
        if (change.FontSize is { } fontSize)
        {
            if (markup is TextMarkup text) text.FontSize = Check(fontSize, 2, 200, "fontSize");
            else if (markup is CloudMarkup cloud) cloud.FontSize = Check(fontSize, 2, 200, "fontSize");
            else throw new ArgumentException("only text and clouds have a font size.");
        }
        if (change.MoveBy != null)
        {
            if (change.MoveBy is not [var dx, var dy] || !double.IsFinite(dx) || !double.IsFinite(dy)) throw new ArgumentException("moveBy must be [dx, dy].");
            markup.Map(point =>
            {
                var moved = page.ToView(point);
                ToPoint([moved.X + dx, moved.Y + dy], page); // still on the page
                return page.ToPdf(new ViewPoint(moved.X + dx, moved.Y + dy));
            });
        }
        markup.ModifiedBy = author;
        markup.Modified = DateTime.Now;
        markup.StampedFingerprint = markup.Fingerprint(); // so saving keeps the assistant as the one who changed it
        return markup;
    }

    /// <summary>Removes the markups and returns the pages they were on. Throws <see cref="ArgumentException"/> for an id not found: then none go.</summary>
    public static List<int> DeleteMarkups(LoadedPdf loaded, IReadOnlyList<string> ids)
    {
        var found = Find(loaded, ids);
        foreach (var (pageIndex, index) in found.Values.OrderByDescending(place => place.Index)) loaded.MarkupsByPage[pageIndex].RemoveAt(index);
        return found.Values.Select(place => place.PageIndex).Distinct().ToList();
    }

    static Dictionary<string, (int PageIndex, int Index)> Find(LoadedPdf loaded, IEnumerable<string> ids)
    {
        var places = loaded.MarkupsByPage.SelectMany(entry => entry.Value.Select((markup, index) => (Id: IdOf(markup), Place: (entry.Key, index))))
            .ToDictionary(entry => entry.Id, entry => entry.Place);
        var found = new Dictionary<string, (int PageIndex, int Index)>();
        foreach (string id in ids)
        {
            if (found.ContainsKey(id)) throw new ArgumentException($"{id} is asked for twice.");
            found[id] = places.TryGetValue(id ?? "", out var place) ? place
                : throw new ArgumentException($"There is no markup {id}: it was deleted, or the user undid or redid since it was listed. List the markups again.");
        }
        return found;
    }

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
