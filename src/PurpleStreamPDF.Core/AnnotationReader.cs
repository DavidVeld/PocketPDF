using System.Globalization;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Reads the annotations PurpleStreamPDF can edit (free text, callouts, clouds, ink, lines, rectangles, measurements) back into markups,
/// whether PurpleStreamPDF or another viewer wrote them. Anything else returns null and stays untouched in the file.
/// </summary>
static partial class AnnotationReader
{
    public static Markup? TryRead(PdfDictionary annotation, PageGeometry page)
    {
        var markup = TryReadMarkup(annotation, page);
        if (markup == null) return null;
        markup.Author = annotation.Elements.ContainsKey("/T") ? annotation.Elements.GetString("/T") : null;
        markup.Created = DateOf(annotation, "/CreationDate");
        markup.Modified = DateOf(annotation, "/M");
        markup.ModifiedBy = annotation.Elements.ContainsKey(AnnotationWriter.ModifiedByKey) ? annotation.Elements.GetString(AnnotationWriter.ModifiedByKey) : null;
        if (annotation.Elements.GetObject("/OC") is PdfDictionary layer && layer.Elements.GetName("/Type") == "/OCG"
            && layer.Elements.GetString("/Name") is { Length: > 0 } layerName
            && !(markup is CadMarkup && layerName == AnnotationWriter.CadLayerName)) // that one goes without saying
            markup.Layer = layerName;
        markup.StampedFingerprint = markup.Fingerprint(); // as read: the next change stamps it again
        return markup;
    }

    /// <summary>A date, or null if missing or not a date: a bad date mustn't make the markup unreadable.</summary>
    static DateTime? DateOf(PdfDictionary annotation, string key)
    {
        try
        {
            return annotation.Elements.ContainsKey(key) && annotation.Elements.GetDateTime(key, DateTime.MinValue) is var date && date != DateTime.MinValue ? date : null;
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    static Markup? TryReadMarkup(PdfDictionary annotation, PageGeometry page)
    {
        try
        {
            if (annotation.Elements.GetObject(AnnotationWriter.CadKey) is PdfDictionary cad) return ReadCad(annotation, cad);
            if (annotation.Elements.GetObject(AnnotationWriter.SheetKey) is PdfDictionary sheet) return ReadSheet(annotation, sheet);
            var markup = annotation.Elements.GetName("/Subtype") switch
            {
                "/FreeText" => ReadFreeText(annotation, page),
                "/Polygon" when IsCloud(annotation) || annotation.Elements.ContainsKey(AnnotationWriter.AreaKey) => ReadCloud(annotation),
                "/Ink" when IsSeeThrough(annotation) => ReadHighlight(annotation),
                "/Ink" => ReadPen(annotation),
                "/Line" when annotation.Elements.GetName("/IT") == "/LineDimension" => ReadMeasure(annotation, MeasureKind.Distance, "/L"),
                "/Line" when !annotation.Elements.ContainsKey("/IT") => ReadLine(annotation),
                // A pasted picture is a rectangle whose appearance shows it: it becomes a sheet of that appearance.
                "/Square" when DrawsImage(annotation) => IsCloud(annotation) ? null : ReadPicture(annotation, page),
                // Cloudy or see-through rectangles stay untouched: redrawing them here would lose the bumps or make them opaque.
                "/Square" when !IsCloud(annotation) && !IsSeeThrough(annotation) => ReadRectangle(annotation),
                "/PolyLine" when annotation.Elements.GetName("/IT") == "/PolyLineDimension" => ReadMeasure(annotation, MeasureKind.Length, "/Vertices"),
                "/Polygon" when annotation.Elements.GetName("/IT") == "/PolygonDimension" => ReadMeasure(annotation, MeasureKind.Area, "/Vertices"),
                _ => null,
            };
            if (markup != null && annotation.Elements.ContainsKey(AnnotationWriter.FontKey)) markup.Font = annotation.Elements.GetString(AnnotationWriter.FontKey);
            if (markup != null && annotation.Elements.ContainsKey("/Subj")) markup.Subject = annotation.Elements.GetString("/Subj");
            return markup;
        }
        catch (Exception exception) when (exception is InvalidCastException or IndexOutOfRangeException or ArgumentException or FormatException)
        {
            return null; // malformed: leave it in the file as it is
        }
    }

    static Markup? ReadCad(PdfDictionary annotation, PdfDictionary cad)
    {
        CadMarkup? markup = cad.Elements.GetName("/Kind") switch
        {
            "/Line" when cad.Elements.GetObject("/Points") is PdfArray points && Points(points) is { Count: >= 2 } line =>
                new CadLineMarkup
                {
                    Points = line, Closed = cad.Elements.GetBoolean("/Closed"),
                    Style = cad.Elements.ContainsKey("/Style") ? Enum.Parse<AreaLineStyle>(cad.Elements.GetName("/Style").TrimStart('/')) : AreaLineStyle.Solid,
                    DashMmPerPoint = DashScaleOf(annotation),
                },
            "/Circle" when cad.Elements.GetObject("/Center") is PdfArray center && Points(center) is [var middle] =>
                new CadCircleMarkup { Center = middle, Radius = cad.Elements.GetReal("/Radius") },
            "/Dimension" when cad.Elements.GetObject("/Points") is PdfArray points && Points(points) is [var start, var end] && start != end =>
                new CadDimensionMarkup
                {
                    Start = start, End = end, Offset = cad.Elements.GetReal("/Offset"), MmPerPoint = cad.Elements.GetReal("/Scale"),
                    TextSize = cad.Elements.ContainsKey("/TextSize") ? cad.Elements.GetReal("/TextSize") : CadDimensionMarkup.DefaultTextSize,
                    Ending = annotation.Elements.GetObject("/LE") is PdfArray { Elements.Count: > 0 } ends ? EndingOf(ends.Elements.GetName(0)) : LineEnding.Tick, // older files: ticks
                },
            "/Hatch" when cad.Elements.GetObject("/Points") is PdfArray points && Points(points) is { Count: >= 3 } boundary =>
                new CadHatchMarkup
                {
                    Boundary = boundary, Spacing = cad.Elements.GetReal("/Spacing"), AngleDegrees = cad.Elements.GetReal("/Angle"),
                    Pattern = cad.Elements.ContainsKey("/Pattern") ? Enum.Parse<HatchPattern>(cad.Elements.GetName("/Pattern").TrimStart('/')) : HatchPattern.Lines,
                },
            _ => null,
        };
        if (markup == null) return null;
        if (markup is IFillable shape) ReadFill(annotation, shape);
        if (markup is CadHatchMarkup hatch) hatch.FillOpacity = FillOpacityOf(annotation);
        markup.Color = ColorOf(annotation) ?? "#000000";
        markup.LineWidth = LineWidthOf(annotation);
        if (annotation.Elements.ContainsKey(AnnotationWriter.FontKey)) markup.Font = annotation.Elements.GetString(AnnotationWriter.FontKey); // a dimension's value
        return markup;
    }

    static Markup? ReadSheet(PdfDictionary annotation, PdfDictionary sheet)
    {
        if (sheet.Elements.GetObject("/Source") is not PdfDictionary { Stream: { } source }
            || sheet.Elements.GetObject("/Corners") is not PdfArray corners || Points(corners) is not [var topLeft, var bottomRight]
            || sheet.Elements.GetObject("/Size") is not PdfArray { Elements.Count: 2 } size
            || sheet.Elements.GetObject("/Clip") is not PdfArray { Elements.Count: 4 } clip) return null;
        return new PlacedSheetMarkup
        {
            Source = source.UnfilteredValue, SourceWidth = size.Elements.GetReal(0), SourceHeight = size.Elements.GetReal(1),
            TopLeft = topLeft, BottomRight = bottomRight,
            ClipLeft = clip.Elements.GetReal(0), ClipTop = clip.Elements.GetReal(1), ClipRight = clip.Elements.GetReal(2), ClipBottom = clip.Elements.GetReal(3),
            Opacity = sheet.Elements.GetReal("/Opacity"), Tinted = sheet.Elements.GetBoolean("/Tinted"), KeepsWhite = sheet.Elements.GetBoolean("/KeepsWhite"),
            Color = ColorOf(annotation) ?? "#1E88E5",
        };
    }

    /// <summary>
    /// A picture pasted in another viewer, where it shows, its <see cref="PlacedSheetMarkup.Source"/> still empty:
    /// <see cref="MarkupFile.Load(byte[])"/> fills it in with <see cref="PlacedSheet.FromAppearance"/>.
    /// </summary>
    static PlacedSheetMarkup ReadPicture(PdfDictionary annotation, PageGeometry page)
    {
        var form = (PdfDictionary)((PdfDictionary)annotation.Elements.GetObject("/AP")!).Elements.GetObject("/N")!;
        var box = PlacedSheet.AppearanceBox(form);
        var (width, height) = page.Rotation % 180 == 0 ? (box.Right - box.Left, box.Top - box.Bottom) : (box.Top - box.Bottom, box.Right - box.Left);
        var rect = annotation.Elements.GetRectangle("/Rect");
        var shown = page.ToView( // viewers stretch the appearance over /Rect
new PdfRect(Math.Min(rect.X1, rect.X2), Math.Min(rect.Y1, rect.Y2), Math.Max(rect.X1, rect.X2), Math.Max(rect.Y1, rect.Y2)));
        return new PlacedSheetMarkup
        {
            SourceWidth = width, SourceHeight = height,
            TopLeft = page.ToPdf(shown.TopLeft), BottomRight = page.ToPdf(new ViewPoint(shown.Right, shown.Bottom)),
            Opacity = annotation.Elements.ContainsKey("/CA") ? annotation.Elements.GetReal("/CA") : 1,
            KeepsWhite = true,
            Color = ColorOf(annotation) ?? "#1E88E5",
        };
    }

    static Markup ReadFreeText(PdfDictionary annotation, PageGeometry page)
    {
        string text = annotation.Elements.GetString("/Contents").Replace("\r\n", "\n").Replace('\r', '\n');
        string defaultAppearance = annotation.Elements.GetString("/DA");
        double fontSize = FontSizeIn(defaultAppearance) ?? 12;
        string color = FillColorIn(defaultAppearance) ?? ColorOf(annotation) ?? "#E53935";
        var calloutLines = CalloutLines(annotation);
        var textBox = page.ToView(TextBox(annotation, calloutLines.FirstOrDefault()?[^1]));
        // A callout another viewer wrote has a box unless marked otherwise; text without a leader has one only when marked.
        bool hasBorder = annotation.Elements.ContainsKey(AnnotationWriter.BorderKey) || (calloutLines.Count > 0 && !annotation.Elements.ContainsKey(AnnotationWriter.NoBorderKey));
        double lineWidth = LineWidthOf(annotation);
        // Another viewer hides a callout's box with a border width of 0 and still draws its leader. Here that width is the
        // leader's too, and 0 draws nothing on screen: such a callout reads without a box, its leader at a leader's weight.
        if (calloutLines.Count > 0 && lineWidth == 0 && !annotation.Elements.ContainsKey(AnnotationWriter.BorderKey))
            (hasBorder, lineWidth) = (false, LabelGeometry.LeaderWidth);
        var label = new TextMarkup
        {
            TextPosition = page.ToPdf(textBox.TopLeft), Text = WrappedToBox(annotation, text, fontSize, textBox.Width - 2 * LabelGeometry.TextInset(hasBorder, lineWidth)),
            FontSize = fontSize, Color = color, LineWidth = lineWidth, HasBorder = hasBorder,
            Align = AlignOf(annotation.Elements.GetInteger("/Q")),
        };
        ReadFill(annotation, label);
        // Other viewers fill the box with /C. PurpleStreamPDF once wrote a callout's text colour there: that is no fill.
        if (label.FillColor == null && ColorOf(annotation) is { } background && background != color) label.FillColor = background;
        if (annotation.Elements.GetObject(AnnotationWriter.TextBoxKey) is PdfArray { Elements.Count: 2 } box)
            (label.BoxWidth, label.BoxHeight) = (box.Elements.GetReal(0), box.Elements.GetReal(1));
        label.VerticalAlign = VerticalAlignOf(annotation.Elements.GetInteger(AnnotationWriter.VerticalAlignKey));
        if (Enum.TryParse(annotation.Elements.GetName(AnnotationWriter.BorderStyleKey).TrimStart('/'), out AreaLineStyle borderStyle)
            && borderStyle is AreaLineStyle.Dashed or AreaLineStyle.DashDot or AreaLineStyle.Cloud) label.BorderStyle = borderStyle;
        if (annotation.Elements.GetObject(AnnotationWriter.TurnKey) is PdfArray { Elements.Count: 4 } turn)
            (label.Rotation, label.TextPosition) = (turn.Elements.GetReal(0), new PdfPoint(turn.Elements.GetReal(2), turn.Elements.GetReal(3)));
        var frame = LabelGeometry.Frame(label, page);
        label.Leaders = [.. calloutLines.Select(line => new TextLeader(line[0],
            line.Count == 3 && CadGeometry.Distance(line[1], line[2]) > 0.01 ? line[1] : null, // a break point on the start is a straight leader
            LabelGeometry.NearestBoxPoint(frame, page.ToView(line[^1]), label.Rotation)))]; // where it leaves the box
        if (calloutLines.Count > 0)
            label.Ending = annotation.Elements.GetName("/LE") is "" ? LineEnding.Arrow : EndingOf(annotation.Elements.GetName("/LE")); // as before: no /LE read as an arrow
        return label;
    }

    /// <summary>A callout's leaders, each tip, break point (if bent) and start: all of them if it has more than one, else /CL.</summary>
    static List<List<PdfPoint>> CalloutLines(PdfDictionary annotation)
    {
        if (annotation.Elements.GetName("/IT") != "/FreeTextCallout") return [];
        static List<PdfPoint>? Line(PdfItem? item) => AnnotationReader.Resolve(item) is PdfArray { Elements.Count: 4 or 6 } numbers ? Points(numbers) : null;
        if (annotation.Elements.GetObject(AnnotationWriter.MoreLeadersKey) is PdfArray { Elements.Count: > 0 } all
            && all.Elements.Select(Line).ToList() is var lines && lines.All(line => line != null))
            return [.. lines.Select(line => line!)];
        return Line(annotation.Elements.GetObject("/CL")) is { } first ? [first] : [];
    }

    /// <summary>
    /// Another viewer wraps text to its box, but here text breaks only at line breaks: the box's wrapping becomes line breaks,
    /// so the note keeps its shape when edited, moved or restyled. Text PurpleStreamPDF wrote already fits its box (1 pt spare
    /// for rounding); in a font of its own it is measured in that font, so it is left as it is.
    /// </summary>
    static string WrappedToBox(PdfDictionary annotation, string text, double fontSize, double width) =>
        annotation.Elements.ContainsKey(AnnotationWriter.FontKey) ? text : TextLayout.Wrap(text, fontSize, width + 1);

    static Markup? ReadCloud(PdfDictionary annotation)
    {
        if (annotation.Elements.GetObject("/Vertices") is not PdfArray numbers) return null;
        var vertices = Points(numbers);
        if (vertices.Count > 3 && vertices[0] == vertices[^1]) vertices.RemoveAt(vertices.Count - 1); // some writers repeat the first point
        if (vertices.Count < 3) return null;
        var cloud = new CloudMarkup { Vertices = vertices, LineWidth = LineWidthOf(annotation) };
        ReadFill(annotation, cloud);
        cloud.Color = OutlineColorOf(annotation, cloud);
        if (annotation.Elements.GetObject(AnnotationWriter.AreaKey) is PdfDictionary area && area.Elements.GetObject("/Points") is PdfArray points)
        {
            cloud.Shape = Enum.Parse<AreaShape>(area.Elements.GetName("/Shape").TrimStart('/'));
            cloud.Style = Enum.Parse<AreaLineStyle>(area.Elements.GetName("/Style").TrimStart('/'));
            cloud.Vertices = Points(points);
        }
        if (annotation.Elements.GetObject(AnnotationWriter.CloudTagKey) is PdfDictionary tag && tag.Elements.GetObject("/At") is PdfArray at)
        {
            cloud.TextPosition = Points(at)[0];
            cloud.Text = annotation.Elements.GetString("/Contents").Replace("\r\n", "\n").Replace('\r', '\n');
            cloud.FontSize = tag.Elements.GetReal("/Size");
            cloud.Ending = tag.Elements.ContainsKey("/End") ? EndingOf(tag.Elements.GetName("/End")) : tag.Elements.GetBoolean("/Arrow") ? LineEnding.Arrow : LineEnding.None;
            if (tag.Elements.ContainsKey("/Start")) cloud.LeaderStart = tag.Elements.GetInteger("/Start");
            if (tag.Elements.GetObject("/Knee") is PdfArray knee) cloud.Knee = Points(knee)[0];
            if (tag.Elements.GetObject("/Tip") is PdfArray tip) cloud.Tip = Points(tip)[0];
            if (tag.Elements.ContainsKey("/Width")) cloud.TagWidth = tag.Elements.GetReal("/Width");
            cloud.Align = AlignOf(tag.Elements.GetInteger("/Q"));
            cloud.VerticalAlign = VerticalAlignOf(tag.Elements.GetInteger("/VAlign"));
            if (tag.Elements.ContainsKey("/Height")) cloud.TagHeight = tag.Elements.GetReal("/Height");
            if (tag.Elements.ContainsKey("/Turn")) cloud.TagRotation = tag.Elements.GetReal("/Turn");
            if (tag.Elements.GetObject("/Leaders") is PdfArray leaders)
                cloud.Leaders = [.. leaders.Elements.Select(Resolve).OfType<PdfDictionary>().Where(entry => entry.Elements.GetObject("/Tip") is PdfArray)
                    .Select(entry => new TextLeader(Points((PdfArray)entry.Elements.GetObject("/Tip")!)[0],
                        entry.Elements.GetObject("/Knee") is PdfArray bend ? Points(bend)[0] : null, entry.Elements.GetInteger("/Start")))];
            if (tag.Elements.ContainsKey("/LW")) cloud.LeaderWidth = tag.Elements.GetReal("/LW");
        }
        return cloud;
    }

    /// <summary>A single see-through ink stroke is a highlight. Multi-stroke ink stays untouched.</summary>
    static Markup? ReadHighlight(PdfDictionary annotation)
    {
        if (SingleInkStroke(annotation) is not { } points) return null;
        return new HighlightMarkup
        {
            Points = points,
            Color = ColorOf(annotation) ?? HighlightMarkup.DefaultColor,
            Thickness = LineWidthOf(annotation),
        };
    }

    /// <summary>A single opaque ink stroke is a pen markup. Multi-stroke ink stays untouched.</summary>
    static Markup? ReadPen(PdfDictionary annotation) =>
        SingleInkStroke(annotation) is { } points
            ? new PenMarkup { Points = points, Color = ColorOf(annotation) ?? NoColor, LineWidth = LineWidthOf(annotation) }
            : null;

    static List<PdfPoint>? SingleInkStroke(PdfDictionary annotation)
    {
        if (annotation.Elements.GetObject("/InkList") is not PdfArray { Elements.Count: 1 } strokes) return null;
        if (Resolve(strokes.Elements[0]) is not PdfArray numbers) return null;
        var points = Points(numbers);
        return points.Count == 0 ? null : points;
    }

    static Markup? ReadLine(PdfDictionary annotation)
    {
        if (annotation.Elements.GetObject("/L") is not PdfArray numbers || Points(numbers) is not [var start, var end]) return null;
        var lineEndings = annotation.Elements.GetObject("/LE") as PdfArray;
        return new LineMarkup
        {
            Start = start, End = end,
            StartEnding = lineEndings is { Elements.Count: > 0 } ? EndingOf(lineEndings.Elements.GetName(0)) : LineEnding.None,
            Ending = lineEndings is { Elements.Count: > 1 } ? EndingOf(lineEndings.Elements.GetName(1)) : LineEnding.None,
            Color = ColorOf(annotation) ?? NoColor, LineWidth = LineWidthOf(annotation),
            // A dashed border: dash-dot if the pattern has two dashes of different lengths, as this writes it, else plain dashes.
            Style = annotation.Elements.GetObject("/BS") is PdfDictionary border && border.Elements.GetName("/S") == "/D"
                ? border.Elements.GetObject("/D") is PdfArray { Elements.Count: 4 } pattern && pattern.Elements.GetReal(0) != pattern.Elements.GetReal(2) ? AreaLineStyle.DashDot : AreaLineStyle.Dashed
                : AreaLineStyle.Solid,
            DashMmPerPoint = DashScaleOf(annotation),
        };
    }

    static double? DashScaleOf(PdfDictionary annotation) =>
        annotation.Elements.ContainsKey(AnnotationWriter.DashScaleKey) && annotation.Elements.GetReal(AnnotationWriter.DashScaleKey) is > 0 and var scale ? scale : null;

    /// <summary>/Rect less /RD is the outer edge of the stroke; the rectangle's corners are on the middle of it. No border (width 0) is a mask.</summary>
    static Markup ReadRectangle(PdfDictionary annotation)
    {
        double lineWidth = LineWidthOf(annotation), half = lineWidth / 2;
        var outerEdge = TextBox(annotation);
        var rectangle = new RectangleMarkup
        {
            Corner1 = new(outerEdge.Left + half, outerEdge.Bottom + half),
            Corner2 = new(outerEdge.Right - half, outerEdge.Top - half),
            LineWidth = lineWidth > 0 ? lineWidth : 1, HasOutline = lineWidth > 0,
        };
        ReadFill(annotation, rectangle);
        rectangle.Color = OutlineColorOf(annotation, rectangle);
        return rectangle;
    }

    /// <summary>
    /// A shape's outline colour. One without (an empty /C, or none) takes that of its fill, so it looks the same when it is
    /// drawn again. It isn't read as a shape without an outline: that is a mask, which Apply redactions acts on.
    /// </summary>
    static string OutlineColorOf(PdfDictionary annotation, IFillable shape) => ColorOf(annotation) ?? shape.FillColor ?? NoColor;

    static double FillOpacityOf(PdfDictionary annotation) =>
        annotation.Elements.ContainsKey(AnnotationWriter.FillOpacityKey) ? Math.Clamp(annotation.Elements.GetReal(AnnotationWriter.FillOpacityKey), 0, 1) : 1;

    /// <summary>A solid fill from /IC, or a patterned one from <see cref="AnnotationWriter.FillKey"/>.</summary>
    static void ReadFill(PdfDictionary annotation, IFillable shape)
    {
        if (annotation.Elements.GetObject(AnnotationWriter.FillKey) is PdfDictionary fill)
        {
            shape.FillColor = HexOf(fill.Elements.GetObject("/Color") as PdfArray);
            shape.FillPattern = Enum.Parse<HatchPattern>(fill.Elements.GetName("/Pattern").TrimStart('/'));
            if (fill.Elements.ContainsKey("/Scale")) shape.FillScale = fill.Elements.GetReal("/Scale"); // files from before the scale have 1
        }
        else shape.FillColor = HexOf(annotation.Elements.GetObject("/IC") as PdfArray);
        shape.FillOpacity = FillOpacityOf(annotation);
    }

    /// <summary>How lines line up for a PDF quadding (/Q): 0 left, 1 centred, 2 right.</summary>
    static TextAlign AlignOf(int quadding) => quadding switch { 1 => TextAlign.Center, 2 => TextAlign.Right, _ => TextAlign.Left };

    static TextVerticalAlign VerticalAlignOf(int value) => value is 1 or 2 ? (TextVerticalAlign)value : TextVerticalAlign.Top;

    static List<PdfPoint> Points(PdfArray numbers)
    {
        var points = new List<PdfPoint>();
        for (int i = 0; i + 1 < numbers.Elements.Count; i += 2)
            points.Add(new PdfPoint(numbers.Elements.GetReal(i), numbers.Elements.GetReal(i + 1)));
        return points;
    }

    /// <summary>A measurement whose scale PurpleStreamPDF understands; any other stays untouched in the file.</summary>
    static Markup? ReadMeasure(PdfDictionary annotation, MeasureKind kind, string pointsKey)
    {
        if (annotation.Elements.GetObject(pointsKey) is not PdfArray numbers) return null;
        if (MeasureDictionary.MmPerPoint(annotation.Elements["/Measure"]) is not { } mmPerPoint) return null;
        var points = Points(numbers);
        int minimum = kind == MeasureKind.Area ? 3 : 2;
        if (points.Count < minimum || (kind == MeasureKind.Distance && points.Count != 2)) return null;
        return new MeasureMarkup
        {
            Kind = kind, Points = points, MmPerPoint = mmPerPoint,
            Color = ColorOf(annotation) ?? NoColor, LineWidth = LineWidthOf(annotation),
        };
    }

    /// <summary>A /LE name as one of PurpleStreamPDF's endings: filled shapes count as a dot.</summary>
    static LineEnding EndingOf(string name) => name switch
    {
        "/ClosedArrow" or "/OpenArrow" => LineEnding.Arrow, "/Circle" or "/Square" or "/Diamond" => LineEnding.Dot, "/Slash" => LineEnding.Tick, _ => LineEnding.None,
    };

    static bool IsSeeThrough(PdfDictionary annotation) =>
        annotation.Elements.ContainsKey("/CA") && annotation.Elements.GetReal("/CA") < 1;

    /// <summary>True if the annotation's appearance shows a picture (a pasted image), possibly inside nested forms.</summary>
    static bool DrawsImage(PdfDictionary annotation) =>
        (annotation.Elements.GetObject("/AP") as PdfDictionary)?.Elements.GetObject("/N") is PdfDictionary appearance && HasImage(appearance, 4);

    static bool HasImage(PdfDictionary form, int depth)
    {
        if (depth == 0 || (form.Elements.GetObject("/Resources") as PdfDictionary)?.Elements.GetObject("/XObject") is not PdfDictionary objects) return false;
        foreach (var item in objects.Elements.Values)
            if (Resolve(item) is PdfDictionary inner
                && (inner.Elements.GetName("/Subtype") == "/Image" || HasImage(inner, depth - 1))) return true;
        return false;
    }

    /// <summary>The object a reference points to, or the item itself if it is no reference.</summary>
    internal static PdfItem? Resolve(PdfItem? item) => item is PdfSharp.Pdf.Advanced.PdfReference reference ? reference.Value : item;

    static bool IsCloud(PdfDictionary annotation) =>
        annotation.Elements.GetName("/IT") == "/PolygonCloud"
        || (annotation.Elements.GetObject("/BE") as PdfDictionary)?.Elements.GetName("/S") == "/C";

    /// <summary>
    /// /Rect shrunk by /RD: the box around the text, without the callout line. Viewers write /RD as left, bottom, right, top;
    /// PurpleStreamPDF once wrote left, top, right, bottom. A callout's leader starts on its box (<paramref name="leaderStart"/>),
    /// which tells the two apart.
    /// </summary>
    static PdfRect TextBox(PdfDictionary annotation, PdfPoint? leaderStart = null)
    {
        var rect = annotation.Elements.GetRectangle("/Rect");
        double left = Math.Min(rect.X1, rect.X2), right = Math.Max(rect.X1, rect.X2);
        double bottom = Math.Min(rect.Y1, rect.Y2), top = Math.Max(rect.Y1, rect.Y2);
        if (annotation.Elements.GetObject("/RD") is not PdfArray { Elements.Count: 4 } differences) return new PdfRect(left, bottom, right, top);
        double[] d = [.. Enumerable.Range(0, 4).Select(differences.Elements.GetReal)];
        var box = new PdfRect(left + d[0], bottom + d[1], right - d[2], top - d[3]);
        var olderBox = box with { Bottom = bottom + d[3], Top = top - d[1] };
        return leaderStart is { } start && DistanceToEdge(olderBox, start) < DistanceToEdge(box, start) ? olderBox : box;
    }

    static double DistanceToEdge(PdfRect box, PdfPoint point)
    {
        double outsideX = Math.Max(Math.Max(box.Left - point.X, point.X - box.Right), 0);
        double outsideY = Math.Max(Math.Max(box.Bottom - point.Y, point.Y - box.Top), 0);
        return outsideX > 0 || outsideY > 0
            ? Math.Sqrt(outsideX * outsideX + outsideY * outsideY)
            : Math.Min(Math.Min(point.X - box.Left, box.Right - point.X), Math.Min(point.Y - box.Bottom, box.Top - point.Y));
    }

    static double LineWidthOf(PdfDictionary annotation) =>
        annotation.Elements.GetObject("/BS") is PdfDictionary borderStyle && borderStyle.Elements.ContainsKey("/W")
            ? borderStyle.Elements.GetReal("/W")
            : 1;

    /// <summary>The colour of a line that has none in the file: black, as PDFium draws it.</summary>
    const string NoColor = "#000000";

    static string? ColorOf(PdfDictionary annotation) => HexOf(annotation.Elements.GetObject("/C") as PdfArray);

    static string? HexOf(PdfArray? color) => color == null ? null : HexOf([.. Enumerable.Range(0, color.Elements.Count).Select(color.Elements.GetReal)]);

    /// <summary>A PDF colour by its number of components: 1 is grey, 3 is RGB, 4 is CMYK. Null for none, which means no colour.</summary>
    static string? HexOf(double[] color) => color switch
    {
        [var grey] => ToHex(grey, grey, grey),
        [var red, var green, var blue] => ToHex(red, green, blue),
        [var cyan, var magenta, var yellow, var black] => ToHex((1 - cyan) * (1 - black), (1 - magenta) * (1 - black), (1 - yellow) * (1 - black)),
        _ => null,
    };

    static double? FontSizeIn(string defaultAppearance) =>
        FontSizePattern().Match(defaultAppearance) is { Success: true } match ? ParseNumber(match.Groups[1].Value) : null;

    static string? FillColorIn(string defaultAppearance) =>
        FillColorPattern().Match(defaultAppearance) is { Success: true } match
            ? HexOf([.. match.Groups["number"].Captures.Select(number => ParseNumber(number.Value))])
            : null;

    static double ParseNumber(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    static string ToHex(double red, double green, double blue) =>
        $"#{ToByte(red):X2}{ToByte(green):X2}{ToByte(blue):X2}";

    static int ToByte(double component) => (int)Math.Round(Math.Clamp(component, 0, 1) * 255);

    [GeneratedRegex(@"([\d.]+)\s+Tf")]
    private static partial Regex FontSizePattern();

    // Three numbers and rg, one and g (grey) or four and k (CMYK).
    [GeneratedRegex(@"(?:(?:(?<number>[\d.]+)\s+){3}rg|(?<number>[\d.]+)\s+g|(?:(?<number>[\d.]+)\s+){4}k)(?!\w)")]
    private static partial Regex FillColorPattern();
}
