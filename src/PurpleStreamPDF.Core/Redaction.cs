using PdfSharp.Pdf;
using System.Text.RegularExpressions;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Applies masks as redactions: what lies under each mask is taken out of the file for good, not only covered. See
/// <see cref="VectorExtractor"/> for what happens to the drawing; annotations a mask covers whole, drawn before it,
/// go too. The masks stay, as the white boxes that show where something was taken out.
/// </summary>
public static class Redaction
{
    /// <summary>A mask: a rectangle with a solid fill and no outline.</summary>
    public static bool IsMask(Markup markup) => markup is RectangleMarkup { HasOutline: false, FillColor: not null, FillPattern: HatchPattern.Solid };

    /// <summary>Each page's masks, in PDF space. Pages without masks are left out.</summary>
    public static Dictionary<int, List<PdfRect>> MaskAreas(byte[] pdfBytes)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        var areas = new Dictionary<int, List<PdfRect>>();
        for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
        {
            var masks = Masks(document.Pages[pageIndex]).Select(mask => mask.Area).ToList();
            if (masks.Count > 0) areas[pageIndex] = masks;
        }
        return areas;
    }

    /// <summary>The pages that applying the masks turns into images, because something under a mask can't be cut out on its own.</summary>
    public static IReadOnlyList<int> PagesTurnedToImages(byte[] pdfBytes) => PdfRenderer.PagesNeedingImage(pdfBytes, MaskAreas(pdfBytes));

    /// <summary>The PDF with everything under its masks taken out.</summary>
    public static byte[] Apply(byte[] pdfBytes)
    {
        var areas = MaskAreas(pdfBytes);
        if (areas.Count == 0) return pdfBytes;
        var redacted = PdfRenderer.Redact(pdfBytes, areas);

        // PDFsharp writes again only what the pages still use, so no copy of what was taken out lingers in the file.
        using var document = PdfReader.Open(new MemoryStream(redacted), PdfDocumentOpenMode.Modify);
        foreach (int pageIndex in areas.Keys)
        {
            RemoveCoveredAnnotations(document.Pages[pageIndex]);
            DropUnusedXObjects(document.Pages[pageIndex]);
        }
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    /// <summary>Removes the annotations a later mask covers whole (pop-ups aside), with their pop-ups and replies.</summary>
    static void RemoveCoveredAnnotations(PdfPage page)
    {
        if (page.Elements.GetObject("/Annots") is not PdfArray annotations) return;
        var masks = Masks(page);
        var removed = new HashSet<PdfDictionary>();
        for (int i = annotations.Elements.Count - 1; i >= 0; i--)
        {
            if (AnnotationReader.Resolve(annotations.Elements[i]) is not PdfDictionary annotation || annotation.Elements.GetName("/Subtype") == "/Popup") continue;
            var rect = annotation.Elements.GetRectangle("/Rect");
            var bounds = new PdfRect(Math.Min(rect.X1, rect.X2), Math.Min(rect.Y1, rect.Y2), Math.Max(rect.X1, rect.X2), Math.Max(rect.Y1, rect.Y2));
            if (!masks.Any(mask => mask.Index > i && MaskCutter.Contains(mask.Area, bounds))) continue;
            removed.Add(annotation);
            annotations.Elements.RemoveAt(i);
        }
        MarkupFile.RemoveDependents(annotations, removed);
    }

    /// <summary>
    /// Gives the page resources that list only the images and forms its content still draws. A removed image or form
    /// stays listed otherwise, and so stays in the file. The page gets its own copy, as other pages may share the list.
    /// </summary>
    static void DropUnusedXObjects(PdfPage page)
    {
        if (page.Elements.GetDictionary("/Resources") is not { } resources || resources.Elements.GetDictionary("/XObject") is not { } xObjects) return;
        var content = string.Concat(page.Contents.Elements.Select(item => AnnotationReader.Resolve(item) is PdfDictionary { Stream: { } stream }
            ? System.Text.Encoding.Latin1.GetString(stream.UnfilteredValue) + "\n" : ""));
        var used = Regex.Matches(content, @"/([^\s/\[\]<>(){}%]+)\s*Do\b")
            .Select(match => "/" + Regex.Replace(match.Groups[1].Value, "#([0-9A-Fa-f]{2})", hex => ((char)Convert.ToInt32(hex.Groups[1].Value, 16)).ToString()))
            .ToHashSet();
        var kept = new PdfDictionary(page.Owner);
        foreach (var name in xObjects.Elements.Keys.Where(used.Contains)) kept.Elements[name] = xObjects.Elements[name];
        var ownResources = new PdfDictionary(page.Owner);
        foreach (var name in resources.Elements.Keys) ownResources.Elements[name] = resources.Elements[name];
        ownResources.Elements["/XObject"] = kept;
        page.Elements["/Resources"] = ownResources;
    }

    static List<(int Index, PdfRect Area)> Masks(PdfPage page)
    {
        if (page.Elements.GetObject("/Annots") is not PdfArray annotations) return [];
        var geometry = PageGeometry.FromPage(page);
        var masks = new List<(int, PdfRect)>();
        for (int i = 0; i < annotations.Elements.Count; i++)
            if (AnnotationReader.Resolve(annotations.Elements[i]) is PdfDictionary annotation && AnnotationReader.TryRead(annotation, geometry) is RectangleMarkup rectangle && IsMask(rectangle))
                masks.Add((i, PdfRect.Around([rectangle.Corner1, rectangle.Corner2])));
        return masks;
    }
}
