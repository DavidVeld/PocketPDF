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
/// </code>
/// Any number can be a sum of the size's numbers, written without spaces: b/2-tw, -(h/2-tf).
/// </summary>
public static class SymbolScript
{
    public static List<(string Name, DxfDrawing Drawing)> Read(string path) =>
        Run(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));

    /// <summary>The symbols the script draws, each named <paramref name="name"/> and its size. Throws InvalidDataException naming the line at fault.</summary>
    public static List<(string Name, DxfDrawing Drawing)> Run(string script, string name)
    {
        var lines = script.Split('\n')
            .Select((text, i) => (Number: i + 1, Words: text.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(line => line.Words.Length > 0).ToList();
        var sizes = lines.Where(line => line.Words[0] == "size").ToList();
        var commands = lines.Except(sizes).ToList();
        if (sizes.Count == 0) return [(name, Draw(commands, []))];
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
            return (label, Draw(commands, values));
        }).ToList();
    }

    static DxfDrawing Draw(List<(int Number, string[] Words)> commands, Dictionary<string, double> values)
    {
        var drawing = new DxfDrawing();
        List<DxfPoint>? points = null;
        foreach (var (number, words) in commands)
        {
            var n = words.Skip(1).Select(word => Evaluate(word, values, number)).ToArray();
            int needs = words[0] switch { "move" or "line" => 2, "arc" => 5, "close" or "fill" or "paper" => 0, "circle" => 3, _ => throw Error(number, $"{words[0]} isn't a command") };
            if (n.Length != needs) throw Error(number, $"{words[0]} takes {needs} numbers");
            switch (words[0])
            {
                case "move": End(false); points = [new(n[0], n[1])]; break;
                case "line": (points ??= []).Add(new(n[0], n[1])); break;
                case "arc": (points ??= []).AddRange(DxfReader.ArcPoints(new(n[0], n[1]), n[2], n[3], n[4])); break;
                case "close": End(true); break;
                case "fill": End(true, filled: true); break;
                case "paper": drawing.Paper = true; break;
                case "circle": drawing.Circles.Add(new(new(n[0], n[1]), n[2])); break;
            }
        }
        End(false);
        return drawing;

        void End(bool closed, bool filled = false)
        {
            if (points is { Count: > 1 }) drawing.Polylines.Add(new(points, closed, Filled: filled));
            points = null;
        }
    }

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
