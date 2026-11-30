using System.Runtime.InteropServices;

namespace PurpleStreamPDF.Core;

public static partial class VectorExtractor
{
    const int FlattenAsShown = 0, FlattenFailed = 0; // FLAT_NORMALDISPLAY; FLATTEN_FAIL

    /// <summary>
    /// The PDF with the annotations on every page drawn into the page itself, as they show on screen, so they can no
    /// longer be moved, edited or hidden. Hidden annotations, and ones without a look of their own (links), stay as they are.
    /// </summary>
    internal static byte[] Flatten(byte[] pdfBytes) => WithDocument(pdfBytes, document =>
    {
        for (int pageIndex = 0, count = Native.FPDF_GetPageCount(document); pageIndex < count; pageIndex++)
            WithLoadedPage(document, pageIndex, page => Native.FPDFPage_Flatten(page, FlattenAsShown) != FlattenFailed
                ? true : throw new InvalidOperationException($"The markups on page {pageIndex + 1} couldn't be flattened."));
        return SaveCopy(document);
    });

    static partial class Native
    {
        [DllImport(Pdfium)] public static extern int FPDFPage_Flatten(IntPtr page, int flag);
    }
}
