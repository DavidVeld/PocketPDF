namespace PurpleStreamPDF.Core;

/// <summary>
/// The release notes, WhatsNew.md next to the program: a "## heading" per version, newest first, with a "- line" per
/// change. Notes not yet released go under "## Next", which a build shows as its own version. After an update the
/// app shows the lines the new copy's notes have and the old copy's didn't, so every version skipped is covered,
/// and a line already seen isn't shown again even if it stayed under Next past a release.
/// </summary>
public static class WhatsNew
{
    public const string FileName = "WhatsNew.md";
    /// <summary>The heading for notes not yet released; shown as the version of the build that carries them.</summary>
    public const string NextHeading = "Next";

    public sealed record Section(string Heading, IReadOnlyList<string> Items);

    /// <summary>
    /// The sections in the notes, in order. A line starting "- " or "* " is a change; an indented line carries on the
    /// change above it. Anything else (a title, a blank line, a sentence about the file) is left out.
    /// </summary>
    public static List<Section> Parse(string? text)
    {
        var sections = new List<Section>();
        List<string>? items = null;
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.TrimEnd('\r', ' ', '\t');
            string trimmed = line.TrimStart();
            if (line.StartsWith("## "))
            {
                items = [];
                sections.Add(new Section(line[3..].Trim(), items));
            }
            else if (items == null || trimmed.Length == 0) continue;
            else if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ")) items.Add(trimmed[2..].Trim());
            else if (line.Length > trimmed.Length && items.Count > 0) items[^1] += " " + trimmed;
        }
        return sections;
    }

    /// <summary>
    /// What's new to someone who had the <paramref name="oldNotes"/> and now has the <paramref name="newNotes"/>: the
    /// lines they didn't have, under their version, sections without any left out. Old notes that aren't there (a copy
    /// from before the notes) give only the newest section. Next is named as <paramref name="newVersion"/>.
    /// </summary>
    public static List<Section> Since(string? oldNotes, string? newNotes, Version? newVersion)
    {
        var sections = Parse(newNotes);
        if (oldNotes == null) sections = sections.Take(1).ToList();
        var seen = Parse(oldNotes).SelectMany(section => section.Items).Select(Key).ToHashSet();
        return sections
            .Select(section => new Section(Name(section.Heading, newVersion), section.Items.Where(item => !seen.Contains(Key(item))).ToList()))
            .Where(section => section.Items.Count > 0).ToList();
    }

    /// <summary>The newest <paramref name="count"/> sections of the notes, for Help ▸ What's new.</summary>
    public static List<Section> Latest(string? notes, Version? version, int count) =>
        Parse(notes).Take(count).Select(section => new Section(Name(section.Heading, version), section.Items)).ToList();

    /// <summary>The sections written back as notes, to hand to the updated copy.</summary>
    public static string Write(IEnumerable<Section> sections) =>
        string.Join("\n", sections.Select(section => $"## {section.Heading}\n" + string.Concat(section.Items.Select(item => $"- {item}\n"))));

    /// <summary>A heading as shown: Version 0.1.240 for a version number, Next as this build's version, anything else as written.</summary>
    public static string Title(string heading) => Version.TryParse(heading, out _) ? $"Version {heading}" : heading;

    static string Name(string heading, Version? version) =>
        heading.Equals(NextHeading, StringComparison.OrdinalIgnoreCase) && version != null ? version.ToString() : heading;

    /// <summary>A line as compared: wording changed only in spacing or case is the same line.</summary>
    static string Key(string item) => string.Join(' ', item.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>The notes in the folder; null if it has none or they can't be read.</summary>
    public static string? Read(string folder)
    {
        try
        {
            string path = Path.Combine(folder, FileName);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
