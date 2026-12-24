using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core;

/// <summary>
/// New page orders for the picked pages of a document of <c>count</c> pages: each lists the page indexes in their new order.
/// Picked pages keep their order among themselves.
/// </summary>
public static class PageOrder
{
    public static int[] Without(int count, IReadOnlySet<int> picked) => Enumerable.Range(0, count).Where(page => !picked.Contains(page)).ToArray();

    public static int[] ToTop(int count, IReadOnlySet<int> picked) => [.. picked.Order(), .. Without(count, picked)];

    public static int[] ToEnd(int count, IReadOnlySet<int> picked) => [.. Without(count, picked), .. picked.Order()];

    /// <summary>Each picked page one place up, past the page before it unless that one is picked too (or it is already first).</summary>
    public static int[] Up(int count, IReadOnlySet<int> picked)
    {
        var order = Enumerable.Range(0, count).ToArray();
        for (int i = 1; i < count; i++)
            if (picked.Contains(order[i]) && !picked.Contains(order[i - 1])) (order[i - 1], order[i]) = (order[i], order[i - 1]);
        return order;
    }

    public static int[] Down(int count, IReadOnlySet<int> picked)
    {
        var order = Enumerable.Range(0, count).ToArray();
        for (int i = count - 2; i >= 0; i--)
            if (picked.Contains(order[i]) && !picked.Contains(order[i + 1])) (order[i], order[i + 1]) = (order[i + 1], order[i]);
        return order;
    }
}

/// <summary>
/// Changes the pages of a PDF: keeps some in a new order, puts in a blank sheet or another PDF's pages, swaps pages for
/// another PDF's, or puts them on other paper. The file is changed in place, so what
/// belongs to the whole document (layers, forms, document properties) stays.
/// </summary>
public static class PageEditor
{
    /// <summary>The PDF with only the pages in <paramref name="order"/> (indexes, each once), in that order: the others are deleted.</summary>
    public static byte[] Rearrange(byte[] pdfBytes, IReadOnlyList<int> order)
    {
        if (order.Count == 0) throw new ArgumentException("A PDF needs at least one page.", nameof(order));
        using var document = Open(pdfBytes);
        var pages = document.Pages.Cast<PdfPage>().ToList();
        if (order.Distinct().Count() != order.Count || order.Any(page => page < 0 || page >= pages.Count))
            throw new ArgumentException("Each page index must be in the document, and once only.", nameof(order));
        foreach (var page in pages.Where((_, pageIndex) => !order.Contains(pageIndex))) document.Pages.Remove(page);
        for (int i = 0; i < order.Count; i++) document.Pages.MovePage(document.Pages.Cast<PdfPage>().ToList().IndexOf(pages[order[i]]), i);
        return Save(document);
    }

    /// <summary>The PDF with a blank sheet of this size put in at <paramref name="pageIndex"/> (the page count adds it at the end).</summary>
    public static byte[] InsertBlank(byte[] pdfBytes, int pageIndex, double widthMm, double heightMm)
    {
        if (!BlankPdf.IsValidSide(widthMm) || !BlankPdf.IsValidSide(heightMm))
            throw new ArgumentOutOfRangeException(nameof(widthMm), $"Each side must be from {PaperSize.MinSideMm} to {PaperSize.MaxSideMm} mm.");
        using var document = Open(pdfBytes);
        var page = document.InsertPage(pageIndex);
        page.Width = XUnit.FromMillimeter(widthMm);
        page.Height = XUnit.FromMillimeter(heightMm);
        return Save(document);
    }

    /// <summary>The PDF with every page of the PDF at <paramref name="otherPath"/> put in at <paramref name="pageIndex"/>, with their markups.</summary>
    public static byte[] InsertFrom(byte[] pdfBytes, int pageIndex, string otherPath)
    {
        using var document = Open(pdfBytes);
        using var other = OpenToImport(otherPath);
        var layers = new LayerImport(document, other);
        layers.Finish(Enumerable.Range(0, other.PageCount).Select(i => document.Pages.Insert(pageIndex + i, other.Pages[i])).ToList());
        return Save(document);
    }

    /// <summary>
    /// The PDF with the pages in <paramref name="pages"/> (in page order) swapped for the first pages of the PDF at
    /// <paramref name="otherPath"/>, such as a new revision of a drawing. Each new page takes over the markups (all annotations)
    /// and the scale of the page it replaces, and the bookmarks and links to it; its own annotations, and scale if it has one, stay too.
    /// </summary>
    public static byte[] Replace(byte[] pdfBytes, IReadOnlyCollection<int> pages, string otherPath)
    {
        using var document = Open(pdfBytes);
        using var other = OpenToImport(otherPath);
        var sorted = pages.Distinct().Order().ToList();
        if (sorted.Count == 0 || sorted[0] < 0 || sorted[^1] >= document.PageCount)
            throw new ArgumentException("Each page to replace must be in the document.", nameof(pages));
        if (other.PageCount < sorted.Count)
            throw new InvalidOperationException($"{Path.GetFileName(otherPath)} has {other.PageCount} page{(other.PageCount == 1 ? "" : "s")}, too few to replace {sorted.Count}.");
        var layers = new LayerImport(document, other);
        var addedPages = new List<PdfPage>();
        var newPageOf = new Dictionary<int, PdfReference>(); // by the old page's object number
        for (int i = 0; i < sorted.Count; i++)
        {
            var old = document.Pages[sorted[i]];
            var added = document.Pages.Insert(sorted[i], other.Pages[i]);
            addedPages.Add(added);
            if (old.Elements.GetObject("/Annots") is PdfArray oldAnnotations)
            {
                var annotations = added.Elements.GetObject("/Annots") as PdfArray ?? new PdfArray(document);
                foreach (var item in oldAnnotations.Elements)
                {
                    if (((item as PdfReference)?.Value ?? item) is PdfDictionary annotation) annotation.Elements["/P"] = added.Reference!;
                    annotations.Elements.Add(item);
                }
                added.Elements["/Annots"] = annotations;
                old.Elements.Remove("/Annots"); // so removing the old page can't take them with it
            }
            if (!added.Elements.ContainsKey("/VP") && old.Elements["/VP"] is { } viewports) added.Elements["/VP"] = viewports;
            if (old.Reference is { } oldReference) newPageOf[oldReference.ObjectNumber] = added.Reference!;
            document.Pages.Remove(old);
        }
        Retarget(document, newPageOf);
        layers.Finish(addedPages);
        return Save(document);
    }

    /// <summary>
    /// The PDF with the pages in <paramref name="papers"/> put on other paper: a rectangle on the page as shown (view space),
    /// which may be smaller than the page, bigger or beside it. Nothing on the page moves or changes size, so its markups, links
    /// and scale stay right. What falls outside the paper no longer shows, but stays in the file: this is no redaction.
    /// </summary>
    public static byte[] ChangePaper(byte[] pdfBytes, IReadOnlyDictionary<int, ViewRect> papers)
    {
        using var document = Open(pdfBytes);
        foreach (var (pageIndex, paper) in papers)
        {
            if (pageIndex < 0 || pageIndex >= document.PageCount) throw new ArgumentException("Each page must be in the document.", nameof(papers));
            if (!BlankPdf.IsValidSide(paper.Width * DrawingScale.PaperMmPerPoint) || !BlankPdf.IsValidSide(paper.Height * DrawingScale.PaperMmPerPoint))
                throw new ArgumentOutOfRangeException(nameof(papers), $"Each side must be from {PaperSize.MinSideMm} to {PaperSize.MaxSideMm} mm.");
            var page = document.Pages[pageIndex];
            if (page.Elements.GetReal("/UserUnit") is not (0 or 1))
                throw new InvalidOperationException($"Page {pageIndex + 1} is drawn in units of its own, so its paper can't be measured in mm.");
            var old = PageGeometry.FromPage(page);
            var box = old.ToPdf(paper);
            PdfRectangle Box() => new(new XPoint(box.Left, box.Bottom), new XPoint(box.Right, box.Top));
            // Both boxes, so every program and printer takes it for a sheet this size. The crop box isn't just removed: one given
            // to all pages at once would then come back.
            page.Elements["/MediaBox"] = Box();
            page.Elements["/CropBox"] = Box();
            foreach (string key in new[] { "/BleedBox", "/TrimBox", "/ArtBox" }) page.Elements.Remove(key);
            FitViewports(document, page, old, Box);
        }
        return Save(document);
    }

    /// <summary>A scale given to the whole old page goes with the whole new one; one given to a part of it (a detail) stays there.</summary>
    static void FitViewports(PdfDocument document, PdfPage page, PageGeometry old, Func<PdfRectangle> box)
    {
        if (page.Elements.GetObject("/VP") is not PdfArray viewports) return;
        var fitted = viewports.Elements.Select(item =>
        {
            if (((item as PdfReference)?.Value ?? item) is not PdfDictionary viewport) return item;
            var area = viewport.Elements.GetRectangle("/BBox");
            bool wholePage = Math.Abs(Math.Min(area.X1, area.X2) - old.Left) < 1 && Math.Abs(Math.Min(area.Y1, area.Y2) - old.Bottom) < 1
                && Math.Abs(Math.Max(area.X1, area.X2) - old.Right) < 1 && Math.Abs(Math.Max(area.Y1, area.Y2) - old.Top) < 1;
            if (!wholePage) return item;
            var copy = new PdfDictionary(document); // pages may share the one in the file
            foreach (var key in viewport.Elements.Keys) copy.Elements[key] = viewport.Elements[key];
            copy.Elements["/BBox"] = box();
            return copy;
        }).ToArray();
        page.Elements["/VP"] = new PdfArray(document, fitted);
    }

    /// <summary>Makes bookmarks, named destinations, links and the page the file opens at go to the new pages instead of the ones they replace.</summary>
    static void Retarget(PdfDocument document, Dictionary<int, PdfReference> newPageOf)
    {
        var catalog = document.Internals.Catalog;
        var toVisit = new Stack<PdfItem?>([catalog.Elements["/Outlines"], catalog.Elements["/Dests"], catalog.Elements["/OpenAction"],
            (catalog.Elements.GetObject("/Names") as PdfDictionary)?.Elements["/Dests"]]);
        foreach (PdfPage page in document.Pages)
            foreach (var item in (page.Elements.GetObject("/Annots") as PdfArray)?.Elements ?? Enumerable.Empty<PdfItem>())
                if (AnnotationReader.Resolve(item) is PdfDictionary annotation)
                {
                    toVisit.Push(annotation.Elements["/Dest"]);
                    toVisit.Push(annotation.Elements["/A"]);
                }
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        while (toVisit.TryPop(out var next))
        {
            if (AnnotationReader.Resolve(next) is not PdfObject value || !seen.Add(value)) continue;
            if (value is PdfArray array)
                for (int i = 0; i < array.Elements.Count; i++)
                {
                    if (array.Elements[i] is PdfReference target && newPageOf.TryGetValue(target.ObjectNumber, out var newPage)) array.Elements[i] = newPage;
                    else toVisit.Push(array.Elements[i]);
                }
            else if (value is PdfDictionary dictionary && dictionary.Elements.GetName("/Type") is not ("/Page" or "/StructElem"))
                foreach (var key in dictionary.Elements.Keys) toVisit.Push(dictionary.Elements[key]);
        }
    }

    /// <summary>Opens another PDF to take pages from. Refuses one that needs a password, or that its author protected against changes.</summary>
    static PdfDocument OpenToImport(string path)
    {
        var other = PdfReader.Open(path, PdfDocumentOpenMode.Import, request => request.Abort = true) ?? throw new PasswordProtectedPdfException();
        if (!PdfCombiner.IsProtectedAgainstChanges(path)) return other;
        other.Dispose();
        throw new InvalidOperationException($"{Path.GetFileName(path)} is protected against changes, so its pages can't be taken into another PDF.");
    }

    static PdfDocument Open(byte[] pdfBytes) =>
        PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Modify, request => request.Abort = true)
            ?? throw new InvalidOperationException("A password is needed to change this file.");

    static byte[] Save(PdfDocument document)
    {
        DeletedPages.Forget(document); // or bookmarks and the like keep removed pages in the file, at full size
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }
}
