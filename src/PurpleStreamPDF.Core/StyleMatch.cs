namespace PurpleStreamPDF.Core;

/// <summary>
/// Match properties: one markup's style put on another, as far as the other can take it: line to line (colour, weight,
/// line style, ending), fill to fill (colour, fill type, opacity, pattern scale), text to text (font, size, alignment, border).
/// Placed sheets and dimensions (styled from Settings) are left out.
/// </summary>
public static class StyleMatch
{
    public static bool CanMatch(Markup markup) => markup is not (PlacedSheetMarkup or CadDimensionMarkup);

    /// <summary>Gives <paramref name="target"/> the style of <paramref name="source"/> that it can take. True if anything changed.</summary>
    public static bool Apply(Markup source, Markup target)
    {
        if (source == target || !CanMatch(source) || !CanMatch(target)) return false;
        string before = target.Fingerprint();
        var fill = FillOf(source);
        if (target is CadHatchMarkup hatch)
        {
            // A hatch is all fill: its colour is the fill colour.
            if (fill is ({ } color, var pattern, var opacity, var scale)) (hatch.Color, hatch.Pattern, hatch.FillOpacity, hatch.Spacing) = (color, pattern, opacity, CadHatchMarkup.DefaultSpacing * scale);
        }
        else
        {
            if (source is not CadHatchMarkup) (target.Color, target.LineWidth) = (source.Color, source.LineWidth);
            if (target is IFillable shape && fill is (var color, var pattern, var opacity, var scale) && !Redaction.IsMask(target))
                (shape.FillColor, shape.FillPattern, shape.FillOpacity, shape.FillScale) = (color, pattern, opacity, scale);
        }

        if (LineStyleOf(source) is { } style)
            switch (target)
            {
                case CloudMarkup area: area.Style = style; break;
                case LineMarkup line when IsLineStyle(style): line.Style = style; break;
                case CadLineMarkup cadLine when IsLineStyle(style): cadLine.Style = style; break;
            }
        if (EndingOf(source) is { } ending)
            switch (target)
            {
                case TextMarkup { Leaders.Count: > 0 } tag: tag.Ending = ending; break;
                case LineMarkup line: line.Ending = ending; break;
                case CloudMarkup { TextPosition: not null } callout: callout.Ending = ending; break;
            }

        if (source is LineMarkup { StartEnding: var tail } && target is LineMarkup targetLine) targetLine.StartEnding = tail;
        if (TakesFont(source) && TakesFont(target)) target.Font = source.Font;
        if (FontSizeOf(source) is { } size)
            switch (target)
            {
                case TextMarkup text: text.FontSize = size; break;
                case CloudMarkup { TextPosition: not null } callout: callout.FontSize = size; break;
            }
        if (AlignOf(source) is { } align)
            switch (target)
            {
                case TextMarkup text: text.Align = align; break;
                case CloudMarkup { TextPosition: not null } callout: callout.Align = align; break;
            }
        if (VerticalAlignOf(source) is { } verticalAlign)
            switch (target)
            {
                case TextMarkup text: text.VerticalAlign = verticalAlign; break;
                case CloudMarkup { TextPosition: not null } callout: callout.VerticalAlign = verticalAlign; break;
            }
        if (source is TextMarkup sourceText && target is TextMarkup targetText) (targetText.HasBorder, targetText.BorderStyle) = (sourceText.HasBorder, sourceText.BorderStyle);
        return target.Fingerprint() != before;
    }

    /// <summary>The fill a markup gives: a closed shape's (its colour null for "no fill") or a hatch's; null if it has none to give.</summary>
    static (string? Color, HatchPattern Pattern, double Opacity, double Scale)? FillOf(Markup markup) => markup switch
    {
        CadHatchMarkup hatch => (hatch.Color, hatch.Pattern, hatch.FillOpacity, hatch.Spacing / CadHatchMarkup.DefaultSpacing),
        IFillable { CanFill: true } shape when !Redaction.IsMask(markup) => (shape.FillColor, shape.FillPattern, shape.FillOpacity, shape.FillScale),
        _ => null,
    };

    static AreaLineStyle? LineStyleOf(Markup markup) => markup switch
    {
        CloudMarkup area => area.Style, LineMarkup line => line.Style, CadLineMarkup line => line.Style, _ => null,
    };

    static bool IsLineStyle(AreaLineStyle style) => style is AreaLineStyle.Solid or AreaLineStyle.Dashed or AreaLineStyle.DashDot;

    static LineEnding? EndingOf(Markup markup) => markup switch
    {
        TextMarkup { Leaders.Count: > 0 } tag => tag.Ending, LineMarkup line => line.Ending, CloudMarkup { TextPosition: not null } callout => callout.Ending, _ => null,
    };

    /// <summary>How a text's or callout's lines line up; null for markups without text lines.</summary>
    public static TextAlign? AlignOf(Markup markup) => markup switch
    {
        TextMarkup text => text.Align,
        CloudMarkup { TextPosition: not null } callout => callout.Align,
        _ => null,
    };

    /// <summary>Where a text's or callout's lines sit in its box, up and down; null for markups without text lines.</summary>
    public static TextVerticalAlign? VerticalAlignOf(Markup markup) => markup switch
    {
        TextMarkup text => text.VerticalAlign,
        CloudMarkup { TextPosition: not null } callout => callout.VerticalAlign,
        _ => null,
    };

    static bool TakesFont(Markup markup) => markup is TextMarkup or MeasureMarkup or CloudMarkup { TextPosition: not null };

    static double? FontSizeOf(Markup markup) => markup switch
    {
        TextMarkup text => text.FontSize, CloudMarkup { TextPosition: not null } callout => callout.FontSize, _ => null,
    };
}
