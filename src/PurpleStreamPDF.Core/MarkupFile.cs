using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using static PurpleStreamPDF.Core.AnnotationReader;

namespace PurpleStreamPDF.Core;

/// <summary>An opened PDF: its pages and its editable markups, which the user changes in <see cref="MarkupsByPage"/>.</summary>
public sealed record LoadedPdf(
    byte[] OriginalBytes,
    List<PageGeometry> Pages,
    Dictionary<int, List<Markup>> MarkupsByPage)
{
    /// <summary>Why the file can only be viewed, or null if markups can be edited and saved.</summary>
    public string? ViewOnlyReason { get; init; }

    /// <summary>True for a file with a digital signature, which saving any change into it makes invalid.</summary>
    public bool IsSigned { get; init; }

    /// <summary>
    /// The drawing scale of each page that has one, as real mm per point (see <see cref="DrawingScale"/>): read from the
    /// page's viewport (/VP, as other viewers write it) or set by the user. Saving writes a viewport for pages that have none.
    /// </summary>
    public Dictionary<int, double> MmPerPointByPage { get; init; } = [];

    /// <summary>Every markup as read from the file, including ones the user has since deleted.</summary>
    internal List<Markup> MarkupsFromFile { get; } = MarkupsByPage.Values.SelectMany(markups => markups).ToList();

    readonly int[] _rotationsFromFile = Pages.Select(page => page.Rotation).ToArray();

    /// <summary>
    /// Turns a page by <paramref name="degrees"/> (a multiple of 90, positive clockwise). The markups stay on the drawing:
    /// they are kept in PDF space, which doesn't turn. Saving writes the page's new /Rotate.
    /// </summary>
    public void RotatePage(int pageIndex, int degrees) =>
        Pages[pageIndex] = Pages[pageIndex] with { Rotation = PageGeometry.NormalizeRotation(Pages[pageIndex].Rotation + degrees) };

    /// <summary>The document's layers as the user has them now (see <see cref="PdfLayers"/>): saving writes them.</summary>
    public List<PdfLayer> Layers { get; init; } = [];

    /// <summary>The layers as read from the file.</summary>
    internal IReadOnlyList<PdfLayer> LayersFromFile { get; init; } = [];

    /// <summary>True when a layer was added, deleted, moved, or switched on or off since the file was read.</summary>
    public bool HasChangedLayers => !Layers.SequenceEqual(LayersFromFile);

    /// <summary>Annotations PurpleStreamPDF could read but not copy (a pasted picture, say): saving leaves them as they are.</summary>
    internal HashSet<string> Untouched { get; init; } = [];

    /// <summary>True when a page was turned since the file was read.</summary>
    public bool HasTurnedPages => Pages.Where((page, pageIndex) => page.Rotation != _rotationsFromFile[pageIndex]).Any();
}

/// <summary>The PDF needs a password just to be opened.</summary>
public sealed class PasswordProtectedPdfException() : Exception(
    "This PDF is password-protected. PurpleStreamPDF can't open password-protected files: remove the password first.");

/// <summary>Loads and saves markups as standard PDF annotations. Annotations PurpleStreamPDF can't edit are left untouched.</summary>
public static class MarkupFile
{
    public static LoadedPdf Load(string filePath) => Load(File.ReadAllBytes(filePath));

    /// <summary>Loads a PDF held in memory, such as an overlay that hasn't been saved yet.</summary>
    public static LoadedPdf Load(byte[] originalBytes)
    {
        PdfDocument document;
        bool askedForPassword = false;
        try
        {
            document = OpenForEditing(originalBytes, () => askedForPassword = true);
        }
        catch (Exception exception)
        {
            // PDFsharp can't read every file PDFium can, and needs the owner password to change protected files.
            // Show the file anyway, without markup editing.
            string reason = askedForPassword ? "the file is protected against changes" : exception.Message;
            try
            {
                return LoadViewOnly(originalBytes, reason);
            }
            catch when (askedForPassword)
            {
                throw new PasswordProtectedPdfException(); // PDFium can't open it either: it needs the password to view
            }
        }
        using var _ = document;

        var pages = new List<PageGeometry>();
        var markupsByPage = new Dictionary<int, List<Markup>>();
        var scales = new Dictionary<int, double>();
        var pictures = new List<(PlacedSheetMarkup Sheet, int PageIndex, int IndexInPage)>();
        for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
        {
            var geometry = PageGeometry.FromPage(document.Pages[pageIndex]);
            pages.Add(geometry);
            markupsByPage[pageIndex] = ReadEditableMarkups(document.Pages[pageIndex], pageIndex, geometry, pictures);
            if (ViewportScale(document.Pages[pageIndex]) is { } scale) scales[pageIndex] = scale;
        }
        var untouched = FillPictureSources(originalBytes, pictures, markupsByPage);
        var layers = PdfLayers.Read(document);
        return new LoadedPdf(originalBytes, pages, markupsByPage) { MmPerPointByPage = scales, Layers = [.. layers], LayersFromFile = layers, Untouched = untouched, IsSigned = HasSignature(document) };
    }

    /// <summary>
    /// Annotations the page must be drawn without, because the markup layer draws them instead:
    /// markups from the file that were changed or deleted, and every CAD entity (so the CAD layer can be switched off).
    /// Other unchanged ones keep their own appearance from the file.
    /// </summary>
    public static IReadOnlySet<string> AnnotationsToHide(LoadedPdf loaded)
    {
        // By annotation key, not by object: undo puts back copies of the markups, like Save, which also matches by key.
        var unchangedKeys = loaded.MarkupsByPage.Values.SelectMany(markups => markups)
            .Where(markup => markup.IsUnchangedFromFile && markup is not CadMarkup)
            .Select(markup => markup.Origin!.AnnotationKey)
            .ToHashSet();
        return loaded.MarkupsFromFile
            .Select(markup => markup.Origin!.AnnotationKey)
            .Where(key => !unchangedKeys.Contains(key))
            .ToHashSet();
    }

    /// <summary>
    /// The file's bytes for drawing the pages, turned as the user turned them, its layers on or off as the user has
    /// them, without the annotations in <paramref name="annotationsToHide"/>. PDFium draws annotations on layers that
    /// are off all the same, so those are left out too.
    /// </summary>
    public static byte[] RenderBytes(LoadedPdf loaded, IReadOnlySet<string> annotationsToHide)
    {
        if (annotationsToHide.Count == 0 && !loaded.HasTurnedPages && !loaded.HasChangedLayers && loaded.Layers.All(layer => layer.Visible)) return loaded.OriginalBytes;
        using var document = OpenForEditing(loaded.OriginalBytes);
        if (loaded.HasChangedLayers) PdfLayers.Write(document, loaded.Layers, loaded.LayersFromFile);
        for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
        {
            WriteRotation(document.Pages[pageIndex], loaded.Pages[pageIndex]);
            if (document.Pages[pageIndex].Elements.GetObject("/Annots") is not PdfArray annotations) continue;
            var removedAnnotations = new HashSet<PdfDictionary>();
            for (int i = annotations.Elements.Count - 1; i >= 0; i--)
            {
                if (!annotationsToHide.Contains(AnnotationKey(annotations.Elements[i], pageIndex, i))) continue;
                if (Resolve(annotations.Elements[i]) is PdfDictionary annotation) removedAnnotations.Add(annotation);
                annotations.Elements.RemoveAt(i);
            }
            RemoveDependents(annotations, removedAnnotations);
        }
        PdfLayers.RemoveHiddenAnnotations(document);
        return SaveToBytes(document);
    }

    /// <summary>True if a signature field of the document's form is signed.</summary>
    static bool HasSignature(PdfDocument document)
    {
        var toVisit = new Stack<(PdfItem? Field, bool IsSignature)>();
        void Push(PdfDictionary? holder, string key, bool isSignature)
        {
            foreach (var item in (holder?.Elements.GetObject(key) as PdfArray)?.Elements ?? Enumerable.Empty<PdfItem>()) toVisit.Push((item, isSignature));
        }
        Push(document.Internals.Catalog.Elements.GetObject("/AcroForm") as PdfDictionary, "/Fields", false);
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        while (toVisit.TryPop(out var next))
        {
            if (Resolve(next.Field) is not PdfDictionary field || !seen.Add(field)) continue;
            // A field without a type of its own has that of the field it is in.
            bool isSignature = field.Elements.ContainsKey("/FT") ? field.Elements.GetName("/FT") == "/Sig" : next.IsSignature;
            if (isSignature && field.Elements.GetObject("/V") is PdfDictionary) return true;
            Push(field, "/Kids", isSignature);
        }
        return false;
    }

    static LoadedPdf LoadViewOnly(byte[] pdfBytes, string reason)
    {
        var renderer = new PdfRenderer(pdfBytes);
        var pages = Enumerable.Range(0, renderer.PageCount).Select(pageIndex =>
        {
            var (width, height) = renderer.PageSize(pageIndex);
            return new PageGeometry(0, 0, width, height, 0); // only used for display, so the real crop box and rotation don't matter
        }).ToList();
        var noMarkups = Enumerable.Range(0, renderer.PageCount).ToDictionary(pageIndex => pageIndex, _ => new List<Markup>());
        return new LoadedPdf(pdfBytes, pages, noMarkups) { ViewOnlyReason = reason };
    }

    /// <summary>
    /// Writes the original document with <paramref name="markupsByPage"/> as its editable markups:
    /// markups read from the file and not changed stay exactly as they were, changed ones are updated in place,
    /// deleted ones are removed (with their pop-ups and replies) and new ones are added.
    /// </summary>
    public static void Save(LoadedPdf loaded, IReadOnlyDictionary<int, List<Markup>> markupsByPage, string targetPath)
    {
        using var document = WithMarkups(loaded, markupsByPage);

        // Write next to the target and swap at the end, so a failed save never damages an existing file.
        string temporaryPath = targetPath + ".saving";
        try
        {
            document.Save(temporaryPath);
            File.Move(temporaryPath, targetPath, overwrite: true);
        }
        catch
        {
            File.Delete(temporaryPath);
            throw;
        }
    }

    /// <summary>The file as <see cref="Save"/> writes it, its markups, turns and scales in it, held in memory (to change its pages, say).</summary>
    public static byte[] SaveToBytes(LoadedPdf loaded)
    {
        using var document = WithMarkups(loaded, loaded.MarkupsByPage);
        return SaveToBytes(document);
    }

    /// <summary>
    /// The file with its markups as <see cref="SaveToBytes(LoadedPdf)"/> gives it, but without those on layers that are
    /// off: for printing, pictures and flattened copies, which show what the screen shows.
    /// </summary>
    public static byte[] ShownToBytes(LoadedPdf loaded)
    {
        using var document = WithMarkups(loaded, loaded.MarkupsByPage);
        PdfLayers.RemoveHiddenAnnotations(document);
        return SaveToBytes(document);
    }

    static PdfDocument WithMarkups(LoadedPdf loaded, IReadOnlyDictionary<int, List<Markup>> markupsByPage)
    {
        var document = OpenForEditing(loaded.OriginalBytes);
        try
        {
            // Layers first: the markups find theirs by name.
            if (loaded.HasChangedLayers) PdfLayers.Write(document, loaded.Layers, loaded.LayersFromFile);
            WriteMarkups(document, loaded, markupsByPage);
            DeletedPages.Forget(document); // slims a file whose deleted pages were kept by bookmarks and the like
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    static void WriteMarkups(PdfDocument document, LoadedPdf loaded, IReadOnlyDictionary<int, List<Markup>> markupsByPage)
    {
        for (int pageIndex = 0; pageIndex < document.PageCount; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            var geometry = loaded.Pages[pageIndex];
            var markups = markupsByPage.GetValueOrDefault(pageIndex) ?? [];
            // Reading the file's own annotations below needs the page as the file has it, so it is turned at the end.
            var geometryInFile = PageGeometry.FromPage(page);
            var markupsFromFile = markups.Where(markup => markup.Origin != null).ToDictionary(markup => markup.Origin!.AnnotationKey);
            var annotationOf = new Dictionary<Markup, PdfItem>();

            if (page.Elements.GetObject("/Annots") is PdfArray annotations)
            {
                var removedAnnotations = new HashSet<PdfDictionary>();
                for (int i = annotations.Elements.Count - 1; i >= 0; i--)
                {
                    if (Resolve(annotations.Elements[i]) is not PdfDictionary annotation) continue;
                    if (AnnotationReader.TryRead(annotation, geometryInFile) == null
                        || loaded.Untouched.Contains(AnnotationKey(annotations.Elements[i], pageIndex, i))) continue; // not ours to touch

                    if (!markupsFromFile.TryGetValue(AnnotationKey(annotations.Elements[i], pageIndex, i), out var markup))
                    {
                        removedAnnotations.Add(annotation);
                        annotations.Elements.RemoveAt(i);
                    }
                    else if (annotationOf.ContainsKey(markup)) annotations.Elements.RemoveAt(i); // listed twice in a malformed file: once will do
                    else
                    {
                        annotationOf[markup] = annotations.Elements[i];
                        if (markup.Fingerprint() != markup.Origin!.Fingerprint) AnnotationWriter.Update(document, annotation, markup, geometry);
                    }
                }
                RemoveDependents(annotations, removedAnnotations);
            }

            foreach (var markup in markups.Where(markup => markup.Origin == null))
                AnnotationsOf(page).Elements.Add(annotationOf[markup] = AnnotationWriter.Create(document, markup, geometry).Reference!);
            if (annotationOf.Count > 1) Restack(AnnotationsOf(page), markups.Where(annotationOf.ContainsKey).OrderBy(Markup.StackingBand).Select(markup => annotationOf[markup]));

            if (loaded.MmPerPointByPage.TryGetValue(pageIndex, out double mmPerPoint)) WriteScale(document, page, geometry, mmPerPoint);
            WriteRotation(page, geometry);
        }
    }

    /// <summary>Gives the page the rotation the user turned it to, if that isn't the file's.</summary>
    static void WriteRotation(PdfPage page, PageGeometry geometry)
    {
        if (PageGeometry.FromPage(page).Rotation != geometry.Rotation) page.Elements["/Rotate"] = new PdfInteger(geometry.Rotation);
    }

    /// <summary>Marks the viewport that holds the page's scale as set in PurpleStreamPDF, where the page has viewports with other scales too.</summary>
    const string PageScaleKey = "/PocketPDFPageScale";

    /// <summary>
    /// The scale the user set for the page, or else the one its viewports have. Null if they have none, or different ones
    /// (a 1:100 plan beside a 1:20 detail): one page-wide scale would then measure one of them wrong, so the user sets the scale instead.
    /// </summary>
    static double? ViewportScale(PdfPage page)
    {
        var viewports = Viewports(page);
        if (viewports.Find(viewport => viewport.Elements.ContainsKey(PageScaleKey)) is { } pageWide && ScaleOf(pageWide) is { } set) return set;
        var scales = viewports.Select(ScaleOf).OfType<double>().ToList();
        return scales.Count > 0 && scales.All(scale => SameScale(scale, scales[0])) ? scales[0] : null;
    }

    static List<PdfDictionary> Viewports(PdfPage page) =>
        page.Elements.GetObject("/VP") is PdfArray viewports ? viewports.Elements.Select(Resolve).OfType<PdfDictionary>().ToList() : [];

    static double? ScaleOf(PdfDictionary viewport) => MeasureDictionary.MmPerPoint(viewport.Elements["/Measure"]);

    static bool SameScale(double a, double b) => Math.Abs(a - b) <= b * 1e-6;

    /// <summary>
    /// Gives the page this scale, if it isn't the one it has in the file. Viewports that all had one scale get the new
    /// one. Where they differ they stay, and the page's scale goes in a viewport of its own, first: other viewers use the
    /// last viewport a point lies in, so there the details keep theirs.
    /// </summary>
    static void WriteScale(PdfDocument document, PdfPage page, PageGeometry geometry, double mmPerPoint)
    {
        var inFile = ViewportScale(page);
        if (inFile is { } same && SameScale(same, mmPerPoint)) return;
        // New dictionaries: pages may share the ones in the file.
        var viewports = Viewports(page).Where(viewport => !viewport.Elements.ContainsKey(PageScaleKey)).Select(viewport =>
        {
            var copy = new PdfDictionary(document);
            foreach (var key in viewport.Elements.Keys) copy.Elements[key] = viewport.Elements[key];
            return copy;
        }).ToList();
        var scaled = viewports.Where(viewport => ScaleOf(viewport) != null).ToList();
        if (scaled.Count > 0 && scaled.All(viewport => SameScale(ScaleOf(viewport)!.Value, ScaleOf(scaled[0])!.Value)))
            foreach (var viewport in scaled) viewport.Elements["/Measure"] = MeasureDictionary.Create(document, mmPerPoint);
        else
        {
            var sheet = new PdfDictionary(document)
            {
                Elements =
                {
                    ["/Type"] = new PdfName("/Viewport"),
                    ["/BBox"] = new PdfArray(document, new PdfReal(geometry.Left), new PdfReal(geometry.Bottom), new PdfReal(geometry.Right), new PdfReal(geometry.Top)),
                    ["/Name"] = new PdfString("Sheet"),
                    ["/Measure"] = MeasureDictionary.Create(document, mmPerPoint),
                },
            };
            if (scaled.Count > 0) sheet.Elements[PageScaleKey] = new PdfBoolean(true);
            viewports.Insert(0, sheet);
        }
        page.Elements["/VP"] = new PdfArray(document, viewports.ToArray<PdfItem>());
    }

    /// <summary>Reads the editable annotations on a page into markups. Each markup remembers which annotation it came from.</summary>
    /// <summary>
    /// Gives each pasted picture its source: what its annotation shows, on a page of its own. Only a document opened for
    /// import can hand pages over, so the file is opened once more. A picture that can't be copied stays untouched in the file:
    /// its key is returned.
    /// </summary>
    static HashSet<string> FillPictureSources(byte[] originalBytes, List<(PlacedSheetMarkup Sheet, int PageIndex, int IndexInPage)> pictures, Dictionary<int, List<Markup>> markupsByPage)
    {
        var untouched = new HashSet<string>();
        if (pictures.Count == 0) return untouched;
        PdfDocument? input = null;
        try { input = PdfReader.Open(new MemoryStream(originalBytes), PdfDocumentOpenMode.Import); }
        catch (Exception exception) when (exception is not OutOfMemoryException) { }
        using var _ = input;
        foreach (var (sheet, pageIndex, indexInPage) in pictures)
        {
            try
            {
                var page = input!.Pages[pageIndex];
                var annotation = (PdfDictionary)Resolve(((PdfArray)page.Elements.GetObject("/Annots")!).Elements[indexInPage])!;
                sheet.Source = PlacedSheet.FromAppearance(page, annotation);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                markupsByPage[pageIndex].Remove(sheet);
                untouched.Add(sheet.Origin!.AnnotationKey);
            }
        }
        return untouched;
    }

    static List<Markup> ReadEditableMarkups(PdfPage page, int pageIndex, PageGeometry geometry, List<(PlacedSheetMarkup, int, int)> pictures)
    {
        var markups = new List<Markup>();
        if (page.Elements.GetObject("/Annots") is not PdfArray annotations) return markups;
        var seen = new HashSet<string>(); // a malformed file can list one annotation twice

        for (int i = 0; i < annotations.Elements.Count; i++)
        {
            if (Resolve(annotations.Elements[i]) is not PdfDictionary annotation) continue;
            if (AnnotationReader.TryRead(annotation, geometry) is not { } markup || !seen.Add(AnnotationKey(annotations.Elements[i], pageIndex, i))) continue;
            var rect = annotation.Elements.GetRectangle("/Rect");
            var bounds = new PdfRect(Math.Min(rect.X1, rect.X2), Math.Min(rect.Y1, rect.Y2), Math.Max(rect.X1, rect.X2), Math.Max(rect.Y1, rect.Y2));
            markup.Origin = new AnnotationOrigin(AnnotationKey(annotations.Elements[i], pageIndex, i), markup.Fingerprint(), bounds);
            markups.Add(markup);
            if (markup is PlacedSheetMarkup { Source.Length: 0 } picture) pictures.Add((picture, pageIndex, i));
        }
        return markups;
    }

    /// <summary>
    /// Identifies an annotation in the original file: its object number, or its place in the page's list if it has none.
    /// Load and Save both read the same original bytes, so the key finds the same annotation.
    /// </summary>
    static string AnnotationKey(PdfItem item, int pageIndex, int indexInPage) =>
        item is PdfReference reference ? $"object {reference.ObjectID}" : $"page {pageIndex} item {indexInPage}";

    /// <summary>Removes the pop-ups and replies of deleted annotations, and replies to those replies.</summary>
    internal static void RemoveDependents(PdfArray annotations, HashSet<PdfDictionary> removedAnnotations)
    {
        bool removedAny = true;
        while (removedAny)
        {
            removedAny = false;
            for (int i = annotations.Elements.Count - 1; i >= 0; i--)
            {
                if (Resolve(annotations.Elements[i]) is not PdfDictionary annotation) continue;
                bool isPopupOfRemoved = annotation.Elements.GetObject("/Parent") is PdfDictionary parent && removedAnnotations.Contains(parent);
                bool isReplyToRemoved = annotation.Elements.GetObject("/IRT") is PdfDictionary repliedTo && removedAnnotations.Contains(repliedTo);
                if (!isPopupOfRemoved && !isReplyToRemoved) continue;
                removedAnnotations.Add(annotation);
                annotations.Elements.RemoveAt(i);
                removedAny = true;
            }
        }
    }

    /// <summary>
    /// Puts the markups' annotations in the order they stack on screen (later ones drawn on top), in the places they already
    /// fill in the page's list, so other annotations (pop-ups, form fields, links) keep theirs.
    /// </summary>
    static void Restack(PdfArray annotations, IEnumerable<PdfItem> inStackingOrder)
    {
        var ours = inStackingOrder.ToList();
        var oursSet = new HashSet<PdfItem>(ours, ReferenceEqualityComparer.Instance);
        var places = Enumerable.Range(0, annotations.Elements.Count).Where(i => oursSet.Contains(annotations.Elements[i])).ToList();
        var stillThere = places.Select(i => annotations.Elements[i]).ToHashSet(ReferenceEqualityComparer.Instance);
        ours.RemoveAll(item => !stillThere.Contains(item)); // a reply to a deleted markup went with it
        for (int k = 0; k < places.Count; k++) annotations.Elements[places[k]] = ours[k];
    }

    static PdfArray AnnotationsOf(PdfPage page)
    {
        if (page.Elements.GetObject("/Annots") is PdfArray existing) return existing;
        var annotations = new PdfArray(page.Owner);
        page.Elements["/Annots"] = annotations;
        return annotations;
    }

    /// <summary>Opens a PDF for changing. Never prompts for a password: if one is needed, it gives up and calls <paramref name="onPasswordNeeded"/>.</summary>
    static PdfDocument OpenForEditing(byte[] pdfBytes, Action? onPasswordNeeded = null)
    {
        var document = PdfReader.Open(new MemoryStream(pdfBytes), PdfDocumentOpenMode.Modify, passwordRequest =>
        {
            onPasswordNeeded?.Invoke();
            passwordRequest.Abort = true;
        });
        // PDFsharp returns null instead of throwing when the password request is aborted.
        if (document == null) throw new InvalidOperationException("A password is needed to change this file.");
        PdfLayers.NameApart(document);
        return document;
    }

    static byte[] SaveToBytes(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }
}
