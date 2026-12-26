using System.Runtime.InteropServices;
using System.Text;

namespace PurpleStreamPDF.Core;

/// <summary>Reads a page's text with its font size, weight and colour, and its pictures, for <see cref="WordExport"/>.</summary>
public static partial class VectorExtractor
{
    const int ImageObjectType = 3;
    const int ItalicFlag = 1 << 6, ForceBoldFlag = 1 << 18; // PDF font descriptor flags
    const int BitmapGray = 1, BitmapBgr = 2, BitmapBgrx = 3, BitmapBgra = 4;

    /// <summary>A picture bigger than this many pixels is left out, so one huge scan can't eat all the memory.</summary>
    const long MaxPicturePixels = 50_000_000;

    /// <summary>Pictures smaller than this, in points on both sides, are left out: rules, bullets and specks.</summary>
    const double MinPictureSize = 12;

    /// <summary>
    /// The page's characters in PDFium's reading order, with their font, boxes in view points (top-left of the page as
    /// shown), and its pictures as PNG. PDFium's own spaces and line breaks are kept, with an empty box.
    /// </summary>
    internal static ReportPage ReadReportPage(byte[] pdfBytes, int pageIndex) => WithDocument(pdfBytes, document =>
    {
        var page = Native.FPDF_LoadPage(document, pageIndex);
        if (page == IntPtr.Zero) throw new InvalidDataException($"Page {pageIndex + 1} couldn't be read.");
        try
        {
            // PDFium maps to whole pixels: at 8x that is an eighth of a point.
            const int Scale = 8;
            double width = Native.FPDF_GetPageWidthF(page), height = Native.FPDF_GetPageHeightF(page);
            int pixelWidth = (int)(width * Scale), pixelHeight = (int)(height * Scale);
            ViewRect ToView(double left, double bottom, double right, double top)
            {
                Native.FPDF_PageToDevice(page, 0, 0, pixelWidth, pixelHeight, 0, left, top, out int x1, out int y1);
                Native.FPDF_PageToDevice(page, 0, 0, pixelWidth, pixelHeight, 0, right, bottom, out int x2, out int y2);
                return new ViewRect(Math.Min(x1, x2) / (double)Scale, Math.Min(y1, y2) / (double)Scale,
                    Math.Max(x1, x2) / (double)Scale, Math.Max(y1, y2) / (double)Scale);
            }
            ViewPoint ToViewPoint(double x, double y)
            {
                Native.FPDF_PageToDevice(page, 0, 0, pixelWidth, pixelHeight, 0, x, y, out int deviceX, out int deviceY);
                return new ViewPoint(deviceX / (double)Scale, deviceY / (double)Scale);
            }
            bool Shows(ViewRect box) => !IsOffPage(box, width, height); // what was cut off the paper stays out of the export too
            return new ReportPage(width, height, [.. ReadStyledCharacters(page, ToView).Where(character => Shows(character.Box))],
                [.. ReadPictures(document, page, ToView).Where(picture => Shows(picture.Box))], [.. ReadPaths(page, ToViewPoint).Where(path => Shows(path.Box))]);
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }
    });

    /// <summary>PDFium's text render mode for text filled and stroked.</summary>
    const int FillStrokeMode = 2;

    static List<StyledCharacter> ReadStyledCharacters(IntPtr page, Func<double, double, double, double, ViewRect> toView)
    {
        var characters = new List<StyledCharacter>();
        var textPage = Native.FPDFText_LoadPage(page);
        if (textPage == IntPtr.Zero) return characters;
        try
        {
            var fontNames = new Dictionary<string, string>(); // PDFium's name to a tidy one, read once per font
            var nameBuffer = new byte[256];
            for (int i = 0, count = Native.FPDFText_CountChars(textPage); i < count; i++)
            {
                char c = (char)Native.FPDFText_GetUnicode(textPage, i);
                if (Native.FPDFText_IsGenerated(textPage, i) == 1 || c is ' ' or '\r' or '\n')
                {
                    // Spaces and line breaks carry no font worth reading; the layout uses only their place in the order.
                    characters.Add(new StyledCharacter(c, default, 0, false, false, "", 0));
                    continue;
                }
                // The loose box spans the font's full height, so every character on a line gets the same top and bottom.
                if (!Native.FPDFText_GetLooseCharBox(textPage, i, out var loose)) continue;
                var box = toView(loose.Left, loose.Bottom, loose.Right, loose.Top);
                double size = Native.FPDFText_GetFontSize(textPage, i) * TextScale(textPage, i);
                if (size <= 0) size = box.Height;

                int length = (int)Native.FPDFText_GetFontInfo(textPage, i, nameBuffer, (uint)nameBuffer.Length, out int flags);
                string rawName = length > 1 ? Encoding.UTF8.GetString(nameBuffer, 0, Math.Min(length, nameBuffer.Length) - 1) : "";
                if (!fontNames.TryGetValue(rawName, out var fontName)) fontNames[rawName] = fontName = WordExport.FontFamily(rawName);
                int weight = Native.FPDFText_GetFontWeight(textPage, i);
                // Text both filled and outlined is a regular font made bold on the page.
                bool bold = weight >= 600 || (flags & ForceBoldFlag) != 0 || WordExport.NameSaysBold(rawName) || Native.FPDFText_GetTextRenderMode(textPage, i) == FillStrokeMode;
                bool italic = (flags & ItalicFlag) != 0 || rawName.Contains("Italic", StringComparison.OrdinalIgnoreCase)
                    || rawName.Contains("Oblique", StringComparison.OrdinalIgnoreCase);
                uint colour = Native.FPDFText_GetFillColor(textPage, i, out uint r, out uint g, out uint b, out _) ? (r << 16) | (g << 8) | b : 0;

                characters.Add(new StyledCharacter(c, box, Math.Round(size * 2) / 2, bold, italic, fontName, colour));
            }
            return characters;
        }
        finally
        {
            Native.FPDFText_ClosePage(textPage);
        }
    }

    /// <summary>
    /// How much the character's text matrix (with the page's transforms) scales its font size. PDFium gives the size set
    /// with Tf, but many writers set Tf to 1 and scale the text with its matrix instead, so a 11 pt letter reads as 1 pt.
    /// The height of the character's em, as it lands on the page, is the size it shows at.
    /// </summary>
    static double TextScale(IntPtr textPage, int index)
    {
        if (!Native.FPDFText_GetMatrix(textPage, index, out var m)) return 1;
        double scale = Math.Sqrt(m.C * (double)m.C + m.D * (double)m.D);
        return scale > 1e-6 && double.IsFinite(scale) ? scale : 1;
    }

    /// <summary>The pictures drawn on the page itself (not inside forms), as PNG at their own resolution.</summary>
    static List<ReportImage> ReadPictures(IntPtr document, IntPtr page, Func<double, double, double, double, ViewRect> toView)
    {
        var pictures = new List<ReportImage>();
        // Pictures inside forms too (a logo in a stamped title block, say), placed by the forms' matrices.
        void Visit(IntPtr pageObject, Matrix outer)
        {
            int type = Native.FPDFPageObj_GetType(pageObject);
            if (type == FormObject)
            {
                var matrix = Native.FPDFPageObj_GetMatrix(pageObject, out var own) ? own.Then(outer) : outer;
                for (int i = 0, count = Native.FPDFFormObj_CountObjects(pageObject); i < count; i++)
                    Visit(Native.FPDFFormObj_GetObject(pageObject, (uint)i), matrix);
                return;
            }
            if (type != ImageObjectType) return;
            if (!Native.FPDFPageObj_GetBounds(pageObject, out float left, out float bottom, out float right, out float top)) return;
            var corners = new[] { outer.Apply(left, bottom), outer.Apply(right, top), outer.Apply(left, top), outer.Apply(right, bottom) };
            var box = toView(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
            if (box.Width < MinPictureSize || box.Height < MinPictureSize) return;
            if (Native.FPDFImageObj_GetImageMetadata(pageObject, page, out var metadata) && metadata.Colorspace == 0) return; // a mask
            if ((long)metadata.Width * metadata.Height > MaxPicturePixels) return;

            // Rendered, so the picture comes out as it shows: decoded, masked, turned and flipped as on the page.
            var bitmap = Native.FPDFImageObj_GetRenderedBitmap(document, page, pageObject);
            if (bitmap == IntPtr.Zero) return;
            try
            {
                if (ToRgba(bitmap) is { } rgba) pictures.Add(new ReportImage(box, PngEncoder.Encode(rgba.Pixels, rgba.Width, rgba.Height), rgba.Width, rgba.Height));
            }
            finally
            {
                Native.FPDFBitmap_Destroy(bitmap);
            }
        }
        for (int i = 0, count = Native.FPDFPage_CountObjects(page); i < count; i++) Visit(Native.FPDFPage_GetObject(page, i), Matrix.Identity);
        return pictures;
    }

    /// <summary>Report pages with more line work than this are drawings: the rest of their paths are not read.</summary>
    const int MaxReportSegments = 200_000;

    /// <summary>
    /// Every path on the page, inside forms too, as straight segments in view points, for finding ruled tables and
    /// charts. White fills with no outline are left out: they are backgrounds, not drawing.
    /// </summary>
    static List<ReportPath> ReadPaths(IntPtr page, Func<double, double, ViewPoint> toView)
    {
        var paths = new List<ReportPath>();
        int total = 0;
        void Visit(IntPtr pageObject, Matrix outer)
        {
            if (total > MaxReportSegments) return;
            int type = Native.FPDFPageObj_GetType(pageObject);
            if (type == FormObject)
            {
                var matrix = Native.FPDFPageObj_GetMatrix(pageObject, out var own) ? own.Then(outer) : outer;
                for (int i = 0, count = Native.FPDFFormObj_CountObjects(pageObject); i < count; i++)
                    Visit(Native.FPDFFormObj_GetObject(pageObject, (uint)i), matrix);
                return;
            }
            if (type != PathObject) return;
            Native.FPDFPath_GetDrawMode(pageObject, out int fillMode, out bool stroke);
            bool filled = fillMode != 0;
            if (!filled && !stroke) return;
            uint? fillColour = null, strokeColour = null;
            if (filled && Native.FPDFPageObj_GetFillColor(pageObject, out uint r, out uint g, out uint b, out uint alpha))
            {
                if (!stroke && (alpha == 0 || (r >= 250 && g >= 250 && b >= 250))) return;
                fillColour = (r << 16) | (g << 8) | b;
            }
            if (stroke && Native.FPDFPageObj_GetStrokeColor(pageObject, out uint sr, out uint sg, out uint sb, out _)) strokeColour = (sr << 16) | (sg << 8) | sb;
            var segments = new List<LineSegment>();
            AddObject(pageObject, outer, segments, [], []);
            if (segments.Count == 0) return;
            var view = segments.Select(segment => new ViewSegment(toView(segment.A.X, segment.A.Y), toView(segment.B.X, segment.B.Y))).ToList();
            var box = ViewRect.Around(view.SelectMany(segment => new[] { segment.A, segment.B }));
            double strokeWidth = 1;
            if (stroke && Native.FPDFPageObj_GetStrokeWidth(pageObject, out float lineWidth))
            {
                // The width is in the path's own space: scale it as the path is scaled onto the page.
                var matrix = Native.FPDFPageObj_GetMatrix(pageObject, out var own) ? own.Then(outer) : outer;
                strokeWidth = Math.Max(lineWidth, 0) * Math.Sqrt(Math.Abs(matrix.A * (double)matrix.D - matrix.B * (double)matrix.C));
            }
            paths.Add(new ReportPath(box, view, filled, stroke, fillColour, strokeColour, strokeWidth));
            total += view.Count;
        }
        for (int i = 0, count = Native.FPDFPage_CountObjects(page); i < count; i++) Visit(Native.FPDFPage_GetObject(page, i), Matrix.Identity);
        return paths;
    }

    static (byte[] Pixels, int Width, int Height)? ToRgba(IntPtr bitmap)
    {
        int width = Native.FPDFBitmap_GetWidth(bitmap), height = Native.FPDFBitmap_GetHeight(bitmap);
        int stride = Native.FPDFBitmap_GetStride(bitmap), format = Native.FPDFBitmap_GetFormat(bitmap);
        if (width <= 0 || height <= 0 || (long)width * height > MaxPicturePixels) return null;
        int bytesPerPixel = format switch { BitmapGray => 1, BitmapBgr => 3, BitmapBgrx or BitmapBgra => 4, _ => 0 };
        if (bytesPerPixel == 0) return null;
        var row = new byte[stride];
        var rgba = new byte[width * height * 4];
        var buffer = Native.FPDFBitmap_GetBuffer(bitmap);
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(buffer + y * stride, row, 0, stride);
            for (int x = 0; x < width; x++)
            {
                int from = x * bytesPerPixel, to = (y * width + x) * 4;
                if (bytesPerPixel == 1)
                {
                    rgba[to] = rgba[to + 1] = rgba[to + 2] = row[from];
                    rgba[to + 3] = 255;
                    continue;
                }
                rgba[to] = row[from + 2];
                rgba[to + 1] = row[from + 1];
                rgba[to + 2] = row[from];
                rgba[to + 3] = format == BitmapBgra ? row[from + 3] : (byte)255;
            }
        }
        return (rgba, width, height);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FloatRect
    {
        public float Left, Top, Right, Bottom;
    }

    static partial class Native
    {
        [DllImport(Pdfium)] public static extern int FPDFText_IsGenerated(IntPtr textPage, int index);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFText_GetLooseCharBox(IntPtr textPage, int index, out FloatRect rect);
        [DllImport(Pdfium)] public static extern double FPDFText_GetFontSize(IntPtr textPage, int index);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFText_GetMatrix(IntPtr textPage, int index, out Matrix matrix);
        [DllImport(Pdfium)] public static extern uint FPDFText_GetFontInfo(IntPtr textPage, int index, [Out] byte[] buffer, uint bufferLength, out int flags);
        [DllImport(Pdfium)] public static extern int FPDFText_GetFontWeight(IntPtr textPage, int index);
        [DllImport(Pdfium)] public static extern int FPDFText_GetTextRenderMode(IntPtr textPage, int index);
        [DllImport(Pdfium)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool FPDFText_GetFillColor(IntPtr textPage, int index, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Pdfium)] public static extern IntPtr FPDFImageObj_GetRenderedBitmap(IntPtr document, IntPtr page, IntPtr image);
    }
}
