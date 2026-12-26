using Docnet.Core;
using Docnet.Core.Models;

namespace PurpleStreamPDF.Core;

/// <summary>
/// The only gateway to PDFium. PDFium is not thread-safe, so every call goes through one lock. Docnet only loads and
/// starts PDFium: its document readers crash the app at random (see <see cref="VectorExtractor"/>).
/// </summary>
public sealed class PdfRenderer
{
    static readonly object PdfiumLock = new();
    static int _quickWaiting;

    readonly byte[] _pdfBytes;
    readonly Dictionary<int, PageText> _textByPage = []; // guarded by PdfiumLock
    readonly Dictionary<int, (List<LineSegment> Segments, List<PdfPoint> CircleCenters, List<PdfPoint> Quadrants)> _lineWorkByPage = []; // guarded by PdfiumLock

    public int PageCount { get; }

    public PdfRenderer(byte[] pdfBytes)
    {
        _pdfBytes = pdfBytes;
        PageCount = Quick(() =>
        {
            _ = DocLib.Instance; // makes sure Docnet has started PDFium before calling it directly
            return VectorExtractor.PageCount(pdfBytes);
        });
    }

    /// <summary>
    /// A renderer for <paramref name="pdfBytes"/>, the same pages with other annotations: the text and line work read so far
    /// stay, as neither is read from annotations.
    /// </summary>
    public PdfRenderer WithAnnotationsOf(byte[] pdfBytes)
    {
        var renderer = new PdfRenderer(pdfBytes);
        return Quick(() =>
        {
            foreach (var (pageIndex, text) in _textByPage) renderer._textByPage[pageIndex] = text;
            foreach (var (pageIndex, lineWork) in _lineWorkByPage) renderer._lineWorkByPage[pageIndex] = lineWork;
            return renderer;
        });
    }

    /// <summary>For a call that takes no time and may come from the window's own thread: a page being drawn lets it go first (see <see cref="LetQuickCallsIn"/>).</summary>
    static T Quick<T>(Func<T> call)
    {
        Interlocked.Increment(ref _quickWaiting);
        bool isWaiting = true;
        try
        {
            lock (PdfiumLock)
            {
                Interlocked.Decrement(ref _quickWaiting);
                isWaiting = false;
                return call();
            }
        }
        finally
        {
            if (isWaiting) Interlocked.Decrement(ref _quickWaiting);
        }
    }

    internal static bool IsQuickCallWaiting => Volatile.Read(ref _quickWaiting) > 0;

    /// <summary>
    /// Called with the lock held once, halfway through drawing a page: hands the lock to the quick calls waiting for it, then takes
    /// it back. PDFium allows other calls between the steps of a page drawn in steps, as long as they leave that page alone.
    /// </summary>
    internal static void LetQuickCallsIn()
    {
        Monitor.Exit(PdfiumLock);
        try
        {
            SpinWait.SpinUntil(() => !IsQuickCallWaiting);
        }
        finally
        {
            Monitor.Enter(PdfiumLock);
        }
    }

    /// <summary>Runs <paramref name="call"/> with the PDFium lock if it is free this moment; false if it isn't.</summary>
    internal static bool TryWithLock(Action call)
    {
        if (!Monitor.TryEnter(PdfiumLock)) return false;
        try
        {
            call();
            return true;
        }
        finally
        {
            Monitor.Exit(PdfiumLock);
        }
    }

    /// <summary>Page size as displayed, in whole points. Doesn't wait for a page being drawn.</summary>
    public (double Width, double Height) PageSize(int pageIndex) => Quick(() => VectorExtractor.PageSize(_pdfBytes, pageIndex));

    /// <summary>The page's text with character boxes in view points. Read once per page; empty if the text is drawn as lines.</summary>
    public PageText GetText(int pageIndex)
    {
        // PDFium gives whole pixels: reading at 4x gives boxes to a quarter point, enough for 2 mm drawing text.
        const int Scale = 4;
        lock (PdfiumLock)
        {
            if (_textByPage.TryGetValue(pageIndex, out var cached)) return cached;
            var characters = VectorExtractor.ReadCharacters(_pdfBytes, pageIndex, Scale).Select(character =>
            {
                var (_, left, top, right, bottom) = character; // on rotated pages left and right (or top and bottom) can come swapped
                return new PageCharacter(character.Char, new ViewRect(
                    Math.Min(left, right) / (double)Scale, Math.Min(top, bottom) / (double)Scale,
                    Math.Max(left, right) / (double)Scale, Math.Max(top, bottom) / (double)Scale));
            }).ToList();
            return _textByPage[pageIndex] = new PageText(characters);
        }
    }

    /// <summary>The page's characters with their fonts, and its pictures, for <see cref="WordExport"/>. Not cached: read once per export.</summary>
    public ReportPage ReadReportPage(int pageIndex)
    {
        lock (PdfiumLock) return VectorExtractor.ReadReportPage(_pdfBytes, pageIndex);
    }

    /// <summary>The page's line work in PDF space, for snapping. Read once per page; empty for a scan.</summary>
    public IReadOnlyList<LineSegment> GetLineWork(int pageIndex) => LineWork(pageIndex).Segments;

    /// <summary>The centres of the circles in the page's line work, in PDF space, for snapping.</summary>
    public IReadOnlyList<PdfPoint> GetCircleCenters(int pageIndex) => LineWork(pageIndex).CircleCenters;

    /// <summary>The quarter points of the circles and arcs in the page's line work, in PDF space, for snapping.</summary>
    public IReadOnlyList<PdfPoint> GetArcQuadrants(int pageIndex) => LineWork(pageIndex).Quadrants;

    (List<LineSegment> Segments, List<PdfPoint> CircleCenters, List<PdfPoint> Quadrants) LineWork(int pageIndex)
    {
        lock (PdfiumLock)
        {
            if (_lineWorkByPage.TryGetValue(pageIndex, out var cached)) return cached;
            return _lineWorkByPage[pageIndex] = VectorExtractor.Extract(_pdfBytes, pageIndex);
        }
    }

    /// <summary>The drawing (no annotations) with and without its text, for <see cref="OverlapFinder"/>.</summary>
    public (PageBitmap WithText, PageBitmap WithoutText) RenderWithAndWithoutText(int pageIndex, double scale)
    {
        lock (PdfiumLock)
        {
            return VectorExtractor.RenderWithAndWithoutText(_pdfBytes, pageIndex, scale);
        }
    }

    /// <summary>
    /// Renders a page to BGRA pixels. scale 1 = 72 dpi. Without annotations it draws only the drawing itself (for comparing revisions).
    /// With hairlines every line of the drawing is one pixel wide, whatever its line weight. With an area, only that part
    /// of the page is drawn, so a close zoom can be sharp without drawing the whole sheet that big.
    /// </summary>
    /// <param name="cancel">Stops halfway once the image is out of date, as a dense sheet takes seconds.</param>
    /// <exception cref="OperationCanceledException">Stopped by <paramref name="cancel"/>.</exception>
    public (byte[] BgraPixels, int Width, int Height) Render(int pageIndex, double scale, bool includeAnnotations = true, bool hairlines = false,
        PixelArea? area = null, CancellationToken cancel = default)
    {
        lock (PdfiumLock)
        {
            cancel.ThrowIfCancellationRequested(); // out of date before its turn came
            return VectorExtractor.Render(_pdfBytes, pageIndex, scale, includeAnnotations ? (int)RenderFlags.RenderAnnotations : 0, hairlines, area, cancel);
        }
    }

    /// <summary>The PDF with its markups drawn into the pages for good, as they show on screen.</summary>
    public static byte[] Flatten(byte[] pdfBytes)
    {
        lock (PdfiumLock)
        {
            _ = DocLib.Instance;
            return VectorExtractor.Flatten(pdfBytes);
        }
    }

    internal static List<int> PagesNeedingImage(byte[] pdfBytes, IReadOnlyDictionary<int, List<PdfRect>> areasByPage)
    {
        lock (PdfiumLock)
        {
            _ = DocLib.Instance;
            return VectorExtractor.PagesNeedingImage(pdfBytes, areasByPage);
        }
    }

    internal static byte[] Redact(byte[] pdfBytes, IReadOnlyDictionary<int, List<PdfRect>> areasByPage)
    {
        lock (PdfiumLock)
        {
            _ = DocLib.Instance;
            return VectorExtractor.Redact(pdfBytes, areasByPage);
        }
    }
}
