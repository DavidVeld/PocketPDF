using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Brings along the layers of pages taken from another PDF. PDFsharp copies what is drawn on a layer, but not the
/// document's list of layers, without which every layer shows, also the ones that were off. Make one per file to take
/// pages from, before taking any, and call <see cref="Finish"/> after the last.
/// </summary>
sealed class LayerImport
{
    const string NumberKey = "/PocketPDFLayer"; // on the other file's layers while its pages are copied, to know the copies by

    readonly PdfDocument _document;
    readonly List<PdfLayer> _otherLayers;

    /// <param name="document">The PDF the pages go into.</param>
    /// <param name="other">The PDF they come from, open for import.</param>
    public LayerImport(PdfDocument document, PdfDocument other)
    {
        _document = document;
        _otherLayers = PdfLayers.Read(other);
        for (int i = 0; i < _otherLayers.Count; i++)
            if (PdfLayers.Group(other, _otherLayers[i]) is { } group) group.Elements[NumberKey] = new PdfInteger(i);
    }

    /// <summary>
    /// Lists the copied layers in the document, each on or off as it was. One with the name of a layer already there, and
    /// on or off like it, becomes that layer: the drawings of one set mostly have the same layers.
    /// </summary>
    public void Finish(IEnumerable<PdfPage> addedPages)
    {
        if (_otherLayers.Count == 0) return;
        var before = PdfLayers.Read(_document);
        var groupOf = new Dictionary<(string Name, bool Visible), PdfReference>();
        foreach (var layer in before)
            if (PdfLayers.Group(_document, layer)?.Reference is { } reference) groupOf.TryAdd((layer.Name, layer.Visible), reference);

        // Only the layers something on the pages is on. In the other file's order, not the order they are found in.
        var copies = new SortedDictionary<int, PdfReference>();
        var numbers = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
        var uses = new List<(PdfItem Holder, string? Key, int Index, int Layer)>();
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var toVisit = new Stack<PdfItem?>(addedPages);
        while (toVisit.TryPop(out var item))
        {
            if ((item is PdfReference link ? link.Value : item) is not PdfObject value || !seen.Add(value)) continue;
            if (value is PdfDictionary dictionary)
                foreach (var key in dictionary.Elements.Keys)
                {
                    if (LayerNumber(dictionary.Elements[key]) is { } layer) uses.Add((dictionary, key, 0, layer));
                    else if (key != "/Parent") toVisit.Push(dictionary.Elements[key]); // not up into the other pages
                }
            else if (value is PdfArray array)
                for (int i = 0; i < array.Elements.Count; i++)
                {
                    if (LayerNumber(array.Elements[i]) is { } layer) uses.Add((array, null, i, layer));
                    else toVisit.Push(array.Elements[i]);
                }
        }
        if (copies.Count == 0) return;

        var added = new List<PdfLayer>();
        foreach (var (number, reference) in copies)
        {
            var layer = _otherLayers[number];
            if (groupOf.TryAdd((layer.Name, layer.Visible), reference)) added.Add(layer with { FileObject = reference.ObjectNumber });
        }
        foreach (var (holder, key, index, number) in uses)
        {
            var reference = groupOf[(_otherLayers[number].Name, _otherLayers[number].Visible)];
            if (key != null) ((PdfDictionary)holder).Elements[key] = reference;
            else ((PdfArray)holder).Elements[index] = reference;
        }
        PdfLayers.Add(_document, added.Select(layer => (groupOf[(layer.Name, layer.Visible)], layer.Visible)).ToList());

        int? LayerNumber(PdfItem? item)
        {
            if (item is not PdfReference { Value: PdfDictionary group } reference) return null;
            if (group.Elements.ContainsKey(NumberKey))
            {
                copies[group.Elements.GetInteger(NumberKey)] = reference;
                numbers[group] = group.Elements.GetInteger(NumberKey);
                group.Elements.Remove(NumberKey);
            }
            return numbers.TryGetValue(group, out int number) ? number : null;
        }
    }
}
