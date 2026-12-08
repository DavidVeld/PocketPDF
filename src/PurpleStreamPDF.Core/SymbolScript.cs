using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Symbols drawn by a script (a .script file) instead of stored line work: drawing commands in mm, run once for each
/// <c>size</c> line with that size's numbers, so one file draws a whole range. Without size lines it draws one symbol.
/// <code>
/// # a comment
/// size 127x76x13 h=127 b=76     one symbol, named after the file and the size ("UB 127x76x13"), with its numbers
/// size UKB 610x178x82 h=598.6   one named its own family instead ("UKB 610x178x82")
/// move x y                      starts a new line
/// line x y                      a straight line to x,y
/// arc cx cy r start sweep       an arc round cx,cy from the angle start (degrees, 0 = right), sweep anticlockwise (negative: clockwise)
/// close                         closes the line back to where it started
/// fill                          closes the line and fills it solid
/// circle cx cy r
/// paper                         the numbers are mm on paper, not real mm: a section mark or grid bubble, the same size at any scale
/// asdrawn                       placed as drawn, without the hatch and centre lines a section gets: a timber section's cross
/// nohatch                       placed with its centre lines but without the hatch: a bolt seen from the top
/// repeat n ... end               the lines between drawn n times (rounded down; none if under 1), with i = 0, 1, 2… in them: a screw's thread
/// mask                          closes the line and fills and outlines it white: blanks out the drawing under it
/// depth 300                     the symbol has a depth D, set like a length: an opaque break line's mask
/// length 100                    the symbol has a length L (here 100 by default, or a sum of the size's numbers) that the palette can set: a bolt's
/// length 100 size               the same, called "size" in the palette: a target's
/// dashed, dashdot               the next line (from the next move) is dashed or dash-dot: a grid line, a section's cut line
/// text cx cy h                  a text box centred on cx,cy, letters h mm high, typed in when the symbol is placed: a grid bubble's grid ref
/// text cx cy h A                the same, starting with A typed in (one word): a section mark's ref and sheet
/// </code>
/// Any number can be a sum of the size's numbers, written without spaces: b/2-tw, -(h/2-tf).
/// </summary>
public static class SymbolScript
{
    public static List<(string Name, DxfDrawing Drawing)> Read(string path, double? length = null, double? depth = null) =>
        Run(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path), length, depth);

    /// <summary>
    /// The symbols the script draws, each named <paramref name="name"/> and its size, a <c>length</c> line's L set to
    /// <paramref name="length"/> and a <c>depth</c> line's D to <paramref name="depth"/> if given. Throws InvalidDataException naming the line at fault.
    /// </summary>
    public static List<(string Name, DxfDrawing Drawing)> Run(string script, string name, double? length = null, double? depth = null)
    {
        var lines = script.Split('\n')
            .Select((text, i) => (Number: i + 1, Words: text.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(line => line.Words.Length > 0).ToList();
        var sizes = lines.Where(line => line.Words[0] == "size").ToList();
        var commands = lines.Except(sizes).ToList();
        if (sizes.Count == 0) return [(name, Draw(commands, [], length, depth))];
        return sizes.Select(size =>
        {
            if (size.Words.Length < 2) throw Error(size.Number, "size needs a name");
            // "size UKB 610x178x100 h=..." names its own family instead of the file's.
            var (label, numbers) = size.Words.Length > 2 && !size.Words[2].Contains('=')
                ? ($"{size.Words[1]} {size.Words[2]}", 3) : ($"{name} {size.Words[1]}", 2);
            var values = new Dictionary<string, double>();
            foreach (var word in size.Words.Skip(numbers))
            {
                var parts = word.Split('=');
                if (parts.Length != 2) throw Error(size.Number, $"{word} isn't name=number");
                values[parts[0]] = Evaluate(parts[1], values, size.Number);
            }
            return (label, Draw(commands, values, length, depth));
        }).ToList();
    }

    static DxfDrawing Draw(List<(int Number, string[] Words)> commands, Dictionary<string, double> values, double? length, double? depth)
    {
        var drawing = new DxfDrawing();
        values = new(values); // L, D and i are this symbol's own
        drawing.Length = Given("length", "L", length);
        drawing.Depth = Given("depth", "D", depth);
        // Each repeat's lines written out once per pass, each pass with its own i.
        var steps = new List<(int Number, string[] Words, int? Pass)>();
        for (int c = 0; c < commands.Count; c++)
        {
            var (number, words) = commands[c];
            if (words[0] == "end") throw Error(number, "end without a repeat");
            if (words[0] != "repeat") { steps.Add((number, words, null)); continue; }
            if (words.Length != 2) throw Error(number, "repeat takes 1 number");
            int end = commands.FindIndex(c + 1, command => command.Words[0] is "repeat" or "end");
            if (end < 0 || commands[end].Words[0] != "end") throw Error(number, "repeat needs an end, with no repeat inside");
            double count = Math.Floor(Evaluate(words[1], values, number));
            if (count > MaxRepeats) throw Error(number, $"repeat {count} is more than {MaxRepeats} times");
            for (int pass = 0; pass < count; pass++) steps.AddRange(commands.GetRange(c + 1, end - c - 1).Select(command => (command.Number, command.Words, (int?)pass)));
            c = end;
        }
        List<DxfPoint>? points = null;
        AreaLineStyle style = AreaLineStyle.Solid, next = AreaLineStyle.Solid; // of the line being drawn, and of the next one moved to
        foreach (var (number, words, pass) in steps)
        {
            if (pass is { } i) values["i"] = i;
            if (words[0] is "length" or "depth") continue; // read by Given, before any line uses them
            string? typed = words is ["text", _, _, _, var word] ? word : null; // a text box's default, not a number
            var n = words.Skip(1).Take(typed == null ? words.Length : 3).Select(word => Evaluate(word, values, number)).ToArray();
            int needs = words[0] switch
            {
                "move" or "line" => 2, "arc" => 5, "close" or "fill" or "mask" or "paper" or "asdrawn" or "nohatch" or "dashed" or "dashdot" => 0,
                "linewidth" => 1, "circle" or "text" => 3, _ => throw Error(number, $"{words[0]} isn't a command"),
            };
            if (n.Length != needs) throw Error(number, $"{words[0]} takes {needs} numbers");
            switch (words[0])
            {
                case "move": End(false); (style, next) = (next, AreaLineStyle.Solid); points = [new(n[0], n[1])]; break;
                case "line": (points ??= []).Add(new(n[0], n[1])); break;
                case "arc": (points ??= []).AddRange(DxfReader.ArcPoints(new(n[0], n[1]), n[2], n[3], n[4])); break;
                case "close": End(true); break;
                case "fill": End(true, filled: true); break;
                case "mask": End(true, mask: true); break;
                case "paper": drawing.Paper = true; break;
                case "asdrawn": drawing.AsDrawn = true; break;
                case "nohatch": drawing.NoHatch = true; break;
                case "linewidth": drawing.LineWidth = n[0]; break;
                case "circle": drawing.Circles.Add(new(new(n[0], n[1]), n[2])); break;
                case "dashed": next = AreaLineStyle.Dashed; break;
                case "dashdot": next = AreaLineStyle.DashDot; break;
                case "text": drawing.Texts.Add(new(new(n[0], n[1]), n[2], typed)); break;
            }
        }
        End(false);
        return drawing;

        // A length or depth line's variable, set before any line uses it: the number given, or the line's default. A length can
        // be given a name for the palette: "length 100 size".
        double? Given(string command, string variable, double? given)
        {
            if (commands.FirstOrDefault(c => c.Words[0] == command) is not { Words: not null } line) return null;
            if (line.Words.Length != 2 && !(command == "length" && line.Words.Length == 3)) throw Error(line.Number, $"{command} takes 1 number");
            if (line.Words.Length == 3) drawing.LengthName = line.Words[2];
            return values[variable] = given ?? Evaluate(line.Words[1], values, line.Number);
        }

        void End(bool closed, bool filled = false, bool mask = false)
        {
            if (points is { Count: > 1 }) drawing.Polylines.Add(new(points, closed, Filled: filled, Mask: mask, Style: style));
            (points, style) = (null, AreaLineStyle.Solid);
        }
    }

    const int MaxRepeats = 10000; // a length typed 1000 times too long fails with a message, not a hang

    static double Evaluate(string expression, Dictionary<string, double> values, int number)
    {
        // Names become their numbers in brackets, so -b/2 stays right for any b; the sum is worked out as a data column expression.
        string sum = Regex.Replace(expression, @"[A-Za-z_]\w*", word => values.TryGetValue(word.Value, out var value)
            ? $"({value.ToString("R", CultureInfo.InvariantCulture)})" : throw Error(number, $"{word.Value} has no value"));
        try
        {
            return Convert.ToDouble(new DataTable().Compute($"Convert({sum}, 'System.Double')", null), CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is EvaluateException or SyntaxErrorException or FormatException or InvalidCastException or OverflowException)
        {
            throw Error(number, $"can't work out {expression}");
        }
    }

    static InvalidDataException Error(int line, string message) => new($"line {line}: {message}");
}
