namespace PurpleStreamPDF.Core;

/// <summary>How much is drawn in each column and row of a page, to find where on its sheet the drawing sits.</summary>
public sealed class SheetInk
{
    /// <summary>Lighter than this in every colour (255 is white) counts as paper. High, so thin grey lines still count as drawing.</summary>
    const int PaperLevel = 250;

    /// <summary>The page's size as shown, in points.</summary>
    public double PageWidth { get; }
    public double PageHeight { get; }

    /// <summary>The smallest area that holds everything drawn, in view space; null for an empty page.</summary>
    public ViewRect? Bounds { get; }

    /// <summary>The size of a pixel of the picture looked at, in points: positions are no more exact than this.</summary>
    internal double PointsPerPixel { get; }
    internal int[] Columns { get; }
    internal int[] Rows { get; }

    /// <param name="picture">The whole page, drawn at any scale, with its markups.</param>
    public SheetInk(PageBitmap picture, PageGeometry page)
    {
        (PageWidth, PageHeight) = (page.ViewWidth, page.ViewHeight);
        (Columns, Rows) = (new int[picture.Width], new int[picture.Height]);
        PointsPerPixel = Math.Max(PageWidth / picture.Width, PageHeight / picture.Height);
        for (int y = 0, i = 0; y < picture.Height; y++)
            for (int x = 0; x < picture.Width; x++, i += 4)
            {
                // Pages are drawn see-through: the darkest colour as it looks on white paper.
                int darkest = Math.Min(picture.BgraPixels[i], Math.Min(picture.BgraPixels[i + 1], picture.BgraPixels[i + 2]));
                if (255 - (255 - darkest) * picture.BgraPixels[i + 3] / 255 >= PaperLevel) continue;
                Columns[x]++;
                Rows[y]++;
            }
        int left = Array.FindIndex(Columns, count => count > 0);
        if (left < 0) return;
        double across = PageWidth / picture.Width, down = PageHeight / picture.Height;
        Bounds = new ViewRect(left * across, Array.FindIndex(Rows, count => count > 0) * down,
            (Array.FindLastIndex(Columns, count => count > 0) + 1) * across, (Array.FindLastIndex(Rows, count => count > 0) + 1) * down);
    }
}

/// <summary>
/// Where a new sheet of paper goes on a page whose drawing keeps its size, such as an A1 drawing printed in the middle of an
/// A0 sheet. Papers are rectangles in the page's view space; <see cref="PageEditor.ChangePaper"/> makes one the page.
/// </summary>
public static class PaperFit
{
    const double PointsPerMm = 72 / 25.4;

    /// <summary>
    /// The paper this size around the drawing. Where the drawing doesn't fit, over the part with the most drawn in it. It stays
    /// on the old sheet where it is smaller, and is centred on it where it is bigger.
    /// </summary>
    public static ViewRect Around(SheetInk ink, double widthMm, double heightMm)
    {
        double width = widthMm * PointsPerMm, height = heightMm * PointsPerMm;
        double left = Place(ink.Columns, ink.PageWidth, width), top = Place(ink.Rows, ink.PageHeight, height);
        return new ViewRect(left, top, left + width, top + height);
    }

    static double Place(int[] ink, double page, double paper)
    {
        double centred = (page - paper) / 2;
        int first = Array.FindIndex(ink, count => count > 0), last = Array.FindLastIndex(ink, count => count > 0);
        if (paper >= page || first < 0) return centred;
        double pixel = page / ink.Length, start = first * pixel, end = (last + 1) * pixel;
        bool fits = end - start <= paper + Slack(pixel);
        double at = Math.Clamp(fits ? (start + end - paper) / 2 : MostInk(ink, (int)(paper / pixel)) * pixel, 0, page - paper);
        // Plots are centred or put in a corner: a hair off one of those is only the pixels the drawing was measured in.
        foreach (double exact in new[] { centred, 0, page - paper })
            if (Math.Abs(at - exact) <= PointsPerMm && (!fits || (exact <= start + Slack(pixel) && exact + paper >= end - Slack(pixel)))) return exact;
        return at;
    }

    /// <summary>Where <paramref name="length"/> pixels in a row hold the most ink; the middle of such places when there are several side by side.</summary>
    static double MostInk(int[] ink, int length)
    {
        long sum = ink.Take(length).Sum(count => (long)count), most = sum;
        int from = 0, to = 0;
        for (int start = 1; start + length <= ink.Length; start++)
        {
            sum += ink[start + length - 1] - ink[start - 1];
            if (sum > most) (most, from, to) = (sum, start, start);
            else if (sum == most && to == start - 1) to = start;
        }
        return (from + to) / 2.0;
    }

    /// <summary>True when something drawn on the page falls outside the paper, so it would no longer show.</summary>
    public static bool Cuts(SheetInk ink, ViewRect paper)
    {
        double slack = Slack(ink.PointsPerPixel);
        return ink.Bounds is { } drawn
            && (drawn.Left < paper.Left - slack || drawn.Top < paper.Top - slack || drawn.Right > paper.Right + slack || drawn.Bottom > paper.Bottom + slack);
    }

    /// <summary>A trim line right on the paper's edge is a line width and a pixel over it, which doesn't count.</summary>
    static double Slack(double pixel) => pixel + 1;

    /// <summary>
    /// Whether this size goes on the page landscape: the way the page is, unless the drawing only fits the other way
    /// (an A1 landscape drawing across the top of an A0 portrait sheet).
    /// </summary>
    public static bool IsLandscape(SheetInk ink, PaperSize size)
    {
        bool page = ink.PageWidth > ink.PageHeight;
        return Fits(ink, size.Oriented(page)) || !Fits(ink, size.Oriented(!page)) ? page : !page;
    }

    /// <summary>
    /// The size to offer first: the smallest A size the whole drawing fits on, if that is smaller than the page; otherwise the
    /// next A size down from the page's, or the smallest one for a page that small.
    /// </summary>
    public static PaperSize Suggest(SheetInk ink)
    {
        double pageArea = ink.PageWidth * ink.PageHeight / (PointsPerMm * PointsPerMm);
        var smaller = PaperSize.Presets.Where(size => size.WidthMm * size.HeightMm < pageArea * 0.98).ToList();
        return (ink.Bounds == null ? null : smaller.Find(size => Fits(ink, size) || Fits(ink, size.Oriented(landscape: true))))
            ?? smaller.LastOrDefault() ?? PaperSize.Presets[0];
    }

    static bool Fits(SheetInk ink, PaperSize size)
    {
        double slack = Slack(ink.PointsPerPixel);
        return ink.Bounds is not { } drawn || (drawn.Width <= size.WidthMm * PointsPerMm + slack && drawn.Height <= size.HeightMm * PointsPerMm + slack);
    }
}
