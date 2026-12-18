namespace PurpleStreamPDF.Core;

/// <summary>A command that letters typed one after the other can start: its id in the shortcut file, its name, and its keys out of the box.</summary>
public sealed record ShortcutCommand(string Id, string Name, string DefaultKeys);

/// <summary>
/// Letter shortcuts: each command has one or more short runs of letters (MV, CO) typed quickly one after the other.
/// Kept in a plain text file, one command per line: <c>Move = MV</c>, or <c>Copy = CO, CC</c> for two.
/// </summary>
public sealed class ShortcutMap
{
    /// <summary>Every command with a shortcut, in the order the file and the settings list them. A new command goes here.</summary>
    public static readonly ShortcutCommand[] Commands =
    [
        new("Select", "Select", "MD"),
        new("SelectText", "Select text", "ST"),
        new("CreateSimilar", "Create similar", "CS"),
        new("MatchProperties", "Match properties", "MA"),
        new("Move", "Move", "MV"),
        new("Copy", "Copy", "CO, CC"),
        new("Rotate", "Rotate", "RO"),
        new("Mirror", "Mirror (draw a line)", "DM"),
        new("MirrorPick", "Mirror (pick a line)", "MM"),
        new("ToFront", "Bring to front", "FF"),
        new("Up", "Bring forward", "FW"),
        new("Down", "Send backward", "BW"),
        new("ToBack", "Send to back", "BB"),
        new("AlignLeft", "Align left", "AL"),
        new("AlignCentre", "Align centre", "AC"),
        new("AlignRight", "Align right", "AR"),
        new("AlignTop", "Align top", "AT"),
        new("AlignMiddle", "Align middle", "AM"),
        new("AlignBottom", "Align bottom", "AB"),
        new("SpreadAcross", "Distribute horizontally", "DH"),
        new("SpreadDown", "Distribute vertically", "DV"),
        new("AlignWidths", "Align text box widths", "AW"),
        new("RemoveLeader", "Remove leaders", "RL"),
        new("Text", "Text", "TX"),
        new("Callout", "Callout", "CA"),
        new("Tag", "Tag", "TG"),
        new("Cloud", "Cloud", "CL"),
        new("Pen", "Pen", "PE"),
        new("Highlight", "Highlight", "HL"),
        new("Line", "Line", "LI"),
        new("Rectangle", "Rectangle", "RT"),
        new("Mask", "Mask", "MK"),
        new("Measure", "Measure", "ME"),
        new("Calibrate", "Calibrate", "CB"),
        new("RescaleDashes", "Refresh to scale", "RF"),
        new("CadLine", "CAD line", "DL"),
        new("CadRectangle", "CAD rectangle", "DR"),
        new("CadCircle", "CAD circle", "CI"),
        new("CadOffset", "CAD offset", "OF"),
        new("CadTrim", "CAD trim", "TR"),
        new("CadFillet", "CAD fillet or chamfer", "FI"),
        new("CadHatch", "CAD hatch", "HA"),
        new("CadDimension", "CAD dimension", "DI"),
        new("CadJoin", "Join CAD lines", "JN"),
        new("CadExplode", "Explode CAD polylines", "EX"),
        new("Search", "Search", "FR"),
        new("Layers", "Layers", "LA"),
        new("Fit", "Fit the page in the window", "ZF, ZE"),
        new("Properties", "Properties", "PP"),
        new("Delete", "Delete", "DE"),
        new("SelectAll", "Select all", "SA"),
        new("Snap", "Snap on or off", "SO"),
        new("LineWeights", "Line weights on or off", "TL"),
        new("Grid", "Grid and rulers on or off", "GD"),
    ];

    readonly Dictionary<string, List<string>> _keys;

    ShortcutMap(Dictionary<string, List<string>> keys) => _keys = keys;

    public static ShortcutMap Defaults() => new(Commands.ToDictionary(command => command.Id, command => ParseKeys(command.DefaultKeys)!));

    /// <summary>The letter runs that start the command, in capitals; none if it has no shortcut.</summary>
    public IReadOnlyList<string> KeysOf(string id) => _keys.TryGetValue(id, out var keys) ? keys : [];

    public void Set(string id, IEnumerable<string> keys) => _keys[id] = [.. keys];

    /// <summary>
    /// Reads a shortcut file. Lines it doesn't understand, and unknown commands, are skipped; commands it doesn't mention
    /// (new in this version) get their keys out of the box, and <paramref name="complete"/> says so, for the file to be written again.
    /// </summary>
    public static ShortcutMap Parse(string text, out bool complete)
    {
        var map = Defaults();
        var seen = new HashSet<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Split('#')[0];
            int equals = line.IndexOf('=');
            if (equals < 0) continue;
            var id = line[..equals].Trim();
            if (!map._keys.ContainsKey(id) || ParseKeys(line[(equals + 1)..]) is not { } keys) continue;
            map._keys[id] = keys;
            seen.Add(id);
        }
        complete = seen.Count == Commands.Length;
        return map;
    }

    public string Format()
    {
        var lines = new List<string>
        {
            "# PurpleStreamPDF keyboard shortcuts",
            "# Type the letters quickly one after the other (not while typing text). Double-press Alt to see them on the buttons.",
            "# One command per line: Command = LETTERS, or LETTERS, MORE for two. Nothing after = for no shortcut.",
            "# Edit here or in File > Settings > Shortcuts. Letters A to Z only; each run of letters for one command.",
        };
        int width = Commands.Max(command => command.Id.Length);
        lines.AddRange(Commands.Select(command => $"{command.Id.PadRight(width)} = {string.Join(", ", KeysOf(command.Id)),-8} # {command.Name}"));
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>"co, cc" as ["CO", "CC"]; empty for none. Null if any run has anything but letters, or more than three.</summary>
    public static List<string>? ParseKeys(string text)
    {
        var keys = text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(keys => keys.ToUpperInvariant()).Distinct().ToList();
        return keys.All(run => run.Length <= 3 && run.All(letter => letter is >= 'A' and <= 'Z')) ? keys : null;
    }

    /// <summary>What is wrong with these shortcuts (one run of letters on two commands), or null.</summary>
    public string? Problem()
    {
        var clash = _keys.SelectMany(pair => pair.Value.Select(keys => (Keys: keys, Id: pair.Key))).GroupBy(entry => entry.Keys)
            .FirstOrDefault(group => group.Count() > 1);
        return clash == null ? null : $"{clash.Key} is on both {string.Join(" and ", clash.Select(entry => NameOf(entry.Id)))}. Give each its own letters.";
    }

    static string NameOf(string id) => Commands.FirstOrDefault(command => command.Id == id)?.Name ?? id;

    /// <summary>The command that exactly these letters start, or null.</summary>
    public string? Exact(string typed) => _keys.FirstOrDefault(pair => pair.Value.Contains(typed)).Key;

    /// <summary>Whether some command's letters start with these and go on.</summary>
    public bool Starts(string typed) => _keys.Values.Any(keys => keys.Any(run => run.Length > typed.Length && run.StartsWith(typed, StringComparison.Ordinal)));
}

/// <summary>
/// Follows letters as they are typed and says when they make up a shortcut. A command runs as soon as its letters can't
/// go on to another's; otherwise (M with MV also on) it waits for <see cref="Pause"/> without another letter.
/// </summary>
public sealed class KeySequenceReader(ShortcutMap map)
{
    /// <summary>Longer than this between two letters starts afresh.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(900);

    string _typed = "";
    DateTime _last;

    /// <summary>
    /// One letter typed: whether it belongs to a shortcut (else it is left to whatever else uses it), and the command to run
    /// now, if it completes one. A letter that doesn't fit the letters before it starts again from itself.
    /// </summary>
    // shortcut: an exact match waiting on longer ones (M with MV) is dropped if the next letter fits neither; run it then, if anyone binds single letters.
    public (bool Consumed, string? Run) Type(char letter, DateTime now)
    {
        if (now - _last > Pause) _typed = "";
        _last = now;
        letter = char.ToUpperInvariant(letter);
        foreach (var candidate in new[] { _typed + letter, letter.ToString() }.Distinct())
        {
            var exact = map.Exact(candidate);
            bool longer = map.Starts(candidate);
            if (exact == null && !longer) continue;
            _typed = longer ? candidate : "";
            return (true, longer ? null : exact);
        }
        _typed = "";
        return (false, null);
    }

    /// <summary>The pause after the last letter has passed: the command its letters make up, if any, and a fresh start.</summary>
    public string? Paused()
    {
        var run = _typed.Length > 0 ? map.Exact(_typed) : null;
        _typed = "";
        return run;
    }
}
