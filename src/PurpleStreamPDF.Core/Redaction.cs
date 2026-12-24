using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using System.Text.RegularExpressions;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Applies masks as redactions: what lies under each mask is taken out of the file for good, not only covered. See
/// <see cref="VectorExtractor"/> for what happens to the drawing; annotations a mask covers whole, drawn before it,
/// go too, and so do ones it only reaches into if they hold text or a picture, which can't be cut. The masks stay, as the white boxes that show where something was taken out.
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
    /// <param name="renameBookmarks">Also give the bookmarks <see cref="BookmarksWithMaskedWords"/> lists a neutral title.</param>
    public static byte[] Apply(byte[] pdfBytes, bool renameBookmarks = false)
    {
        var areas = MaskAreas(pdfBytes);
        if (areas.Count == 0) return pdfBytes;
        var words = renameBookmarks ? MaskedWords(pdfBytes, areas) : [];
        var redacted = PdfRenderer.Redact(pdfBytes, areas);

        // PDFsharp writes again only what the pages still use, so no copy of what was taken out lingers in the file.
        using var document = PdfReader.Open(new MemoryStream(redacted), PdfDocumentOpenMode.Modify);
        foreach (int pageIndex in areas.Keys)
        {
            RemoveCoveredAnnotations(document.Pages[pageIndex]);
            DropUnusedXObjects(document.Pages[pageIndex]);
            document.Pages[pageIndex].Elements.Remove("/Thumb"); // a small picture of the page as it was
            document.Pages[pageIndex].Elements.Remove("/PieceInfo"); // the drawing program's own data, which can hold the page as it was
        }
        SimplifyTags(document, areas.Keys.Select(pageIndex => document.Pages[pageIndex].Reference!.ObjectNumber).ToHashSet());
        if (words.Count > 0)
            foreach (var bookmark in Bookmarks(document).Where(bookmark => HasWord(bookmark, words)).ToList())
                bookmark.Elements["/Title"] = new PdfString(NeutralTitle(document, bookmark), PdfStringEncoding.Unicode);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    /// <summary>How many markups applying the masks takes out whole although a mask only covers part of them.</summary>
    public static int CountPartlyCovered(byte[] pdfBytes)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        return document.Pages.Cast<PdfPage>().Sum(page => CoveredAnnotations(page).Count(covered => !covered.Whole));
    }

    /// <summary>The titles of the bookmarks that have a word in common with the text under the masks. Applying the masks leaves them, unless asked.</summary>
    public static IReadOnlyList<string> BookmarksWithMaskedWords(byte[] pdfBytes)
    {
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        if (!Bookmarks(document).Any()) return [];
        var words = MaskedWords(pdfBytes, MaskAreas(pdfBytes));
        return Bookmarks(document).Where(bookmark => HasWord(bookmark, words)).Select(bookmark => bookmark.Elements.GetString("/Title")).ToList();
    }

    /// <summary>The words the masks reach into, and those of the markups that go with them. Words under three characters say too little to count.</summary>
    static HashSet<string> MaskedWords(byte[] pdfBytes, Dictionary<int, List<PdfRect>> areas)
    {
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var renderer = new PdfRenderer(pdfBytes);
        using var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Import);
        foreach (var (pageIndex, masks) in areas)
        {
            var page = document.Pages[pageIndex];
            var geometry = PageGeometry.FromPage(page);
            var boxes = masks.Select(geometry.ToView).ToList();
            var characters = renderer.GetText(pageIndex).Characters;
            foreach (Match word in Words(string.Concat(characters.Select(character => character.Char))))
                if (characters.Skip(word.Index).Take(word.Length).Any(character => character.HasBox && boxes.Any(box =>
                        character.Box.Left < box.Right && box.Left < character.Box.Right && character.Box.Top < box.Bottom && box.Top < character.Box.Bottom)))
                    words.Add(word.Value);
            foreach (var (_, annotation, _) in CoveredAnnotations(page))
                foreach (Match word in Words(annotation.Elements.GetString("/Contents"))) words.Add(word.Value);
        }
        return words;
    }

    static MatchCollection Words(string text) => Regex.Matches(text, @"[\p{L}\p{N}]{3,}");

    static bool HasWord(PdfDictionary bookmark, HashSet<string> words) => Words(bookmark.Elements.GetString("/Title")).Any(word => words.Contains(word.Value));

    static IEnumerable<PdfDictionary> Bookmarks(PdfDocument document)
    {
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var toVisit = new Stack<PdfDictionary?>([(document.Internals.Catalog.Elements.GetObject("/Outlines") as PdfDictionary)?.Elements.GetObject("/First") as PdfDictionary]);
        while (toVisit.TryPop(out var bookmark))
        {
            if (bookmark == null || !seen.Add(bookmark)) continue;
            yield return bookmark;
            toVisit.Push(bookmark.Elements.GetObject("/Next") as PdfDictionary);
            toVisit.Push(bookmark.Elements.GetObject("/First") as PdfDictionary);
        }
    }

    /// <summary>"Page 3" for a bookmark that says directly which page it goes to, "Bookmark" for others.</summary>
    static string NeutralTitle(PdfDocument document, PdfDictionary bookmark)
    {
        var target = bookmark.Elements.GetObject("/Dest") ?? (bookmark.Elements.GetObject("/A") as PdfDictionary)?.Elements.GetObject("/D");
        if (target is PdfArray { Elements.Count: > 0 } destination && destination.Elements[0] is PdfReference page)
            for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
                if (document.Pages[pageIndex].Reference?.ObjectNumber == page.ObjectNumber) return $"Page {pageIndex + 1}";
        return "Bookmark";
    }

    /// <summary>
    /// Leaves the document's tags (its structure for screen readers) their nesting only, where they are for one of
    /// <paramref name="pages"/> (object numbers) or for no page that can be told. The page's text itself says the rest.
    /// </summary>
    static void SimplifyTags(PdfDocument document, HashSet<int> pages)
    {
        if (document.Internals.Catalog.Elements.GetObject("/StructTreeRoot") is not PdfDictionary root) return;
        // From the top down, each tag with the place of the one it is in; then back up, as a tag is also for the pages of those in it.
        var tags = new List<(PdfDictionary Tag, int Parent)>();
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var toVisit = new Stack<(PdfItem? Item, int Parent)>([(root.Elements["/K"], -1)]);
        while (toVisit.TryPop(out var next))
        {
            if (AnnotationReader.Resolve(next.Item) is not PdfObject value || !seen.Add(value)) continue;
            if (value is PdfArray array)
                foreach (var item in array.Elements) toVisit.Push((item, next.Parent));
            else if (value is PdfDictionary tag)
            {
                tags.Add((tag, next.Parent));
                toVisit.Push((tag.Elements["/K"], tags.Count - 1));
            }
        }
        var onPages = new bool[tags.Count];
        var elsewhere = new bool[tags.Count];
        for (int i = tags.Count - 1; i >= 0; i--)
        {
            var (tag, parent) = tags[i];
            if (tag.Elements["/Pg"] is PdfReference page)
            {
                if (pages.Contains(page.ObjectNumber)) onPages[i] = true;
                else elsewhere[i] = true;
            }
            if (onPages[i] || !elsewhere[i])
                foreach (string key in new[] { "/ActualText", "/Alt", "/E", "/T", "/A", "/AF", "/Phoneme" }) tag.Elements.Remove(key);
            if (parent < 0) continue;
            onPages[parent] |= onPages[i];
            elsewhere[parent] |= elsewhere[i];
        }
    }

    /// <summary>Removes the annotations that go with the masks, with their pop-ups and replies, and what forms hold of them.</summary>
    static void RemoveCoveredAnnotations(PdfPage page)
    {
        if (page.Elements.GetObject("/Annots") is not PdfArray annotations) return;
        var removed = new HashSet<PdfDictionary>();
        foreach (var (index, annotation, _) in CoveredAnnotations(page).OrderByDescending(covered => covered.Index))
        {
            removed.Add(annotation);
            annotations.Elements.RemoveAt(index);
        }
        MarkupFile.RemoveDependents(annotations, removed);
        if ((page.Owner.Internals.Catalog.Elements.GetObject("/AcroForm") as PdfDictionary)?.Elements.GetObject("/Fields") is PdfArray fields)
            RemoveFields(fields, removed, []);
    }

    /// <summary>
    /// The annotations that a later mask covers whole (pop-ups aside), and those it covers part of that hold something it
    /// would leave readable in the file: text, a picture, handwriting, a link's address. Plain lines and shapes across a
    /// mask's edge stay, and so do the masks.
    /// </summary>
    static List<(int Index, PdfDictionary Annotation, bool Whole)> CoveredAnnotations(PdfPage page)
    {
        var covered = new List<(int, PdfDictionary, bool)>();
        if (page.Elements.GetObject("/Annots") is not PdfArray annotations || Masks(page) is not { Count: > 0 } masks) return covered;
        var geometry = PageGeometry.FromPage(page);
        for (int i = 0; i < annotations.Elements.Count; i++)
        {
            if (AnnotationReader.Resolve(annotations.Elements[i]) is not PdfDictionary annotation || annotation.Elements.GetName("/Subtype") == "/Popup") continue;
            var rect = annotation.Elements.GetRectangle("/Rect");
            var bounds = new PdfRect(Math.Min(rect.X1, rect.X2), Math.Min(rect.Y1, rect.Y2), Math.Max(rect.X1, rect.X2), Math.Max(rect.Y1, rect.Y2));
            var later = masks.Where(mask => mask.Index > i).ToList();
            bool whole = later.Any(mask => MaskCutter.Contains(mask.Area, bounds));
            if (whole || later.Any(mask => Overlap(mask.Area, bounds)) && masks.All(mask => mask.Index != i) && !IsPlainShape(annotation, geometry))
                covered.Add((i, annotation, whole));
        }
        return covered;
    }

    static bool Overlap(PdfRect a, PdfRect b) => a.Left < b.Right && b.Left < a.Right && a.Bottom < b.Top && b.Bottom < a.Top;

    /// <summary>A line, shape, hatch or highlight without any text to it.</summary>
    static bool IsPlainShape(PdfDictionary annotation, PageGeometry geometry) =>
        annotation.Elements.GetString("/Contents").Length == 0 && !annotation.Elements.ContainsKey("/RC")
        && (annotation.Elements.GetName("/Subtype") is "/Line" or "/Square" or "/Circle" or "/Polygon" or "/PolyLine" or "/Highlight" or "/Underline" or "/StrikeOut" or "/Squiggly"
            || AnnotationReader.TryRead(annotation, geometry) is CadHatchMarkup or HighlightMarkup);

    /// <summary>Takes removed boxes out of the form's fields, which hold what was typed in them; a field left with no boxes goes.</summary>
    static void RemoveFields(PdfArray fields, HashSet<PdfDictionary> removed, HashSet<PdfDictionary> seen)
    {
        for (int i = fields.Elements.Count - 1; i >= 0; i--)
        {
            if (AnnotationReader.Resolve(fields.Elements[i]) is not PdfDictionary field || !seen.Add(field)) continue;
            if (removed.Contains(field)) fields.Elements.RemoveAt(i);
            else if (field.Elements.GetObject("/Kids") is PdfArray { Elements.Count: > 0 } kids)
            {
                RemoveFields(kids, removed, seen);
                if (kids.Elements.Count == 0) fields.Elements.RemoveAt(i);
            }
        }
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
