using System.Globalization;

namespace PurpleStreamPDF.Core;

/// <summary>A point in a DXF drawing, in millimetres, y up.</summary>
public readonly record struct DxfPoint(double X, double Y);

/// <summary>A line or polyline from a DXF, arcs already turned into short straight segments.</summary>
/// <param name="CentreLine">A symbol's centre line (DxfPlacement.AsSymbol): always drawn thin, whatever line weight is picked.</param>
/// <param name="Filled">Closed and filled solid in the line colour (a script's <c>fill</c>), like a section mark's arrow.</param>
/// <param name="Mask">Closed, filled and outlined white (a script's <c>mask</c>): blanks out what is under it, like an opaque break line's.</param>
/// <param name="Style">Solid, or dashed or dash-dot (a script's <c>dashed</c> or <c>dashdot</c>): a grid line's, a section's cut line.</param>
public sealed record DxfPolyline(List<DxfPoint> Points, bool Closed, bool CentreLine = false, bool Filled = false, bool Mask = false,
    AreaLineStyle Style = AreaLineStyle.Solid);

public readonly record struct DxfCircle(DxfPoint Center, double Radius);

/// <summary>
/// A text box typed in when the symbol is placed (a script's <c>text</c>): a grid bubble's grid ref. Centred on
/// <paramref name="Center"/>, letters <paramref name="Height"/> mm high, starting with <paramref name="Default"/> typed in.
/// </summary>
public readonly record struct DxfTextSlot(DxfPoint Center, double Height, string? Default = null);

/// <summary>The line work of a DXF in millimetres, y up as in the file, blocks exploded.</summary>
public sealed class DxfDrawing
{
    public List<DxfPolyline> Polylines { get; } = [];
    public List<DxfCircle> Circles { get; } = [];
    /// <summary>Regions to hatch, each as closed rings: its outline first, then the holes in it. Never read from a file: see <see cref="DxfPlacement.AsSymbol"/>.</summary>
    public List<List<List<DxfPoint>>> Hatches { get; } = [];
    /// <summary>Entities not read (text, hatches, dimensions…), counted by their DXF type.</summary>
    public Dictionary<string, int> Skipped { get; } = [];
    /// <summary>Drawn in mm on paper, not real mm (a script's <c>paper</c>): an annotation symbol, the same size at any scale.</summary>
    public bool Paper { get; set; }
    /// <summary>Placed as drawn, without the hatch and centre lines a section gets (a script's <c>asdrawn</c>): a timber section's cross is its own.</summary>
    public bool AsDrawn { get; set; }
    /// <summary>Placed with its centre lines but no hatch (a script's <c>nohatch</c>): a bolt seen from the top.</summary>
    public bool NoHatch { get; set; }
    /// <summary>The line weight in points it is placed with at most (a script's <c>linewidth</c>): fixings drawn thinner than the weight picked; null for the weight picked.</summary>
    public double? LineWidth { get; set; }
    /// <summary>The length L a script's <c>length</c> line drew it at (a bolt's), which the palette can set; null when it has none.</summary>
    public double? Length { get; set; }
    /// <summary>The depth D a script's <c>depth</c> line drew it at (an opaque break line's mask), which the palette can set; null when it has none.</summary>
    public double? Depth { get; set; }
    /// <summary>What the palette calls the length while placing (a script's <c>length 100 size</c>); null for "Length".</summary>
    public string? LengthName { get; set; }
    /// <summary>Text boxes typed in one after the other once it is placed (a script's <c>text</c> lines).</summary>
    public List<DxfTextSlot> Texts { get; } = [];
}

/// <summary>
/// Reads the line work of an ASCII DXF, the basic reduced set only: LINE, LWPOLYLINE, POLYLINE/VERTEX, CIRCLE, ARC
/// (and polyline bulges, as short segments) and INSERTs of blocks, exploded, rows and columns of them too. Everything else is skipped and counted.
/// </summary>
public static class DxfReader
{
    /// <summary>Degrees per straight segment when an arc becomes a polyline.</summary>
    const double DegreesPerSegment = 5;
    const int MaxBlockDepth = 16; // a block inserting itself would otherwise never end
    const int MaxCopies = 10_000; // rows times columns of one INSERT: a damaged count would otherwise fill the memory
    const int SplineFrame = 16; // a VERTEX's flag: a control point of the smoothed line, not on it

    public static DxfDrawing Read(string path)
    {
        using var reader = new StreamReader(path);
        return Read(reader);
    }

    /// <exception cref="InvalidDataException">Not an ASCII DXF.</exception>
    public static DxfDrawing Read(TextReader reader)
    {
        var pairs = ReadPairs(reader);
        double mmPerUnit = MmPerUnit(pairs);
        try
        {
            var (blocks, entities) = Sort(pairs);
            var drawing = new DxfDrawing();
            var toMm = Transform.Scale(mmPerUnit, mmPerUnit);
            foreach (var entity in entities) Add(drawing, entity, toMm, blocks, 0);
            return drawing;
        }
        catch (FormatException)
        {
            throw new InvalidDataException("A number in the DXF can't be read: the file is damaged.");
        }
    }

    // ---- Group codes ----------------------------------------------------------------------------

    /// <summary>The file as (group code, value) pairs: a code line, then a value line.</summary>
    static List<(int Code, string Value)> ReadPairs(TextReader reader)
    {
        var pairs = new List<(int, string)>();
        int lineNumber = 0;
        while (reader.ReadLine() is { } codeLine)
        {
            lineNumber++;
            if (lineNumber == 1 && (codeLine.Contains("Binary DXF") || codeLine.Contains('\0')))
                throw new InvalidDataException("This is a binary DXF. Save it as an ASCII DXF and try again.");
            if (codeLine.Trim().Length == 0 && reader.Peek() < 0) break; // a blank last line
            if (!int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
                throw new InvalidDataException($"This isn't a DXF file, or it is damaged (line {lineNumber}).");
            string value = reader.ReadLine() ?? throw new InvalidDataException("The DXF file ends half-way through.");
            lineNumber++;
            pairs.Add((code, value.Trim()));
        }
        return pairs;
    }

    /// <summary>Millimetres per drawing unit, from $INSUNITS in the header. Missing, unitless or unusual units count as mm.</summary>
    static double MmPerUnit(List<(int Code, string Value)> pairs)
    {
        int index = pairs.FindIndex(pair => pair is (9, "$INSUNITS"));
        if (index < 0 || index + 1 >= pairs.Count || !int.TryParse(pairs[index + 1].Value, out int units)) return 1;
        return units switch { 1 => 25.4, 2 => 304.8, 5 => 10, 6 => 1000, _ => 1 };
    }

    sealed record Entity(string Type, List<(int Code, string Value)> Pairs)
    {
        /// <summary>A POLYLINE's VERTEX entities.</summary>
        public List<Entity> Vertices { get; } = [];

        public double Number(int code, double fallback = 0)
        {
            foreach (var (c, value) in Pairs)
                if (c == code) return double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            return fallback;
        }

        public string? Text(int code) => Pairs.FirstOrDefault(pair => pair.Code == code).Value;

        /// <summary>Extrusion pointing down the z axis: the entity's own x axis is mirrored (as for blocks mirrored in plan).</summary>
        public bool Mirrored => Number(230, 1) < 0;
    }

    /// <summary>The block definitions by name, and the entities of the ENTITIES section.</summary>
    static (Dictionary<string, List<Entity>> Blocks, List<Entity> Entities) Sort(List<(int Code, string Value)> pairs)
    {
        // Each entity runs from one code 0 to the next.
        var records = new List<Entity>();
        foreach (var (code, value) in pairs)
            if (code == 0) records.Add(new Entity(value, []));
            else if (records.Count > 0) records[^1].Pairs.Add((code, value));

        var blocks = new Dictionary<string, List<Entity>>(StringComparer.OrdinalIgnoreCase);
        var entities = new List<Entity>();
        string? section = null;
        List<Entity>? target = null; // where entities go: a block being defined, or the ENTITIES section
        Entity? polyline = null;
        foreach (var record in records)
        {
            switch (record.Type)
            {
                case "SECTION":
                    section = record.Text(2);
                    target = section == "ENTITIES" ? entities : null;
                    continue;
                case "ENDSEC":
                    section = null;
                    target = null;
                    continue;
                case "BLOCK" when section == "BLOCKS":
                    target = blocks[record.Text(2) ?? ""] = [record]; // the BLOCK record holds the base point
                    continue;
                case "ENDBLK":
                    target = null;
                    continue;
                case "VERTEX" when polyline != null:
                    polyline.Vertices.Add(record);
                    continue;
                case "SEQEND":
                    polyline = null;
                    continue;
            }
            if (target == null) continue;
            if (record.Number(67) == 1) continue; // paper space: sheet layouts, not the drawing
            target.Add(record);
            polyline = record.Type == "POLYLINE" ? record : null;
        }
        return (blocks, entities);
    }

    // ---- Entities ---------------------------------------------------------------------------------

    static void Add(DxfDrawing drawing, Entity entity, Transform transform, Dictionary<string, List<Entity>> blocks, int depth)
    {
        // Entities other than LINE (and the vertices inside them) are in their own coordinate system, mirrored when extruded down z.
        var own = entity.Mirrored && entity.Type != "LINE" ? transform.Of(Transform.Scale(-1, 1)) : transform;
        switch (entity.Type)
        {
            case "LINE":
                AddPolyline(drawing, own, [new(entity.Number(10), entity.Number(20)), new(entity.Number(11), entity.Number(21))], false);
                break;
            case "LWPOLYLINE":
                {
                    var vertices = new List<(DxfPoint Point, double Bulge)>();
                    foreach (var (code, value) in entity.Pairs)
                    {
                        double Value() => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                        if (code == 10) vertices.Add((new DxfPoint(Value(), 0), 0));
                        else if (code == 20 && vertices.Count > 0) vertices[^1] = (vertices[^1].Point with { Y = Value() }, vertices[^1].Bulge);
                        else if (code == 42 && vertices.Count > 0) vertices[^1] = (vertices[^1].Point, Value());
                    }
                    bool closed = ((int)entity.Number(70) & 1) != 0;
                    AddPolyline(drawing, own, WithArcs(vertices, closed), closed);
                    break;
                }
            case "POLYLINE":
                {
                    int flags = (int)entity.Number(70);
                    if ((flags & (16 | 64)) != 0) { Skip(drawing, "POLYLINE mesh"); break; } // 3D meshes and polyface meshes
                    // A smoothed polyline has the points of its curve and, with them, the control points it was smoothed from.
                    var onLine = entity.Vertices.Where(vertex => ((int)vertex.Number(70) & SplineFrame) == 0).ToList();
                    if (onLine.Count == 0) onLine = entity.Vertices; // the control points are all the file has
                    var vertices = onLine.Select(vertex => (new DxfPoint(vertex.Number(10), vertex.Number(20)), vertex.Number(42))).ToList();
                    bool closed = (flags & 1) != 0;
                    AddPolyline(drawing, own, WithArcs(vertices, closed), closed);
                    break;
                }
            case "CIRCLE":
                AddCircle(drawing, own, new(entity.Number(10), entity.Number(20)), entity.Number(40));
                break;
            case "ARC":
                {
                    double start = entity.Number(50), end = entity.Number(51);
                    if (end <= start) end += 360;
                    AddPolyline(drawing, own, ArcPoints(new(entity.Number(10), entity.Number(20)), entity.Number(40), start, end - start), false);
                    break;
                }
            case "INSERT":
                {
                    string name = entity.Text(2) ?? "";
                    if (depth >= MaxBlockDepth || !blocks.TryGetValue(name, out var block)) { Skip(drawing, "INSERT of a missing block"); break; }
                    var basePoint = new DxfPoint(block[0].Number(10), block[0].Number(20));
                    int columns = Math.Max(1, (int)entity.Number(70, 1)), rows = Math.Max(1, (int)entity.Number(71, 1));
                    if ((long)columns * rows > MaxCopies)
                    {
                        Skip(drawing, $"INSERT of over {MaxCopies} copies (only the first is in)");
                        columns = rows = 1;
                    }
                    var inserted = own.Of(Transform.Move(entity.Number(10), entity.Number(20))).Of(Transform.Rotate(entity.Number(50)));
                    for (int row = 0; row < rows; row++)
                        for (int column = 0; column < columns; column++)
                        {
                            // The block's own points: moved off its base point, scaled, moved to the copy's row and column (their
                            // spacing isn't scaled), turned, then moved to the insert point.
                            var placed = inserted
                                .Of(Transform.Move(column * entity.Number(44), row * entity.Number(45)))
                                .Of(Transform.Scale(entity.Number(41, 1), entity.Number(42, 1)))
                                .Of(Transform.Move(-basePoint.X, -basePoint.Y));
                            foreach (var child in block.Skip(1)) Add(drawing, child, placed, blocks, depth + 1);
                        }
                    break;
                }
            default:
                Skip(drawing, entity.Type);
                break;
        }
    }

    static void Skip(DxfDrawing drawing, string type) => drawing.Skipped[type] = drawing.Skipped.GetValueOrDefault(type) + 1;

    static void AddPolyline(DxfDrawing drawing, Transform transform, List<DxfPoint> points, bool closed)
    {
        if (points.Count >= 2) drawing.Polylines.Add(new([.. points.Select(transform.Apply)], closed));
    }

    static void AddCircle(DxfDrawing drawing, Transform transform, DxfPoint center, double radius)
    {
        var (scaleX, scaleY) = transform.Scales;
        if (Math.Abs(scaleX - scaleY) < 1e-9 * Math.Max(scaleX, scaleY))
            drawing.Circles.Add(new(transform.Apply(center), radius * scaleX));
        else // squashed by a block's unequal x and y scale: an ellipse, drawn as a closed polyline
            AddPolyline(drawing, transform, ArcPoints(center, radius, 0, 360)[..^1], true);
    }

    /// <summary>The vertices with the arc points of their bulges (tan of a quarter of the arc's angle, positive anticlockwise) in between.</summary>
    static List<DxfPoint> WithArcs(List<(DxfPoint Point, double Bulge)> vertices, bool closed)
    {
        var points = new List<DxfPoint>();
        for (int i = 0; i < vertices.Count; i++)
        {
            var (from, bulge) = vertices[i];
            points.Add(from);
            if (bulge == 0 || (i == vertices.Count - 1 && !closed)) continue;
            var to = vertices[(i + 1) % vertices.Count].Point;
            double chordX = to.X - from.X, chordY = to.Y - from.Y, chord = Math.Sqrt(chordX * chordX + chordY * chordY);
            if (chord == 0) continue;
            double sweep = 4 * Math.Atan(bulge);
            // The centre is off the chord's middle, to its left for an anticlockwise arc of under a half turn.
            double offset = chord / 2 * (1 - bulge * bulge) / (2 * bulge);
            var center = new DxfPoint((from.X + to.X) / 2 - chordY / chord * offset, (from.Y + to.Y) / 2 + chordX / chord * offset);
            double radius = Math.Sqrt(Math.Pow(from.X - center.X, 2) + Math.Pow(from.Y - center.Y, 2));
            double start = Math.Atan2(from.Y - center.Y, from.X - center.X) * 180 / Math.PI;
            var arc = ArcPoints(center, radius, start, sweep * 180 / Math.PI);
            points.AddRange(arc[1..^1]); // its ends are the vertices
        }
        return points;
    }

    /// <summary>Points along an arc from <paramref name="startDegrees"/>, turning <paramref name="sweepDegrees"/> (anticlockwise if positive), ends included.</summary>
    internal static List<DxfPoint> ArcPoints(DxfPoint center, double radius, double startDegrees, double sweepDegrees)
    {
        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweepDegrees) / DegreesPerSegment - 1e-9));
        return [.. Enumerable.Range(0, segments + 1).Select(i =>
        {
            double angle = (startDegrees + sweepDegrees * i / segments) * Math.PI / 180;
            return new DxfPoint(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
        })];
    }

    /// <summary>A 2D affine map: x' = A x + B y + E, y' = C x + D y + F.</summary>
    readonly record struct Transform(double A, double B, double C, double D, double E, double F)
    {
        public static Transform Scale(double x, double y) => new(x, 0, 0, y, 0, 0);
        public static Transform Move(double x, double y) => new(1, 0, 0, 1, x, y);

        public static Transform Rotate(double degrees)
        {
            double angle = degrees * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
            return new(cos, -sin, sin, cos, 0, 0);
        }

        /// <summary>This map of <paramref name="inner"/>: inner is applied to a point first, then this.</summary>
        public Transform Of(Transform inner) => new(
            A * inner.A + B * inner.C, A * inner.B + B * inner.D,
            C * inner.A + D * inner.C, C * inner.B + D * inner.D,
            A * inner.E + B * inner.F + E, C * inner.E + D * inner.F + F);

        public DxfPoint Apply(DxfPoint point) => new(A * point.X + B * point.Y + E, C * point.X + D * point.Y + F);

        /// <summary>How much the map stretches lengths along x and along y.</summary>
        public (double X, double Y) Scales => (Math.Sqrt(A * A + C * C), Math.Sqrt(B * B + D * D));
    }
}
