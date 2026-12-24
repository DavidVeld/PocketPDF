using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// Asks for the paper the picked pages go on, and where it sits on the drawing: round it to start with (see
/// <see cref="PaperFit"/>), or dragged or typed. The preview shows the first page; the others get the same treatment.
/// </summary>
public partial class PaperSizeWindow : Window
{
    const double PointsPerMm = SheetGrid.PointsPerMm;

    /// <summary>The longest side of the picture a drawing is found in, in pixels: about half a mm each on an A0.</summary>
    const double LookSize = 2400;

    const double PreviewWidth = 500, PreviewMargin = 16, CatchDistance = 6; // screen units

    readonly PdfRenderer _pdf;
    readonly IReadOnlyList<PageGeometry> _pages;
    readonly IReadOnlyList<int> _picked;
    readonly PaperSize _custom;
    readonly Dictionary<int, SheetInk> _inkByPage = [];

    /// <summary>The top-left corner the user gave the paper, in view points, on every page; null: round each drawing.</summary>
    ViewPoint? _placed;
    ViewRect? _paper; // on the page in the preview; null while the typed size is no good
    bool _filling; // the boxes are being filled in here, not typed in
    double _scale; // of the preview, in screen units per point
    Vector _origin; // where the page's top-left corner is in the preview
    (Point Mouse, ViewPoint Paper)? _drag;
    bool _closed;

    int ShownPage => _picked[0];
    SheetInk ShownInk => _inkByPage[ShownPage];

    /// <summary>The new paper of each picked page, in its view space, once the user said Change.</summary>
    public Dictionary<int, ViewRect> Papers { get; } = [];

    /// <param name="pdf">Draws the pages with their markups as they are now.</param>
    /// <param name="picked">The pages to change; the first one shows in the preview.</param>
    public PaperSizeWindow(PdfRenderer pdf, IReadOnlyList<PageGeometry> pages, IReadOnlyList<int> picked)
    {
        (_pdf, _pages, _picked) = (pdf, pages, picked);
        Look(ShownPage);
        var page = pages[ShownPage];
        _custom = new PaperSize("Custom", Math.Round(page.ViewWidth / PointsPerMm, 1), Math.Round(page.ViewHeight / PointsPerMm, 1));

        _filling = true;
        InitializeComponent();
        // Drawn at the size it shows: a big picture made this small loses the drawing's thin lines.
        double shownAt = Math.Min((PreviewWidth - 2 * PreviewMargin) / page.ViewWidth, (Preview.Height - 2 * PreviewMargin) / page.ViewHeight) * VisualTreeHelper.GetDpi(this).DpiScaleX;
        var (pixels, width, height) = pdf.Render(ShownPage, shownAt);
        PageImage.Source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        PageText.Text = picked.Count == 1
            ? $"Page {ShownPage + 1} is now {Describe(page)}. New paper:"
            : $"{picked.Count} pages. The preview shows page {ShownPage + 1}, now {Describe(page)}. New paper:";
        SizeBox.ItemsSource = PaperSize.Presets.Append(_custom).ToList();
        SizeBox.SelectedItem = PaperFit.Suggest(ShownInk);
        AsDrawingButton.Visibility = picked.Count == 1 ? Visibility.Collapsed : Visibility.Visible;
        if (picked.Count > 1) AsDrawingButton.IsChecked = true;
        else PickOrientation();
        _filling = false;
        Preview.SizeChanged += (_, _) => { LayOutPreview(); ShowPaper(); };
        Update();
    }

    /// <summary>"1189 × 841 mm (A0)".</summary>
    static string Describe(PageGeometry page)
    {
        double width = page.ViewWidth / PointsPerMm, height = page.ViewHeight / PointsPerMm;
        var named = PaperSize.Presets.Select(size => size.Oriented(width > height)).FirstOrDefault(size => Math.Abs(size.WidthMm - width) < 2 && Math.Abs(size.HeightMm - height) < 2);
        return $"{width:0} × {height:0} mm{(named == null ? "" : $" ({named.Name})")}";
    }

    /// <summary>Finds the drawing on a page.</summary>
    void Look(int pageIndex)
    {
        var page = _pages[pageIndex];
        var picture = _pdf.Render(pageIndex, LookSize / Math.Max(page.ViewWidth, page.ViewHeight));
        _inkByPage[pageIndex] = new SheetInk(new PageBitmap(picture.BgraPixels, picture.Width, picture.Height), page);
    }

    // ---- The size -------------------------------------------------------------------------------

    bool IsCustom => ReferenceEquals(SizeBox.SelectedItem, _custom);

    static bool TryRead(TextBox box, out double mm) => double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out mm) && double.IsFinite(mm);

    static string Format(double mm) => Math.Round(mm, 1).ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>The size picked or typed; null if what is typed is no size.</summary>
    PaperSize? PickedSize =>
        !IsCustom ? (PaperSize)SizeBox.SelectedItem
        : TryRead(WidthBox, out double width) && TryRead(HeightBox, out double height) && BlankPdf.IsValidSide(width) && BlankPdf.IsValidSide(height)
            ? _custom with { WidthMm = width, HeightMm = height } : null;

    /// <summary>For one page, the way its drawing goes on the size picked.</summary>
    void PickOrientation()
    {
        bool landscape = PaperFit.IsLandscape(ShownInk, PickedSize ?? _custom);
        (LandscapeButton.IsChecked, PortraitButton.IsChecked) = (landscape, !landscape);
    }

    void OnSizePicked(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        _placed = null;
        _filling = true;
        if (AsDrawingButton.IsChecked != true && !IsCustom) PickOrientation();
        _filling = false;
        Update();
    }

    void OnOrientationPicked(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        _placed = null;
        Update();
    }

    void OnSizeTyped(object sender, TextChangedEventArgs e)
    {
        if (_filling) return;
        // Typed the other way round is the other direction, not a size to turn back.
        if (PickedSize is { } size && AsDrawingButton.IsChecked != true)
        {
            _filling = true;
            (LandscapeButton.IsChecked, PortraitButton.IsChecked) = (size.WidthMm > size.HeightMm, size.WidthMm <= size.HeightMm);
            _filling = false;
        }
        Update(keepSizeText: true);
    }

    // ---- The paper on the page --------------------------------------------------------------------

    /// <summary>The paper on a page, by its drawing and what the user picked.</summary>
    ViewRect PaperOn(SheetInk ink, PaperSize size)
    {
        var turned = size.Oriented(AsDrawingButton.IsChecked == true ? PaperFit.IsLandscape(ink, size) : LandscapeButton.IsChecked == true);
        var around = PaperFit.Around(ink, turned.WidthMm, turned.HeightMm);
        return _placed is { } at ? new ViewRect(at.X, at.Y, at.X + around.Width, at.Y + around.Height) : around;
    }

    /// <summary>Shows what is picked: the paper in the preview, the numbers, and whether something gets cut off.</summary>
    void Update(bool keepSizeText = false, bool keepPlaceText = false)
    {
        WidthBox.IsEnabled = HeightBox.IsEnabled = IsCustom;
        _paper = PickedSize is { } size ? PaperOn(ShownInk, size) : null;
        ChangeButton.IsEnabled = _paper != null;
        _filling = true;
        if (_paper is { } paper)
        {
            if (!keepSizeText) (WidthBox.Text, HeightBox.Text) = (Format(paper.Width / PointsPerMm), Format(paper.Height / PointsPerMm));
            if (!keepPlaceText) (LeftBox.Text, TopBox.Text) = (Format(paper.Left / PointsPerMm), Format(paper.Top / PointsPerMm));
        }
        _filling = false;
        AroundButton.IsEnabled = _placed != null;
        StatusText.Text = _paper is not { } shown ? $"Type the width and height in mm, each from {PaperSize.MinSideMm} to {PaperSize.MaxSideMm}."
            : PaperFit.Cuts(ShownInk, shown) ? $"⚠ Something drawn on page {ShownPage + 1} falls outside the new paper and won't show. Drag the paper or pick a bigger size to keep it."
            : "";
        if (_drag == null) LayOutPreview();
        ShowPaper();
    }

    void OnPlaceTyped(object sender, TextChangedEventArgs e)
    {
        if (_filling || !TryRead(LeftBox, out double left) || !TryRead(TopBox, out double top)) return;
        _placed = new ViewPoint(left * PointsPerMm, top * PointsPerMm);
        Update(keepSizeText: true, keepPlaceText: true);
    }

    void OnAroundDrawing(object sender, RoutedEventArgs e)
    {
        _placed = null;
        Update(keepSizeText: true);
    }

    // ---- The preview ------------------------------------------------------------------------------

    /// <summary>Fits the old sheet and the new paper in the preview. Not during a drag: the sheet would move under the mouse.</summary>
    void LayOutPreview()
    {
        if (Preview.ActualWidth <= 0) return; // not laid out yet
        var page = new ViewRect(0, 0, ShownInk.PageWidth, ShownInk.PageHeight);
        var all = _paper is { } paper ? ViewRect.Around([.. page.Corners(), .. paper.Corners()]) : page;
        _scale = Math.Min((Preview.ActualWidth - 2 * PreviewMargin) / all.Width, (Preview.ActualHeight - 2 * PreviewMargin) / all.Height);
        _origin = new Vector((Preview.ActualWidth - all.Width * _scale) / 2 - all.Left * _scale, (Preview.ActualHeight - all.Height * _scale) / 2 - all.Top * _scale);
    }

    void ShowPaper()
    {
        if (_scale <= 0) return;
        Rect OnScreen(ViewRect area) => new(area.Left * _scale + _origin.X, area.Top * _scale + _origin.Y, area.Width * _scale, area.Height * _scale);
        static void Put(FrameworkElement element, Rect at)
        {
            Canvas.SetLeft(element, at.X);
            Canvas.SetTop(element, at.Y);
            (element.Width, element.Height) = (at.Width, at.Height);
        }
        var page = OnScreen(new ViewRect(0, 0, ShownInk.PageWidth, ShownInk.PageHeight));
        Put(PageFill, page);
        Put(PageImage, page);
        PaperFill.Visibility = PaperEdge.Visibility = CutShade.Visibility = _paper == null ? Visibility.Collapsed : Visibility.Visible;
        if (_paper is not { } paper) return;
        var sheet = OnScreen(paper);
        Put(PaperFill, sheet);
        Put(PaperEdge, sheet);
        CutShade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(page), new RectangleGeometry(sheet));
    }

    void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_paper is not { } paper || !Preview.CaptureMouse()) return;
        _drag = (e.GetPosition(Preview), paper.TopLeft);
    }

    void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_drag is not { } drag || _paper is not { } paper) return;
        var moved = (e.GetPosition(Preview) - drag.Mouse) / _scale;
        bool free = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        double Catch(double at, double pageSide, double paperSide)
        {
            double nearest = new[] { 0, (pageSide - paperSide) / 2, pageSide - paperSide }.MinBy(place => Math.Abs(place - at));
            return !free && Math.Abs(nearest - at) * _scale <= CatchDistance ? nearest : at;
        }
        _placed = new ViewPoint(Catch(drag.Paper.X + moved.X, ShownInk.PageWidth, paper.Width), Catch(drag.Paper.Y + moved.Y, ShownInk.PageHeight, paper.Height));
        Update(keepSizeText: true);
    }

    void OnPreviewMouseUp(object sender, MouseButtonEventArgs e) => Preview.ReleaseMouseCapture(); // ends the drag

    void OnPreviewDragEnded(object sender, MouseEventArgs e)
    {
        if (_drag == null) return;
        _drag = null;
        LayOutPreview();
        ShowPaper();
    }

    // ---- Change -----------------------------------------------------------------------------------

    async void OnChange(object sender, RoutedEventArgs e)
    {
        if (PickedSize is not { } size) return;
        Choices.IsEnabled = ChangeButton.IsEnabled = false;
        try
        {
            foreach (int page in _picked.Where(page => !_inkByPage.ContainsKey(page)).ToList())
            {
                StatusText.Text = $"Looking at page {page + 1}… ({_inkByPage.Count + 1} of {_picked.Count})";
                await Task.Run(() => Look(page));
                if (_closed) return;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_closed) return;
            MessageBox.Show(this, $"Could not read the pages.\n\n{ex.Message}", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Choices.IsEnabled = true;
            Update(keepSizeText: true);
            return;
        }
        Papers.Clear();
        foreach (int page in _picked) Papers[page] = PaperOn(_inkByPage[page], size);
        // The page in the preview already shows its warning; the others can't be seen here.
        var cut = _picked.Where(page => page != ShownPage && PaperFit.Cuts(_inkByPage[page], Papers[page])).Order().ToList();
        if (cut.Count > 0 && MessageBox.Show(this,
                $"Something drawn on {(cut.Count == 1 ? "page" : "pages")} {MainWindow.CompactList(cut)} falls outside the new paper and won't show.\n\nChange the paper all the same?",
                Title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
        {
            Choices.IsEnabled = true;
            Update(keepSizeText: true);
            return;
        }
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }
}
