using System.Runtime.InteropServices;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Redaction: takes out of the page content what lies under the given areas, for good. Text that reaches into an area
/// goes whole; an image inside it goes, one reaching in is painted white there; a path inside it goes, one reaching in is
/// cut at its edge. What can't be cut safely (forms, shadings, image masks, a path on a layer or cut by a clipping path)
/// turns the page into an image of itself instead, with the areas painted white.
/// </summary>
public static partial class VectorExtractor
{
    const int ImageObject = 3;
    const int CurvePieces = 16;
    const int NoIncremental = 2; // FPDF_NO_INCREMENTAL: a whole new file, so nothing redacted is left in an older revision
    /// <summary>A page turned into an image gets at most this many pixels (about 160 dpi on A0) and at most 300 dpi.</summary>
    const double MaxImagePixels = 40e6, MaxImageScale = 300 / 72.0;

    /// <summary>The pages that redacting their areas turns into images.</summary>
    internal static List<int> PagesNeedingImage(byte[] pdfBytes, IReadOnlyDictionary<int, List<PdfRect>> areasByPage) => WithDocument(pdfBytes, document =>
        areasByPage.Keys.Order().Where(pageIndex => WithLoadedPage(document, pageIndex, page => NeedsImage(page, areasByPage[pageIndex]))).ToList());

    /// <summary>The PDF with the content under each page's areas taken out. Annotations are left as they are.</summary>
    internal static byte[] Redact(byte[] pdfBytes, IReadOnlyDictionary<int, List<PdfRect>> areasByPage) => WithDocument(pdfBytes, document =>
    {
        foreach (var (pageIndex, areas) in areasByPage)
            WithLoadedPage(document, pageIndex, page =>
            {
                if (NeedsImage(page, areas)) RedactAsImage(document, page, areas);
                else RedactObjects(page, areas);
                if (!Native.FPDFPage_GenerateContent(page)) throw new InvalidOperationException($"Page {pageIndex + 1} couldn't be rewritten.");
                return true;
            });
        return SaveCopy(document);
    });

    static T WithLoadedPage<T>(IntPtr document, int pageIndex, Func<IntPtr, T> use)
    {
        var page = Native.FPDF_LoadPage(document, pageIndex);
        if (page == IntPtr.Zero) throw new InvalidDataException($"Page {pageIndex + 1} couldn't be read.");
        try
        {
            return use(page);
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }
    }

    static bool NeedsImage(IntPtr page, List<PdfRect> areas)
    {
        for (int i = 0, count = Native.FPDFPage_CountObjects(page); i < count; i++)
        {
            var pageObject = Native.FPDFPage_GetObject(page, i);
            var bounds = Bounds(pageObject);
            if (!areas.Any(area => MaskCutter.Overlaps(bounds, area)) || areas.Any(area => MaskCutter.Contains(area, bounds))) continue;
            bool canCut = Native.FPDFPageObj_GetType(pageObject) switch
            {
                TextObject => true,
                PathObject => Native.FPDFPageObj_CountMarks(pageObject) == 0 && ClipLeavesWhole(pageObject, bounds),
                ImageObject => Native.FPDFImageObj_GetImageMetadata(pageObject, page, out var metadata) && metadata.Colorspace != 0, // 0: an image mask
                _ => false,
            };
            if (!canCut) return true;
        }
        return false;
    }

    /// <summary>
    /// True if the object's clipping path cuts nothing off it: none, or rectangles round it. A cut-up path is drawn anew,
    /// without the clipping path, so one that does cut it (a CAD viewport) would let hidden parts show.
    /// </summary>
    static bool ClipLeavesWhole(IntPtr pageObject, PdfRect bounds)
    {
        var clip = Native.FPDFPageObj_GetClipPath(pageObject);
        if (clip == IntPtr.Zero) return true;
        int paths = Native.FPDFClipPath_CountPaths(clip); // -1: a clipping state that holds no clipping path
        for (int p = 0; p < paths; p++)
        {
            var points = new List<PdfPoint>();
            for (int s = 0, segments = Native.FPDFClipPath_CountPathSegments(clip, p); s < segments; s++)
            {
                Native.FPDFPathSegment_GetPoint(Native.FPDFClipPath_GetPathSegment(clip, p, s), out float x, out float y);
                points.Add(new(x, y));
            }
            if (points.Count == 0) return false;
            var box = PdfRect.Around(points);
            const double Tolerance = 0.01;
            bool isRectangle = points.All(point => (Math.Abs(point.X - box.Left) < Tolerance || Math.Abs(point.X - box.Right) < Tolerance)
                && (Math.Abs(point.Y - box.Bottom) < Tolerance || Math.Abs(point.Y - box.Top) < Tolerance));
            if (!isRectangle || !MaskCutter.Contains(box with { Left = box.Left - Tolerance, Bottom = box.Bottom - Tolerance, Right = box.Right + Tolerance, Top = box.Top + Tolerance }, bounds))
                return false;
        }
        return true;
    }

    static PdfRect Bounds(IntPtr pageObject)
    {
        Native.FPDFPageObj_GetBounds(pageObject, out float left, out float bottom, out float right, out float top);
        return new(left, bottom, right, top);
    }

    /// <summary>Takes out, paints white or cuts up each object under an area. New pieces take the place of what they replace, in drawing order.</summary>
    static void RedactObjects(IntPtr page, List<PdfRect> areas)
    {
        int count = Native.FPDFPage_CountObjects(page);
        var originals = Enumerable.Range(0, count).Select(i => Native.FPDFPage_GetObject(page, i)).ToList();
        var final = new List<IntPtr>();
        var gone = new HashSet<IntPtr>();
        int firstReplaced = count;
        for (int i = 0; i < count; i++)
        {
            var pageObject = originals[i];
            var bounds = Bounds(pageObject);
            if (!areas.Any(area => MaskCutter.Overlaps(bounds, area)))
            {
                final.Add(pageObject);
                continue;
            }
            int type = Native.FPDFPageObj_GetType(pageObject);
            if (type == TextObject || areas.Any(area => MaskCutter.Contains(area, bounds)))
                gone.Add(pageObject);
            else if (type == ImageObject)
            {
                PaintWhite(pageObject, areas);
                RemoveReplacementText(pageObject);
                final.Add(pageObject);
            }
            else // a path reaching into an area (NeedsImage let nothing else through)
            {
                gone.Add(pageObject);
                final.AddRange(CutPath(pageObject, areas));
                firstReplaced = Math.Min(firstReplaced, i);
            }
        }

        // PDFium can only add objects at the end: from the first cut path on, take every object off and put the new order back.
        for (int i = 0; i < count; i++)
        {
            if (i < firstReplaced && !gone.Contains(originals[i])) continue;
            Native.FPDFPage_RemoveObject(page, originals[i]);
        }
        int keptBefore = originals.Take(firstReplaced).Count(pageObject => !gone.Contains(pageObject));
        foreach (var pageObject in final.Skip(keptBefore)) Native.FPDFPage_InsertObject(page, pageObject);
        foreach (var pageObject in gone)
        {
            RemoveReplacementText(pageObject);
            Native.FPDFPageObj_Destroy(pageObject);
        }
    }

    /// <summary>Takes the text that stands in for the object (for copying and reading aloud) off its marked content, which other objects can share.</summary>
    static void RemoveReplacementText(IntPtr pageObject)
    {
        for (int i = 0, count = Native.FPDFPageObj_CountMarks(pageObject); i < count; i++)
        {
            var mark = Native.FPDFPageObj_GetMark(pageObject, new CULong((uint)i));
            foreach (string key in new[] { "ActualText", "Alt", "E" }) Native.FPDFPageObjMark_RemoveParam(pageObject, mark, key);
        }
    }

    /// <summary>The path's parts outside the areas, in page space: a fill and an outline, as the path has them. Its look goes with them.</summary>
    static List<IntPtr> CutPath(IntPtr path, List<PdfRect> areas)
    {
        var matrix = Native.FPDFPageObj_GetMatrix(path, out var own) ? own : Matrix.Identity;
        var subpaths = new List<(List<PdfPoint> Points, bool Closed)>();
        for (int i = 0, count = Native.FPDFPath_CountSegments(path); i < count; i++)
        {
            var segment = Native.FPDFPath_GetPathSegment(path, i);
            var point = PointOf(segment, matrix);
            switch (Native.FPDFPathSegment_GetType(segment))
            {
                case MoveTo:
                    subpaths.Add(([point], false));
                    break;
                case LineTo when subpaths.Count > 0:
                    subpaths[^1].Points.Add(point);
                    break;
                case BezierTo when subpaths.Count > 0 && i + 2 < count:
                    var control2 = PointOf(Native.FPDFPath_GetPathSegment(path, i + 1), matrix);
                    segment = Native.FPDFPath_GetPathSegment(path, i += 2);
                    var start = subpaths[^1].Points[^1];
                    var end = PointOf(segment, matrix);
                    for (int piece = 1; piece <= CurvePieces; piece++)
                    {
                        double t = (double)piece / CurvePieces, u = 1 - t;
                        double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                        subpaths[^1].Points.Add(new(a * start.X + b * point.X + c * control2.X + d * end.X, a * start.Y + b * point.Y + c * control2.Y + d * end.Y));
                    }
                    break;
            }
            if (Native.FPDFPathSegment_GetClose(segment) && subpaths.Count > 0) subpaths[^1] = (subpaths[^1].Points, true);
        }

        Native.FPDFPath_GetDrawMode(path, out int fillMode, out bool stroke);
        var pieces = new List<IntPtr>();
        if (fillMode != 0)
        {
            var rings = MaskCutter.CutRings(subpaths.Where(subpath => subpath.Points.Count >= 3).Select(subpath => subpath.Points), areas);
            if (NewPath(rings, close: true) is { } fill)
            {
                Native.FPDFPageObj_GetFillColor(path, out uint r, out uint g, out uint b, out uint alpha);
                Native.FPDFPageObj_SetFillColor(fill, r, g, b, alpha);
                Native.FPDFPath_SetDrawMode(fill, fillMode, false);
                pieces.Add(fill);
            }
        }
        if (stroke)
        {
            var lines = MaskCutter.CutLines(subpaths.Select(subpath => subpath.Closed ? [.. subpath.Points, subpath.Points[0]] : subpath.Points), areas);
            if (NewPath(lines, close: false) is { } outline)
            {
                // The outline is now drawn in page space, so its widths are scaled as the path's matrix scaled them.
                float scale = (float)Math.Sqrt(Math.Abs(matrix.A * matrix.D - matrix.B * matrix.C));
                Native.FPDFPageObj_GetStrokeColor(path, out uint r, out uint g, out uint b, out uint alpha);
                Native.FPDFPageObj_SetStrokeColor(outline, r, g, b, alpha);
                Native.FPDFPageObj_GetStrokeWidth(path, out float width);
                Native.FPDFPageObj_SetStrokeWidth(outline, width * scale);
                Native.FPDFPageObj_SetLineCap(outline, Native.FPDFPageObj_GetLineCap(path));
                Native.FPDFPageObj_SetLineJoin(outline, Native.FPDFPageObj_GetLineJoin(path));
                int dashCount = Native.FPDFPageObj_GetDashCount(path);
                if (dashCount > 0)
                {
                    var dashes = new float[dashCount];
                    Native.FPDFPageObj_GetDashArray(path, dashes, (UIntPtr)dashCount);
                    Native.FPDFPageObj_GetDashPhase(path, out float phase);
                    Native.FPDFPageObj_SetDashArray(outline, dashes.Select(dash => dash * scale).ToArray(), (UIntPtr)dashCount, phase * scale);
                }
                Native.FPDFPath_SetDrawMode(outline, 0, true);
                pieces.Add(outline);
            }
        }
        return pieces;
    }

    static IntPtr? NewPath(List<List<PdfPoint>> parts, bool close)
    {
        parts = parts.Where(part => part.Count >= 2).ToList();
        if (parts.Count == 0) return null;
        var path = Native.FPDFPageObj_CreateNewPath((float)parts[0][0].X, (float)parts[0][0].Y);
        for (int p = 0; p < parts.Count; p++)
        {
            if (p > 0) Native.FPDFPath_MoveTo(path, (float)parts[p][0].X, (float)parts[p][0].Y);
            foreach (var point in parts[p].Skip(1)) Native.FPDFPath_LineTo(path, (float)point.X, (float)point.Y);
            if (close) Native.FPDFPath_Close(path);
        }
        return path;
    }

    /// <summary>Paints the image white where the areas cover it (the pixels round each area's corners, so a turned image loses a little more).</summary>
    static void PaintWhite(IntPtr image, List<PdfRect> areas)
    {
        var bitmap = Native.FPDFImageObj_GetBitmap(image);
        if (bitmap == IntPtr.Zero) throw new InvalidOperationException("An image under a mask couldn't be read.");
        try
        {
            int width = Native.FPDFBitmap_GetWidth(bitmap), height = Native.FPDFBitmap_GetHeight(bitmap), stride = Native.FPDFBitmap_GetStride(bitmap);
            int bytesPerPixel = Native.FPDFBitmap_GetFormat(bitmap) switch
            {
                1 => 1, // grey
                2 => 3, // BGR
                3 or 4 => 4, // BGRx, BGRA
                _ => throw new InvalidOperationException("An image under a mask is in a form that can't be painted."),
            };
            Native.FPDFPageObj_GetMatrix(image, out var m);
            double determinant = m.A * m.D - m.B * m.C;
            if (Math.Abs(determinant) < 1e-9) return; // drawn with no size: nothing shows
            var buffer = Native.FPDFBitmap_GetBuffer(bitmap);
            foreach (var area in areas)
            {
                // Page to image space (the unit square, row 0 at its top), then to pixels.
                var corners = new[] { (area.Left, area.Bottom), (area.Right, area.Bottom), (area.Left, area.Top), (area.Right, area.Top) }.Select(corner =>
                {
                    double x = corner.Item1 - m.E, y = corner.Item2 - m.F;
                    double u = (m.D * x - m.C * y) / determinant, v = (-m.B * x + m.A * y) / determinant;
                    return (X: u * width, Y: (1 - v) * height);
                }).ToList();
                int left = Math.Max(0, (int)Math.Floor(corners.Min(c => c.X))), right = Math.Min(width, (int)Math.Ceiling(corners.Max(c => c.X)));
                int top = Math.Max(0, (int)Math.Floor(corners.Min(c => c.Y))), bottom = Math.Min(height, (int)Math.Ceiling(corners.Max(c => c.Y)));
                if (right <= left || bottom <= top) continue;
                var white = Enumerable.Repeat((byte)0xFF, (right - left) * bytesPerPixel).ToArray();
                for (int row = top; row < bottom; row++) Marshal.Copy(white, 0, buffer + row * stride + left * bytesPerPixel, white.Length);
            }
            if (!Native.FPDFImageObj_SetBitmap(IntPtr.Zero, 0, image, bitmap)) throw new InvalidOperationException("An image under a mask couldn't be changed.");
        }
        finally
        {
            Native.FPDFBitmap_Destroy(bitmap);
        }
    }

    /// <summary>Swaps everything on the page for one image of it, drawn without annotations, with the areas painted white.</summary>
    static void RedactAsImage(IntPtr document, IntPtr page, List<PdfRect> areas)
    {
        if (!Native.FPDFPage_GetCropBox(page, out float left, out float bottom, out float right, out float top))
            Native.FPDFPage_GetMediaBox(page, out left, out bottom, out right, out top);
        (left, right) = (Math.Min(left, right), Math.Max(left, right));
        (bottom, top) = (Math.Min(bottom, top), Math.Max(bottom, top));
        double scale = Math.Min(MaxImageScale, Math.Sqrt(MaxImagePixels / ((right - left) * (top - bottom))));
        int width = Math.Max(1, (int)((right - left) * scale)), height = Math.Max(1, (int)((top - bottom) * scale));

        var bitmap = Native.FPDFBitmap_Create(width, height, 0);
        if (bitmap == IntPtr.Zero) throw new OutOfMemoryException("Not enough memory to turn the page into an image.");
        try
        {
            Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
            // Turned back by the page's own rotation, so the image lies the way the page's content does.
            int rotation = Math.Max(0, Native.FPDFPage_GetRotation(page));
            Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, (4 - rotation) % 4, 0);
            foreach (var area in areas)
            {
                int x1 = (int)Math.Floor((area.Left - left) * scale), x2 = (int)Math.Ceiling((area.Right - left) * scale);
                int y1 = (int)Math.Floor((top - area.Top) * scale), y2 = (int)Math.Ceiling((top - area.Bottom) * scale);
                x1 = Math.Clamp(x1, 0, width); x2 = Math.Clamp(x2, 0, width); y1 = Math.Clamp(y1, 0, height); y2 = Math.Clamp(y2, 0, height);
                if (x2 > x1 && y2 > y1) Native.FPDFBitmap_FillRect(bitmap, x1, y1, x2 - x1, y2 - y1, 0xFFFFFFFF);
            }

            for (int i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
            {
                var pageObject = Native.FPDFPage_GetObject(page, i);
                Native.FPDFPage_RemoveObject(page, pageObject);
                RemoveReplacementText(pageObject);
                Native.FPDFPageObj_Destroy(pageObject);
            }
            var image = Native.FPDFPageObj_NewImageObj(document);
            if (!Native.FPDFImageObj_SetBitmap(IntPtr.Zero, 0, image, bitmap)) throw new InvalidOperationException("The page couldn't be turned into an image.");
            Native.FPDFImageObj_SetMatrix(image, right - left, 0, 0, top - bottom, left, bottom);
            Native.FPDFPage_InsertObject(page, image);
        }
        finally
        {
            Native.FPDFBitmap_Destroy(bitmap);
        }
    }

    static byte[] SaveCopy(IntPtr document)
    {
        using var output = new MemoryStream();
        Native.WriteBlock write = (_, data, size) =>
        {
            var block = new byte[size];
            Marshal.Copy(data, block, 0, (int)size);
            output.Write(block);
            return 1;
        };
        var fileWrite = new Native.FileWrite { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(write) };
        bool saved = Native.FPDF_SaveAsCopy(document, ref fileWrite, NoIncremental);
        GC.KeepAlive(write);
        if (!saved) throw new InvalidOperationException("The redacted PDF couldn't be written.");
        return output.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ImageMetadata
    {
        public uint Width, Height;
        public float HorizontalDpi, VerticalDpi;
        public uint BitsPerPixel;
        public int Colorspace, MarkedContentId;
    }

    static partial class Native
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate int WriteBlock(IntPtr self, IntPtr data, uint size);

        [StructLayout(LayoutKind.Sequential)]
        public struct FileWrite
        {
            public int Version;
            public IntPtr WriteBlock;
        }

        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDF_SaveAsCopy(IntPtr document, ref FileWrite fileWrite, uint flags);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPage_GenerateContent(IntPtr page);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPage_RemoveObject(IntPtr page, IntPtr pageObject);
        [DllImport(Pdfium)] public static extern void FPDFPage_InsertObject(IntPtr page, IntPtr pageObject);
        [DllImport(Pdfium)] public static extern void FPDFPageObj_Destroy(IntPtr pageObject);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_GetBounds(IntPtr pageObject, out float left, out float bottom, out float right, out float top);
        [DllImport(Pdfium)] public static extern int FPDFPageObj_CountMarks(IntPtr pageObject);
        [DllImport(Pdfium)] public static extern IntPtr FPDFPageObj_GetMark(IntPtr pageObject, CULong index);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObjMark_RemoveParam(IntPtr pageObject, IntPtr mark, [MarshalAs(UnmanagedType.LPStr)] string key);
        [DllImport(Pdfium)] public static extern IntPtr FPDFPageObj_GetClipPath(IntPtr pageObject);
        [DllImport(Pdfium)] public static extern int FPDFClipPath_CountPaths(IntPtr clipPath);
        [DllImport(Pdfium)] public static extern int FPDFClipPath_CountPathSegments(IntPtr clipPath, int pathIndex);
        [DllImport(Pdfium)] public static extern IntPtr FPDFClipPath_GetPathSegment(IntPtr clipPath, int pathIndex, int segmentIndex);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFImageObj_GetImageMetadata(IntPtr image, IntPtr page, out ImageMetadata metadata);
        [DllImport(Pdfium)] public static extern IntPtr FPDFImageObj_GetBitmap(IntPtr image);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFImageObj_SetBitmap(IntPtr pages, int count, IntPtr image, IntPtr bitmap);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFImageObj_SetMatrix(IntPtr image, double a, double b, double c, double d, double e, double f);
        [DllImport(Pdfium)] public static extern IntPtr FPDFPageObj_NewImageObj(IntPtr document);
        [DllImport(Pdfium)] public static extern int FPDFBitmap_GetWidth(IntPtr bitmap);
        [DllImport(Pdfium)] public static extern int FPDFBitmap_GetHeight(IntPtr bitmap);
        [DllImport(Pdfium)] public static extern int FPDFBitmap_GetFormat(IntPtr bitmap);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPage_GetCropBox(IntPtr page, out float left, out float bottom, out float right, out float top);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPage_GetMediaBox(IntPtr page, out float left, out float bottom, out float right, out float top);
        [DllImport(Pdfium)] public static extern int FPDFPage_GetRotation(IntPtr page);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_GetDrawMode(IntPtr path, out int fillMode, [MarshalAs(UnmanagedType.Bool)] out bool stroke);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_SetDrawMode(IntPtr path, int fillMode, [MarshalAs(UnmanagedType.Bool)] bool stroke);
        [DllImport(Pdfium)] public static extern IntPtr FPDFPageObj_CreateNewPath(float x, float y);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_MoveTo(IntPtr path, float x, float y);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_LineTo(IntPtr path, float x, float y);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPath_Close(IntPtr path);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_GetFillColor(IntPtr pageObject, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_GetStrokeColor(IntPtr pageObject, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_GetStrokeWidth(IntPtr pageObject, out float width);
        [DllImport(Pdfium)] public static extern int FPDFPageObj_GetLineCap(IntPtr pageObject);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_SetLineCap(IntPtr pageObject, int lineCap);
        [DllImport(Pdfium)] public static extern int FPDFPageObj_GetLineJoin(IntPtr pageObject);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_SetLineJoin(IntPtr pageObject, int lineJoin);
        [DllImport(Pdfium)] public static extern int FPDFPageObj_GetDashCount(IntPtr pageObject);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_GetDashArray(IntPtr pageObject, [Out] float[] dashes, UIntPtr count);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_GetDashPhase(IntPtr pageObject, out float phase);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFPageObj_SetDashArray(IntPtr pageObject, float[] dashes, UIntPtr count, float phase);
    }
}
