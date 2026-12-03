using System.Text.RegularExpressions;

namespace PurpleStreamPDF.Core;

/// <summary>
/// The company's fill colours, from a text file the user can edit: one per line, the colour as #RRGGBB and then its name.
/// Any other line (a heading, a note, an empty line) is skipped, so the file can explain itself.
/// </summary>
public static class CompanyColours
{
    /// <summary>The file as first written: the cut colours of the material key (the hatched ones by their colour fill).</summary>
    public const string DefaultText = """
        Company fill colours, listed in the fill picker after Company colours.
        One per line: the colour as #RRGGBB, then its name. Other lines are skipped. Save, then pick Company colours again.

        #E1D5E7 Existing structure
        #FFA6A6 Demolition extent
        #C0C0C0 Reinforced concrete
        #F0F0F0 Mass concrete
        #C9C9A1 Precast concrete
        #D6E6FF Water resistant concrete
        #FF5722 Steel
        #6EB4FF Steel galvanised
        #F6D5B8 Timber
        #F6D5B8 Plywood
        #F8EAEA Masonry
        #F6D5B8 CLT
        #F6D5B8 Glulam
        #FFA98C Steel light and metaldeck
        #00994C Steel reused
        """;

    /// <summary>The colours in <paramref name="text"/>, in order, each as an upper-case #RRGGBB with its name (the colour itself if it has none).</summary>
    public static List<(string Hex, string Name)> Parse(string text) =>
        [.. text.Split('\n')
            .Select(line => Regex.Match(line.Trim(), @"^(#[0-9A-Fa-f]{6})\b\s*(.*)$"))
            .Where(match => match.Success)
            .Select(match => (match.Groups[1].Value.ToUpperInvariant(), match.Groups[2].Value.Trim() is { Length: > 0 } name ? name : match.Groups[1].Value.ToUpperInvariant()))];
}
