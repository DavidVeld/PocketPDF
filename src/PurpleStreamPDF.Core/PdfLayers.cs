using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace PurpleStreamPDF.Core;

/// <summary>
/// A layer of the PDF (an optional content group): its name, whether it shows, and the object number of the group in
/// the file it was read from (null for a layer added since).
/// </summary>
public sealed record PdfLayer(string Name, bool Visible, int? FileObject = null);

/// <summary>Reads and writes the document's layers: the list, their order and which are on, as the file opens.</summary>
public static class PdfLayers
{
    /// <summary>The layer CAD entities are on.</summary>
    public const string CadLayerName = AnnotationWriter.CadLayerName;

    /// <summary>The layer a markup is on: its own, or for a CAD entity the CAD layer. Null for none.</summary>
    public static string? LayerOf(Markup markup) => markup.Layer ?? (markup is CadMarkup ? AnnotationWriter.CadLayerName : null);

    /// <summary>
    /// The layer a new CAD entity goes on, with <paramref name="active"/> the layer picked in the layer panel (-1 for
    /// none); null for the CAD layer. A layer the user added since the file opened always wins. Otherwise the active
    /// layer, unless the drawing has only one layer of its own (the CAD layer not counted), which is then left alone.
    /// The CAD layer too when none is picked, or the picked one is off, where the new line would not show.
    /// </summary>
    public static string? ForNewCad(IReadOnlyList<PdfLayer> layers, int active)
    {
        if (active < 0 || active >= layers.Count || layers[active] is not { Visible: true, Name: var name } layer
            || name == CadLayerName) return null;
        bool madeHere = layer.FileObject == null;
        return madeHere || layers.Count(other => other.Name != CadLayerName) > 1 ? name : null;
    }

    /// <summary>The document's layers in the order its layer list shows them.</summary>
    internal static List<PdfLayer> Read(PdfDocument document)
    {
        if (document.Internals.Catalog.Elements.GetObject("/OCProperties") is not PdfDictionary properties
            || properties.Elements.GetObject("/OCGs") is not PdfArray groupArray) return [];
        var groups = Groups(groupArray);
        var defaults = properties.Elements.GetObject("/D") as PdfDictionary;
        bool startOff = defaults?.Elements.GetName("/BaseState") == "/OFF";
        var on = Numbers(defaults?.Elements.GetObject("/ON") as PdfArray);
        var off = Numbers(defaults?.Elements.GetObject("/OFF") as PdfArray);
        var order = Numbers(defaults?.Elements.GetObject("/Order") as PdfArray).Where(groups.ContainsKey).Distinct().ToList();
        return order.Concat(groups.Keys.Except(order))
            .Select(number => new PdfLayer(NameOf(groups[number], number), startOff ? on.Contains(number) : !off.Contains(number), number))
            .ToList();
    }

    /// <summary>
    /// Makes the document's layers <paramref name="layers"/>: new ones added, missing ones taken out of the list (what
    /// is drawn on them stays, and then always shows), and each on or off. The layer order is rewritten, flat, only
    /// when it changed: otherwise the file's own grouping is kept.
    /// </summary>
    internal static void Write(PdfDocument document, IReadOnlyList<PdfLayer> layers, IReadOnlyList<PdfLayer> layersFromFile)
    {
        var catalog = document.Internals.Catalog;
        if (catalog.Elements.GetObject("/OCProperties") is not PdfDictionary properties)
        {
            if (layers.Count == 0) return;
            catalog.Elements["/OCProperties"] = properties = new PdfDictionary(document);
        }
        var oldGroups = properties.Elements.GetObject("/OCGs") as PdfArray;
        var groups = oldGroups == null ? [] : Groups(oldGroups);
        PdfArray kept = new(document), on = new(document), off = new(document), order = new(document);
        foreach (var layer in layers)
        {
            if (layer.FileObject is not { } number || !groups.TryGetValue(number, out var group))
            {
                group = new PdfDictionary(document) { Elements = { ["/Type"] = new PdfName("/OCG"), ["/Name"] = new PdfString(layer.Name, PdfStringEncoding.Unicode) } };
                document.Internals.AddObject(group);
            }
            kept.Elements.Add(group.Reference!);
            (layer.Visible ? on : off).Elements.Add(group.Reference!);
            order.Elements.Add(group.Reference!);
        }
        // Groups written straight into the list (not as objects of their own, against the standard) stay as they are.
        foreach (var item in oldGroups?.Elements.Where(item => item is not PdfReference) ?? []) kept.Elements.Add(item);
        properties.Elements["/OCGs"] = kept;

        if (properties.Elements.GetObject("/D") is not PdfDictionary defaults)
            properties.Elements["/D"] = defaults = new PdfDictionary(document);
        defaults.Elements.Remove("/BaseState"); // on, so /ON and /OFF alone say it
        defaults.Elements["/ON"] = on;
        defaults.Elements["/OFF"] = off;
        bool sameOrder = layers.Select(layer => layer.FileObject).SequenceEqual(layersFromFile.Select(layer => layer.FileObject));
        if (!sameOrder || defaults.Elements.GetObject("/Order") is not PdfArray) defaults.Elements["/Order"] = order;
    }

    /// <summary>The group of a layer read from this document, or null for one added since.</summary>
    internal static PdfDictionary? Group(PdfDocument document, PdfLayer layer) => layer.FileObject is { } number
        && (document.Internals.Catalog.Elements.GetObject("/OCProperties") as PdfDictionary)?.Elements.GetObject("/OCGs") is PdfArray groups
        ? Groups(groups).GetValueOrDefault(number) : null;

    /// <summary>Adds groups that are in the document already to the end of its list of layers, each on or off. The other layers stay as they are.</summary>
    internal static void Add(PdfDocument document, IReadOnlyList<(PdfReference Group, bool Visible)> layers)
    {
        if (layers.Count == 0) return;
        var properties = ChildDictionary(document.Internals.Catalog, "/OCProperties");
        var defaults = ChildDictionary(properties, "/D");
        foreach (var (group, visible) in layers)
        {
            ChildArray(properties, "/OCGs").Elements.Add(group);
            ChildArray(defaults, visible ? "/ON" : "/OFF").Elements.Add(group);
            ChildArray(defaults, "/Order").Elements.Add(group);
        }

        PdfDictionary ChildDictionary(PdfDictionary parent, string key)
        {
            if (parent.Elements.GetObject(key) is PdfDictionary existing) return existing;
            var child = new PdfDictionary(document);
            parent.Elements[key] = child;
            return child;
        }

        PdfArray ChildArray(PdfDictionary parent, string key)
        {
            if (parent.Elements.GetObject(key) is PdfArray existing) return existing;
            var child = new PdfArray(document);
            parent.Elements[key] = child;
            return child;
        }
    }

    /// <summary>
    /// Gives layers that share a name names of their own ("Walls", "Walls (2)"), and nameless ones a name: markups know
    /// their layer by name. Run on every document markups are read from or written to, so both find the same names.
    /// </summary>
    internal static void NameApart(PdfDocument document)
    {
        if ((document.Internals.Catalog.Elements.GetObject("/OCProperties") as PdfDictionary)?.Elements.GetObject("/OCGs") is not PdfArray groupArray) return;
        var groups = Groups(groupArray);
        var taken = groups.Select(group => NameOf(group.Value, group.Key)).ToHashSet();
        var seen = new HashSet<string>();
        foreach (var (number, group) in groups)
        {
            string name = NameOf(group, number), ownName = name;
            if (!seen.Add(name))
            {
                for (int copy = 2; !taken.Add(ownName); copy++) ownName = $"{name} ({copy})";
                seen.Add(ownName);
            }
            if (group.Elements.GetString("/Name") != ownName) group.Elements["/Name"] = new PdfString(ownName, PdfStringEncoding.Unicode);
        }
    }

    /// <summary>
    /// Takes out the annotations on layers that are off, with their pop-ups and replies. PDFium draws those all the same.
    /// Only for a copy to draw from: a saved file keeps them, for when their layer is switched on.
    /// </summary>
    internal static void RemoveHiddenAnnotations(PdfDocument document)
    {
        var off = Read(document).Where(layer => !layer.Visible).Select(layer => layer.FileObject!.Value).ToHashSet();
        if (off.Count == 0) return;
        foreach (PdfPage page in document.Pages)
        {
            if (page.Elements.GetObject("/Annots") is not PdfArray annotations) continue;
            var removed = new HashSet<PdfDictionary>();
            for (int i = annotations.Elements.Count - 1; i >= 0; i--)
            {
                if (AnnotationReader.Resolve(annotations.Elements[i]) is not PdfDictionary annotation || !IsOff(annotation.Elements["/OC"], off)) continue;
                removed.Add(annotation);
                annotations.Elements.RemoveAt(i);
            }
            MarkupFile.RemoveDependents(annotations, removed);
        }
    }

    /// <summary>True if what an /OC entry names is off: a layer, or a set of layers with a rule for when it shows.</summary>
    static bool IsOff(PdfItem? item, HashSet<int> off)
    {
        if (item is PdfReference layer && off.Contains(layer.ObjectNumber)) return true;
        if (AnnotationReader.Resolve(item) is not PdfDictionary set || set.Elements.GetName("/Type") != "/OCMD") return false;
        var members = set.Elements["/OCGs"] is PdfReference { Value: PdfDictionary } only ? [only.ObjectNumber] : Numbers(set.Elements.GetObject("/OCGs") as PdfArray);
        if (members.Count == 0) return false;
        return set.Elements.GetName("/P") switch
        {
            "/AllOn" => members.Any(off.Contains),
            "/AnyOff" => !members.Any(off.Contains),
            "/AllOff" => !members.All(off.Contains),
            _ => members.All(off.Contains), // /AnyOn
        };
    }

    /// <summary>The group objects in /OCGs by object number.</summary>
    static Dictionary<int, PdfDictionary> Groups(PdfArray groups) => groups.Elements.OfType<PdfReference>()
        .Where(reference => reference.Value is PdfDictionary)
        .DistinctBy(reference => reference.ObjectNumber)
        .ToDictionary(reference => reference.ObjectNumber, reference => (PdfDictionary)reference.Value);

    /// <summary>The object numbers in an /ON, /OFF or /Order array; /Order nests groups of layers in arrays.</summary>
    static List<int> Numbers(PdfArray? array, int depth = 0)
    {
        var numbers = new List<int>();
        if (array == null || depth > 8) return numbers; // a loop of arrays in a broken file
        foreach (var item in array.Elements)
        {
            if (item is PdfReference { Value: PdfArray nested }) numbers.AddRange(Numbers(nested, depth + 1));
            else if (item is PdfReference reference) numbers.Add(reference.ObjectNumber);
            else if (item is PdfArray inner) numbers.AddRange(Numbers(inner, depth + 1));
        }
        return numbers;
    }

    static string NameOf(PdfDictionary group, int number) =>
        group.Elements.GetString("/Name") is { Length: > 0 } name ? name : $"Layer {number}";
}
