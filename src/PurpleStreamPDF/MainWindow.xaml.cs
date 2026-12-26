using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

public partial class MainWindow : Window
{
    const double DipPerPoint = 96.0 / 72;
    // The whole page is drawn at most this many pixels (~160 MB), so A0/A1 go soft past ~250% zoom: the part in view is then drawn sharp over it (SharpPatch).
    const double MaxPixels = 40_000_000;

    DocumentTab? _doc; // the document in view, otherwise null (the start screen)
    List<Point>? _alignPoints; // points clicked so far while aligning (two on the old revision, then two on the new), otherwise null
    int _renderVersion;
    /// <summary>The whole page is in view, as <see cref="FitPage"/> left it: it stays so when the window or the page changes size, until the user zooms.</summary>
    bool _isFitted = true;
    Point? _panPreviousPosition;
    /// <summary>A size typed in the status bar and the mouse moving on the sheet: a second of that takes the size, as Enter does.</summary>
    readonly DispatcherTimer _acceptTypedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _rerenderTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    // Once scrolling or zooming stops, the part in view is drawn sharp (see RenderSharpPatch).
    readonly DispatcherTimer _sharpenTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    int _sharpVersion;
    CancellationTokenSource _sharpCancel = new();
    CancellationTokenSource _renderCancel = new(); // stops the page render under way once another is asked for
    /// <summary>All a page image depends on: the same again needs no drawing.</summary>
    sealed record PageView(PdfRenderer Pdf, int PageIndex, double Scale, bool Hairlines, PdfRenderer? ComparePdf, PageAlignment Alignment, bool ShowOld, bool ShowNew);
    PageView? _shownView, _viewBeingDrawn; // what PageImage shows, and what is being drawn for it
    (DocumentTab Doc, int PageIndex)? _slowPage; // the last page drawn, if that took long enough to notice
    static readonly TimeSpan SlowRender = TimeSpan.FromMilliseconds(500);
    (PdfRenderer Pdf, int PageIndex, bool Hairlines)? _sharpPatchOf; // what the sharp patch shows
    readonly AppSettings _settings = AppSettings.Load();
    // One page render at a time, so zooming in steps doesn't queue full-page renders that are out of date before they start.
    readonly SemaphoreSlim _renderGate = new(1);
    readonly SemaphoreSlim _thumbnailGate = new(1); // one thumbnail at a time, so they never hold up the page render for long
    bool _documentSelected; // Ctrl+A twice: every markup on every page, for Delete and Copy
    List<(PageGeometry Page, int PageIndex, Markup Markup)> _clipboard = []; // copies, with the page they came from

    /// <param name="filesToOpen">Files from the command line, each opened in a tab once the window is up.</param>
    public MainWindow(IReadOnlyList<string> filesToOpen)
    {
        InitializeComponent();
        TextLayout.Fonts = new SystemFontSource();
        FontPicker.ItemsSource = Fonts.SystemFontFamilies.Select(family => family.Source).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        FontPicker.SelectedItem = TextLayout.ScreenFontFamily;
        foreach (var item in ColorPicker.Items.OfType<ComboBoxItem>().Concat(FillPicker.Items.OfType<ComboBoxItem>()).Where(item => item.Tag is string tag && tag.StartsWith('#')))
            item.Content = ColorSwatch((string)item.Tag, (string)item.Content);
        _standardFills = [.. FillColorItems];
        if (_settings.ShowCompanyFills) ShowFillSet(company: true);
        foreach (var (pattern, (name, _)) in CadGeometry.AnsiHatches)
            HatchPicker.Items.Insert(HatchPicker.Items.IndexOf(HatchSetItem), new ComboBoxItem { Tag = pattern.ToString(), Content = HatchSwatch(pattern, name), Visibility = Visibility.Collapsed });
        ShowHatchSet(_settings.ShowAnsiHatches);
        RestoreWindowSettings();
        SetUpCursorSizeBox(); // experimental: the CAD size next to the cursor
        ShowRecentFiles();
        UpdateTitle(); // with the version
        UpdateAssistantConnection();
        _rerenderTimer.Tick += (_, _) => { _rerenderTimer.Stop(); RenderPage(); };
        _sharpenTimer.Tick += (_, _) => { _sharpenTimer.Stop(); _ = RenderSharpPatch(); };
        Scroller.ScrollChanged += (_, _) =>
        {
            _sharpenTimer.Stop();
            _sharpenTimer.Start();
            ShowViewArea();
            PlaceRulers();
        }; // also on zoom and window resize
        Scroller.SizeChanged += (_, _) => { if (_isFitted) FitPage(); };
        SetUpGrid();
        MarkupLayer.MarkupsChanged += () =>
        {
            _doc?.History.Commit(CurrentPageIndex);
            UpdateUndoState();
            HideChangedFileMarkups();
            ShowSheetControls(); // a clip turns Show all on
        };
        MarkupLayer.PropertiesRequested += ShowMarkupProperties;
        MarkupLayer.SaveToPaletteRequested += SaveToPalette;
        MarkupLayer.SelectionChanged += () =>
        {
            if (_documentSelected) NoticeStatus.Text = "";
            _documentSelected = false;
            ShowSelectedMarkupStyle();
            UpdateFontPicker();
            ShowSheetControls();
            LoadLineWork(); // a selected markup's drag snaps to the drawing
            ToFrontButton.IsEnabled = UpButton.IsEnabled = DownButton.IsEnabled = ToBackButton.IsEnabled = MarkupLayer.Selection.Count > 0;
            AlignToLeftButton.IsEnabled = AlignToCentreButton.IsEnabled = AlignToRightButton.IsEnabled = AlignToTopButton.IsEnabled
                = AlignToMiddleButton.IsEnabled = AlignToBottomButton.IsEnabled = MarkupLayer.Selection.Count > 1;
            SpreadAcrossButton.IsEnabled = SpreadDownButton.IsEnabled = MarkupLayer.Selection.Count > 2;
            AlignWidthsButton.IsEnabled = MarkupLayer.Selection.Count(markup => markup is TextMarkup or CloudMarkup { TextPosition: not null }) > 1;
            RemoveLeaderButton.IsEnabled = MarkupLayer.Selection.Any(markup => markup is TextMarkup or CloudMarkup { TextPosition: not null }); // a leader may be dragged out while selected
            MatchPropertiesButton.IsEnabled = MarkupLayer.Selection is [var only] && StyleMatch.CanMatch(only);
        };
        LoadShortcuts();
        _keyPause.Tick += OnShortcutPause;
        Activated += (_, _) => ReloadShortcutsIfChanged(); // the file may have been edited by hand
        Deactivated += (_, _) => HideShortcutOverlay();
        PreviewMouseDown += (_, _) => HideShortcutOverlay();
        MarkupLayer.TransformPrompt += prompt => MeasureStatus.Text = prompt;
        MarkupLayer.TransformEnded += note =>
        {
            ShowCadInput(MarkupLayer.Tool); // the status bar as the tool has it
            if (note != null) MeasureStatus.Text = note;
        };
        MarkupLayer.MeasureReadout += text => MeasureStatus.Text = text;
        MarkupLayer.CadSizeChanged += ShowCadSize;
        // A click on the sheet leaves the size boxes; a length typed there is used by that click (see TypedFirstMm).
        // Focus the window rather than Keyboard.ClearFocus(): with nothing focused, keys (Delete, tool letters) reach no handler.
        MarkupLayer.PreviewMouseDown += (_, _) =>
        {
            // Out of a box in the tool bar (line weight, text size…) too, so Esc and the tool letters work on the sheet again; not out of the sheet's own text editor.
            if (Keyboard.FocusedElement is TextBox box && !CadInputBar.IsKeyboardFocusWithin && !MarkupLayer.IsAncestorOf(box)) Focus();
            if (!CadInputBar.IsKeyboardFocusWithin || MarkupLayer.IsPickingLength) return; // picking a length: the clicks are its points
            if (_sizingSymbol != null) ApplySymbolSize(); // a size typed, Enter not pressed: the click places it at that size
            Focus();
            _offsetBeforeTyping = null; // a click uses the distance typed: it stays
        };
        // A size typed, then the mouse moved on the sheet for a second: as good as Enter.
        MarkupLayer.PreviewMouseMove += (_, _) =>
        {
            if (CadInputBar.IsKeyboardFocusWithin && !MarkupLayer.IsPickingLength && Keyboard.FocusedElement is TextBox { Tag: null } && !_acceptTypedTimer.IsEnabled)
                _acceptTypedTimer.Start();
        };
        _acceptTypedTimer.Tick += (_, _) =>
        {
            _acceptTypedTimer.Stop();
            if (CadInputBar.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox box && box.Tag == null) AcceptCadInput(box, Key.Enter, byMouse: true);
        };
        MarkupLayer.PlacingEnded += () =>
        {
            if (_sizingSymbol == null) return;
            _sizingSymbol = null;
            ShowCadInput(MarkupLayer.Tool); // the status bar as the tool has it
        };
        Loaded += (_, _) =>
        {
            foreach (var filePath in filesToOpen) OpenFile(filePath);
        };
    }

    int CurrentPageIndex => PageList.SelectedIndex;

    bool IsViewOnly => _doc?.IsViewOnly == true;

    /// <summary>The open documents, in tab order.</summary>
    IEnumerable<DocumentTab> Documents => TabStrip.Items.Cast<TabItem>().Select(tab => (DocumentTab)tab.Tag);

    /// <summary>The app's version, 0.x.y: the csproj makes it from the number of commits (see SetVersionFromGit there).</summary>
    static readonly string AppVersion = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";

    /// <summary>The window's title and the document's tab, after it was changed, saved or renamed.</summary>
    void UpdateTitle()
    {
        Title = _doc == null ? $"PurpleStreamPDF {AppVersion}" : $"{_doc.Title}{(IsViewOnly ? " (view only)" : "")} – PurpleStreamPDF {AppVersion}";
        if (_doc == null) return;
        ((TextBlock)((StackPanel)_doc.Tab.Header).Children[0]).Text = _doc.Title;
        _doc.Tab.ToolTip = _doc.FilePath;
    }

    /// <summary>Help ▸ What's new: the latest few versions' notes, from WhatsNew.md next to the program.</summary>
    void OnWhatsNew(object sender, RoutedEventArgs e)
    {
        var sections = WhatsNew.Latest(WhatsNew.Read(AppContext.BaseDirectory), Version.TryParse(AppVersion, out var version) ? version : null, 3);
        if (sections.Count == 0) MessageBox.Show(this, "This copy has no notes on what's new.", "What's new");
        else WhatsNewWindow.Show(this, sections, $"PurpleStreamPDF {AppVersion}");
    }

    void OnAbout(object sender, RoutedEventArgs e)
    {
        var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, Padding = new Thickness(18, 4, 18, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var dialog = new Window
        {
            Title = "About PurpleStreamPDF", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20), Width = 320,
                Children =
                {
                    new Image { Source = new BitmapImage(new Uri("pack://application:,,,/icon.png")), Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) },
                    new TextBlock { Text = "PurpleStreamPDF", FontSize = 20, FontWeight = FontWeights.SemiBold },
                    new TextBlock { Text = $"Version {AppVersion}", Margin = new Thickness(0, 2, 0, 10) },
                    new TextBlock { Text = "A PDF viewer for engineering drawings: markups, measuring to scale, CAD tools, revision compare and combining PDFs.", TextWrapping = TextWrapping.Wrap },
                    ok,
                },
            },
        };
        dialog.ShowDialog();
    }

    // ---- Open and save ------------------------------------------------------------------------

    /// <summary>Opens the file in a new tab; a file already open goes to its tab instead (with its unsaved markups).</summary>
    void OpenFile(string filePath)
    {
        string fullPath = Path.GetFullPath(filePath);
        if (Documents.FirstOrDefault(doc => !doc.IsOnlyInMemory && string.Equals(Path.GetFullPath(doc.FilePath), fullPath, StringComparison.OrdinalIgnoreCase)) is { } open)
        {
            TabStrip.SelectedItem = open.Tab;
            return;
        }
        LoadedPdf loaded;
        PdfRenderer renderer;
        DateTime fileTime;
        try
        {
            fileTime = File.GetLastWriteTimeUtc(filePath); // before reading: a change while reading then counts as a change
            loaded = MarkupFile.Load(filePath);
            renderer = new PdfRenderer(MarkupFile.RenderBytes(loaded, new HashSet<string>())); // the file itself, unless it has layers off
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {Path.GetFileName(filePath)}.\n\n{ex.Message}", "PurpleStreamPDF",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        AddDocument(new DocumentTab(loaded, renderer, filePath, isOnlyInMemory: false) { FileTime = fileTime });
        if (loaded.IsSigned) NoticeStatus.Text = "This file is digitally signed: saving changes into it makes the signature invalid";
        _settings.AddRecentFile(fullPath);
        ShowRecentFiles();
    }

    /// <summary>A file another PurpleStreamPDF process was started for (Explorer opens each selected file in its own): a tab here.</summary>
    public void OpenHandedOverFile(string filePath)
    {
        OpenFile(filePath);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // ---- Tabs ---------------------------------------------------------------------------------

    /// <summary>Gives the document a tab, with a close button, and shows it.</summary>
    void AddDocument(DocumentTab doc)
    {
        var close = new Button
        {
            Content = new TextBlock { Style = (Style)FindResource("ToolIcon"), Text = "\uE711", FontSize = 10 },
            Padding = new Thickness(4), Margin = new Thickness(8, 0, -6, 0), MinWidth = 0, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "Close (Ctrl+W)",
        };
        close.Click += (_, _) => CloseDocument(doc);
        var explore = new MenuItem { Header = "Explore Document Folder", Icon = new TextBlock { Style = (Style)FindResource("MenuIcon"), Text = "" } };
        // The tab's document, read when clicked: an overlay or a page change puts another document in the tab, and Save As moves it.
        string FilePath() => ((DocumentTab)doc.Tab.Tag).FilePath;
        explore.Click += (_, _) => Process.Start("explorer.exe", $"/select,\"{FilePath()}\""); // the folder, with the file picked
        var copyPath = new MenuItem { Header = "Copy Path", Icon = new TextBlock { Style = (Style)FindResource("MenuIcon"), Text = "" } };
        copyPath.Click += (_, _) => Clipboard.SetText(FilePath());
        doc.Tab = new TabItem
        {
            Tag = doc, Header = new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { VerticalAlignment = VerticalAlignment.Center }, close } },
            ContextMenu = new ContextMenu { Items = { explore, copyPath } },
        };
        TabStrip.Items.Add(doc.Tab);
        TabStrip.SelectedItem = doc.Tab; // OnTabSelected shows it
    }

    void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == TabStrip) ShowDocument((TabStrip.SelectedItem as TabItem)?.Tag as DocumentTab);
    }

    void OnCloseDocument(object sender, RoutedEventArgs e)
    {
        if (_doc != null) CloseDocument(_doc);
    }

    /// <summary>Closes the document's tab, after asking to save unsaved work. False if the user cancelled.</summary>
    bool CloseDocument(DocumentTab doc)
    {
        TabStrip.SelectedItem = doc.Tab; // the question is about the document in view
        if (!ConfirmDiscardChanges()) return false;
        int index = TabStrip.Items.IndexOf(doc.Tab);
        TabStrip.Items.Remove(doc.Tab);
        if (TabStrip.Items.Count == 0) ShowDocument(null);
        else TabStrip.SelectedIndex = Math.Min(index, TabStrip.Items.Count - 1);
        return true;
    }

    /// <summary>
    /// Shows a document in the window, or the start screen for null. The window has one page view for all tabs: the
    /// document shown before keeps its page, zoom, scroll position and compare view, for when its tab comes back.
    /// </summary>
    void ShowDocument(DocumentTab? doc)
    {
        if (doc == _doc) return;
        if (_doc != null)
        {
            MarkupLayer.FinishTextEditing(); // onto the document it was typed on
            EndAlign();
            (_doc.PageIndex, _doc.Zoom, _doc.ScrollX, _doc.ScrollY, _doc.CompareView) =
                (CurrentPageIndex, _isFitted ? null : Zoom.ScaleX, Scroller.HorizontalOffset, Scroller.VerticalOffset, CompareView.SelectedIndex);
        }
        _doc = doc;
        _documentSelected = false;
        PageList.ItemsSource = doc?.Thumbnails; // first: the current page index is this list's
        ClearPageImage();
        MeasureStatus.Text = NoticeStatus.Text = "";
        StartPanel.Visibility = doc == null ? Visibility.Visible : Visibility.Collapsed;
        StatusBar.Visibility = TabStrip.Visibility = doc == null ? Visibility.Collapsed : Visibility.Visible;
        SaveMenuItem.IsEnabled = SaveAsMenuItem.IsEnabled = doc != null && !IsViewOnly;
        PrintMenuItem.IsEnabled = CloseMenuItem.IsEnabled = doc != null;
        MarkupLayer.ToolTip = doc?.Loaded.ViewOnlyReason is { } reason ? $"Markups are off for this file: it couldn't be read for editing ({reason})" : null;
        CompareControls.Visibility = doc?.ComparePdf != null ? Visibility.Visible : Visibility.Collapsed;
        CompareLegend.Text = doc?.CompareLegendText ?? "";
        UpdateUndoState();
        UpdateEditingState();
        UpdateMarkupLayerVisibility();
        UpdatePagePanel();
        ShowLayers();
        if (doc == null) return;
        HideCadInPageImage();
        CompareView.SelectedIndex = doc.CompareView;
        // The zoom before the page: drawn at the last document's zoom first, a close-up of part of the sheet showed on the empty page.
        if (doc.Zoom is { } zoom) SetZoom(zoom);
        else _isFitted = true;
        PageList.SelectedIndex = doc.PageIndex; // shows the page, fitted to the window if it is to be
        if (_isFitted) return;
        Scroller.UpdateLayout();
        Scroller.ScrollToHorizontalOffset(doc.ScrollX);
        Scroller.ScrollToVerticalOffset(doc.ScrollY);
    }

    /// <summary>Ctrl+Tab and Ctrl+Shift+Tab: the next or previous tab, round and round.</summary>
    void StepTab(int step)
    {
        if (TabStrip.Items.Count > 1)
            TabStrip.SelectedIndex = (TabStrip.SelectedIndex + step + TabStrip.Items.Count) % TabStrip.Items.Count;
    }

    void OnOpen(object sender, RoutedEventArgs e) => ShowOpenDialog();

    void OnNew(object sender, RoutedEventArgs e) => ShowNewDialog();

    /// <summary>Asks for a sheet size and opens a blank one-page document; it's only in memory until saved.</summary>
    void ShowNewDialog()
    {
        if (AskForSheetSize("New sheet", "A blank sheet to draw on:") is not { } size) return;
        var bytes = BlankPdf.Create(size.WidthMm, size.HeightMm);
        string folder = _settings.LastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        AddDocument(new DocumentTab(MarkupFile.Load(bytes), new PdfRenderer(bytes), Path.Combine(folder, $"New {size.Name}.pdf"), isOnlyInMemory: true));
    }

    /// <summary>A sheet size from A4 to A0 or typed, portrait or landscape; null if cancelled. The name is the preset's, or "sheet".</summary>
    (double WidthMm, double HeightMm, string Name)? AskForSheetSize(string title, string prompt)
    {
        var custom = new PaperSize("Custom", 420, 297);
        var sizes = new ComboBox { ItemsSource = PaperSize.Presets.Append(custom).ToList(), SelectedIndex = 1, Width = 110 };
        var width = new TextBox { Width = 70, Margin = new Thickness(12, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Right };
        var height = new TextBox { Width = 70, HorizontalContentAlignment = HorizontalAlignment.Right };
        var portrait = new RadioButton { Content = "Portrait", Margin = new Thickness(0, 12, 16, 0) };
        var landscape = new RadioButton { Content = "Landscape", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
        bool IsLandscape() => landscape.IsChecked == true;
        bool IsCustom() => ReferenceEquals(sizes.SelectedItem, custom);
        bool TryReadSize(out double widthMm, out double heightMm) =>
            double.TryParse(width.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out widthMm) & double.TryParse(height.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out heightMm);
        // A preset shows its size, turned to the orientation; a custom size is typed, and turned too when the orientation changes.
        void ShowSize()
        {
            var size = IsCustom() && TryReadSize(out double w, out double h) ? custom with { WidthMm = w, HeightMm = h } : (PaperSize)sizes.SelectedItem;
            var oriented = size.Oriented(IsLandscape());
            (width.Text, height.Text) = (FormatMm(oriented.WidthMm), FormatMm(oriented.HeightMm));
            width.IsEnabled = height.IsEnabled = IsCustom();
        }
        sizes.SelectionChanged += (_, _) => ShowSize();
        portrait.Checked += (_, _) => ShowSize();
        landscape.Checked += (_, _) => ShowSize();
        ShowSize();
        var ok = new Button { Content = "Create", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), Style = TryFindResource("AccentButtonStyle") as Style };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 4, 12, 4) };
        TextBlock Label(string text) => new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var dialog = new Window
        {
            Title = title, Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) },
                    new StackPanel { Orientation = Orientation.Horizontal, Children = { sizes, width, Label("×"), height, Label("mm") } },
                    new StackPanel { Orientation = Orientation.Horizontal, Children = { portrait, landscape } },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) =>
        {
            if (TryReadSize(out double w, out double h) && BlankPdf.IsValidSide(w) && BlankPdf.IsValidSide(h)) dialog.DialogResult = true;
            else MessageBox.Show(dialog, $"Type the width and height in mm, each from {PaperSize.MinSideMm} to {PaperSize.MaxSideMm}.", title);
        };
        if (dialog.ShowDialog() != true || !TryReadSize(out double widthMm, out double heightMm)) return null;
        return (widthMm, heightMm, IsCustom() ? "sheet" : ((PaperSize)sizes.SelectedItem).Name);
    }

    void ShowOpenDialog()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "PDF files (*.pdf)|*.pdf",
            InitialDirectory = _doc != null ? Path.GetDirectoryName(_doc.FilePath) : _settings.LastFolder,
        };
        if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
    }

    void OnRecentFile(object sender, RoutedEventArgs e)
    {
        var filePath = (string)((FrameworkElement)sender).Tag;
        if (File.Exists(filePath))
        {
            OpenFile(filePath);
            return;
        }
        MessageBox.Show(this, $"{Path.GetFileName(filePath)} isn't there any more. It was moved, renamed or deleted.\n\n{filePath}", "PurpleStreamPDF");
        _settings.RecentFiles.Remove(filePath);
        ShowRecentFiles();
    }

    void ShowRecentFiles()
    {
        RecentList.ItemsSource = _settings.RecentFiles.ToList();
        RecentHeading.Visibility = _settings.RecentFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentMenu.Items.Clear();
        foreach (var filePath in _settings.RecentFiles)
        {
            // A TextBlock header, so an underscore in the name shows instead of making an access key.
            var item = new MenuItem { Header = new TextBlock { Text = Path.GetFileName(filePath) }, Tag = filePath, ToolTip = filePath };
            item.Click += OnRecentFile;
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = RecentMenu.Items.Count > 0;
    }

    // ---- Window settings ----------------------------------------------------------------------

    void RestoreWindowSettings()
    {
        PagesToggle.IsChecked = _settings.PagesPanelOpen;
        SnapToggle.IsChecked = MarkupLayer.SnapEnabled = _settings.Snap;
        ReadSnapKinds();
        GridMenuItem.IsChecked = _settings.ShowGrid;
        ApplyGridStyle();
        LineWeightsMenuItem.IsChecked = _settings.LineWeights;
        MarkupLayer.CadHairlines = !_settings.LineWeights;
        SharpZoomMenuItem.IsChecked = _settings.SharpZoom;
        MarkupLayer.DimensionStyle = _settings.Dimension; // the same object: Settings changes it in place
        DarkModeMenuItem.IsChecked = _settings.DarkMode ?? App.WindowsUsesDarkMode();
        SelectByTag(ShapePicker, tag => tag == _settings.AreaShape);
        SelectByTag(LineStylePicker, tag => tag == _settings.AreaOutline);
        SelectByTag(HatchPicker, tag => tag == _settings.HatchPattern);
        (CadChainBox.IsChecked, CadChainFillBox.IsChecked) = (_settings.CadChain, _settings.CadChainFill);
        (MarkupLayer.CadChain, MarkupLayer.CadChainFill) = (_settings.CadChain, _settings.CadChainFill);
        ShowTemplateButtons();
        UpdateToolPalette();
        ShowSymbols();
        UpdatePagePanel();
        if (_settings is { Left: { } left, Top: { } top, Width: { } width, Height: { } height } && width > 200 && height > 150)
        {
            // Only if it's still on a screen: a monitor may have been unplugged since.
            var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screens.IntersectsWith(new Rect(left, top, width, height)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                (Left, Top, Width, Height) = (left, top, width, height);
            }
        }
        if (_settings.Maximized) WindowState = WindowState.Maximized;
    }

    protected override void OnClosed(EventArgs e)
    {
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.PagesPanelOpen = PagesToggle.IsChecked == true;
        _settings.Snap = SnapToggle.IsChecked == true;
        _settings.ShowGrid = GridMenuItem.IsChecked;
        _settings.LineWeights = LineWeightsMenuItem.IsChecked;
        _settings.SharpZoom = SharpZoomMenuItem.IsChecked;
        _settings.AreaShape = (string)((FrameworkElement)ShapePicker.SelectedItem).Tag;
        _settings.AreaOutline = (string)((FrameworkElement)LineStylePicker.SelectedItem).Tag;
        _settings.HatchPattern = (string)((FrameworkElement)HatchPicker.SelectedItem).Tag;
        RememberToolStyle();
        _settings.Save();
        base.OnClosed(e);
    }

    void OnTogglePages(object sender, RoutedEventArgs e) => UpdatePagePanel();

    void OnDarkModeToggled(object sender, RoutedEventArgs e)
    {
        _settings.DarkMode = DarkModeMenuItem.IsChecked; // from now on the switch decides, not Windows
        App.SetDarkMode(DarkModeMenuItem.IsChecked);
    }

    void OnSnapToggled(object sender, RoutedEventArgs e) => MarkupLayer.SnapEnabled = SnapToggle.IsChecked == true;

    /// <summary>A menu of what points snap to, each ticked on or off; it stays open so several can be changed.</summary>
    void OnSnapSettings(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SnapSettingsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var (kind, header) in new[]
        {
            (SnapKind.Endpoint, "_End points"), (SnapKind.Intersection, "_Intersections"), (SnapKind.Center, "_Centres of circles"),
            (SnapKind.Quadrant, "_Quadrants of circles and arcs"),
            (SnapKind.Midpoint, "_Midpoints"), (SnapKind.Perpendicular, "_Perpendicular (square off the last point)"), (SnapKind.Nearest, "_Nearest point on a line"),
            (SnapKind.Grid, "Snap to _grid and guide lines (with View ▸ Grid and rulers on)"),
        })
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = MarkupLayer.SnapKinds.Contains(kind), StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                var kinds = MarkupLayer.SnapKinds.ToHashSet();
                if (item.IsChecked) kinds.Add(kind); else kinds.Remove(kind);
                MarkupLayer.SnapKinds = kinds;
                _settings.SnapsOff = [.. Enum.GetValues<SnapKind>().Except(kinds).Select(off => off.ToString())];
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    void OnHelpMenuOpened(object sender, RoutedEventArgs e) =>
        ExplorerMenuItem.Header = ExplorerMenu.InstalledCommand() != null
            ? "Remove “Combine PDFs” from the Explorer menu" : "Add “Combine PDFs” to the Explorer menu";

    void OnExplorerMenuItem(object sender, RoutedEventArgs e) => ToggleExplorerMenu(ExplorerMenu.InstalledCommand() != null);

    void ToggleExplorerMenu(bool isInstalled)
    {
        try
        {
            if (isInstalled)
            {
                ExplorerMenu.Uninstall();
                MessageBox.Show(this, "“Combine PDFs” is no longer in the Explorer menu.", "PurpleStreamPDF");
                return;
            }
            ExplorerMenu.Install(Environment.ProcessPath!);
            MessageBox.Show(this, "Select PDFs in Explorer, right-click, and choose “Combine PDFs”. "
                + "On Windows 11 it's under “Show more options” (or Shift+right-click).\n\n"
                + $"It starts this copy of PurpleStreamPDF:\n{Environment.ProcessPath}\nIf you move PurpleStreamPDF, add it again from here.", "PurpleStreamPDF");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            MessageBox.Show(this, $"Couldn't change the Explorer menu.\n\n{ex.Message}", "PurpleStreamPDF");
        }
    }

    void UpdatePagePanel() =>
        PagePanel.Visibility = PagesToggle.IsChecked == true && _doc != null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Renders a page's thumbnail when its list item first comes into view.</summary>
    async void OnThumbnailShown(object sender, RoutedEventArgs e)
    {
        // The thumbnail is its document's, as is the renderer: one finished after a switch of tabs is there when its tab comes back.
        if (((FrameworkElement)sender).DataContext is not PageThumbnail { IsRequested: false } thumbnail || _doc?.Pdf is not { } pdf) return;
        await RenderThumbnail(thumbnail, pdf);
    }

    async Task RenderThumbnail(PageThumbnail thumbnail, PdfRenderer pdf)
    {
        thumbnail.IsRequested = true;
        await _thumbnailGate.WaitAsync();
        try
        {
            int pageIndex = thumbnail.Number - 1;
            var (pixels, pixelWidth, pixelHeight) = await Task.Run(() =>
            {
                var (width, height) = pdf.PageSize(pageIndex);
                return pdf.Render(pageIndex, 208 / Math.Max(width, height)); // 2 pixels per unit of the 104-wide box: sharp on high-DPI screens
            });
            var image = BitmapSource.Create(pixelWidth, pixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, pixelWidth * 4);
            image.Freeze();
            thumbnail.Image = image;
            thumbnail.DrawingNumber = await Task.Run(() => DrawingNumber.FindOnSheet(pdf.GetText(pageIndex)));
        }
        catch (Exception)
        {
            // A missing thumbnail is harmless; the page itself reports render errors when it's opened.
        }
        finally
        {
            _thumbnailGate.Release();
        }
    }

    /// <summary>The thumbnail that shows the box around the part of the page in view.</summary>
    PageThumbnail? _viewAreaThumbnail;

    /// <summary>Marks on the current page's thumbnail the part of the page that the main view shows, and clears the last page's mark.</summary>
    void ShowViewArea()
    {
        var thumbnail = _doc is { } doc && CurrentPageIndex >= 0 && CurrentPageIndex < doc.Thumbnails.Count ? doc.Thumbnails[CurrentPageIndex] : null;
        if (_viewAreaThumbnail != thumbnail && _viewAreaThumbnail != null) _viewAreaThumbnail.ViewArea = null;
        _viewAreaThumbnail = thumbnail;
        if (thumbnail == null) return;
        thumbnail.ViewArea = ViewAreaOnPage(_doc!.Loaded.Pages[CurrentPageIndex]);
    }

    /// <summary>The part of the page in view as fractions of its width and height; null when all of it is in view or the view isn't laid out.</summary>
    Rect? ViewAreaOnPage(PageGeometry page)
    {
        if (Scroller.ViewportWidth <= 0 || Scroller.ViewportHeight <= 0 || page.ViewWidth <= 0 || page.ViewHeight <= 0
            || !MarkupLayer.IsDescendantOf(Scroller)) return null;
        // The markup layer's units are the page's points, turned as the page is shown.
        if (MarkupLayer.TransformToAncestor(Scroller).Inverse?.TransformBounds(new Rect(0, 0, Scroller.ViewportWidth, Scroller.ViewportHeight)) is not { } view)
            return null;
        view.Intersect(new Rect(0, 0, page.ViewWidth, page.ViewHeight));
        if (view.IsEmpty) return null;
        var area = new Rect(view.X / page.ViewWidth, view.Y / page.ViewHeight, view.Width / page.ViewWidth, view.Height / page.ViewHeight);
        const double wholePage = 0.995; // a fraction of a pixel short of the whole page is still the whole page
        return area.Width >= wholePage && area.Height >= wholePage ? null : area;
    }

    /// <summary>The main view's scroll when the box on the thumbnail was grabbed.</summary>
    Vector _viewAreaDragStart;

    /// <summary>The box on the thumbnail was grabbed or dragged, or the thumbnail clicked off the box.</summary>
    void OnViewAreaMoved(object sender, ViewAreaMovedEventArgs e)
    {
        if (_doc == null || CurrentPageIndex < 0 || ((FrameworkElement)sender).DataContext != _doc.Thumbnails[CurrentPageIndex]) return;
        var page = _doc.Loaded.Pages[CurrentPageIndex];
        if (e.Starting)
        {
            if (PageList.SelectedItems.Count != 1) return; // the click picks just this page, as on any other thumbnail
            e.Accepted = true;
            if (e.CentreOn is { } centre)
            {
                var middle = MarkupLayer.TranslatePoint(new Point(centre.X * page.ViewWidth, centre.Y * page.ViewHeight), Scroller);
                Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + middle.X - Scroller.ViewportWidth / 2);
                Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + middle.Y - Scroller.ViewportHeight / 2);
                Scroller.UpdateLayout(); // the scroll the drag goes on from
            }
            _viewAreaDragStart = new Vector(Scroller.HorizontalOffset, Scroller.VerticalOffset);
            return;
        }
        // The page's size on screen at this zoom.
        var size = MarkupLayer.TranslatePoint(new Point(page.ViewWidth, page.ViewHeight), Scroller) - MarkupLayer.TranslatePoint(new Point(), Scroller);
        Scroller.ScrollToHorizontalOffset(_viewAreaDragStart.X + e.Moved.X * size.X);
        Scroller.ScrollToVerticalOffset(_viewAreaDragStart.Y + e.Moved.Y * size.Y);
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        if (DropSymbol(e)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] droppedFiles)
            foreach (var droppedFile in droppedFiles) OpenFile(droppedFile); // each in its own tab
    }

    void OnSave(object sender, RoutedEventArgs e) => Save();

    void OnSaveAs(object sender, RoutedEventArgs e) => SaveAs();

    void OnExit(object sender, RoutedEventArgs e) => Close(); // OnClosing asks about unsaved work

    /// <summary>Saves into the open file; a document not saved anywhere yet (a new sheet, an accepted comparison) asks where.</summary>
    bool Save()
    {
        if (_doc == null || IsViewOnly) return false;
        return _doc.IsOnlyInMemory ? SaveAs() : WriteFile(_doc.FilePath);
    }

    /// <summary>Asks where to save; replacing an existing file (such as the original) needs the dialog's confirmation.</summary>
    bool SaveAs()
    {
        if (_doc == null || IsViewOnly) return false;
        MarkupLayer.FinishTextEditing();
        var dialog = new SaveFileDialog
        {
            Filter = "PDF files (*.pdf)|*.pdf",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath),
            FileName = Path.GetFileName(_doc.FilePath),
            OverwritePrompt = true,
        };
        while (dialog.ShowDialog(this) == true)
        {
            // Its tab would go on showing the old file, and saving there would put that back over this one.
            string fullPath = Path.GetFullPath(dialog.FileName);
            if (!Documents.Any(doc => doc != _doc && !doc.IsOnlyInMemory && string.Equals(Path.GetFullPath(doc.FilePath), fullPath, StringComparison.OrdinalIgnoreCase)))
                return WriteFile(dialog.FileName);
            MessageBox.Show(this, $"{Path.GetFileName(dialog.FileName)} is open in another tab. Save under another name, or cancel and close that tab first.", "PurpleStreamPDF",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        return false;
    }

    bool WriteFile(string filePath)
    {
        if (_doc == null) return false;
        MarkupLayer.FinishTextEditing();
        bool isSameFile = string.Equals(Path.GetFullPath(filePath), Path.GetFullPath(_doc.FilePath), StringComparison.OrdinalIgnoreCase);
        if (_doc is { Loaded.IsSigned: true, MayBreakSignature: false, IsOnlyInMemory: false } && isSameFile
            && MessageBox.Show(this, $"{Path.GetFileName(filePath)} is digitally signed. Saving your changes into it makes the signature invalid.\n\n"
                + "Save into it anyway? Choose No to keep the signed file, then use Save As to save yours under another name.", "PurpleStreamPDF",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
        // Saving rebuilds the file from the copy read at opening, so anything another viewer saved into it since would be lost.
        if (_doc.FileTime is { } readTime && isSameFile
            && File.Exists(filePath) && File.GetLastWriteTimeUtc(filePath) != readTime
            && MessageBox.Show(this, $"{Path.GetFileName(filePath)} was changed by someone else since you opened it. Saving over it loses their changes.\n\n"
                + "Save over it anyway? Choose No to keep their changes, then use Save As to save yours under another name.", "PurpleStreamPDF",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return false;
        Mouse.OverrideCursor = Cursors.Wait; // a big set, or placed sheets drawn into it, takes a few seconds
        try
        {
            MarkupFile.Save(_doc.Loaded, _doc.Loaded.MarkupsByPage, filePath); // writes beside it and swaps it in: a failed save leaves the drawing as it was
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"Could not save {Path.GetFileName(filePath)}.\n\n{ex.Message}", "PurpleStreamPDF",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        _doc.FilePath = filePath;
        _doc.FileTime = File.GetLastWriteTimeUtc(filePath);
        _doc.History.MarkSaved();
        _doc.IsOnlyInMemory = false;
        _doc.MayBreakSignature = true;
        _doc.ScaleChanged = false;
        _doc.PageTurned = false;
        _doc.LayersChanged = false;
        _doc.PagesChanged = false;
        UpdateUndoState();
        return true;
    }

    // ---- Undo and redo ------------------------------------------------------------------------

    void OnUndo(object sender, RoutedEventArgs e) => UndoOrRedo(redo: false);

    void OnRedo(object sender, RoutedEventArgs e) => UndoOrRedo(redo: true);

    void UndoOrRedo(bool redo)
    {
        if (_doc?.Loaded is not { } loaded) return;
        MarkupLayer.FinishTextEditing(); // text being typed becomes its own step first
        if (!(redo ? _doc.History.CanRedo : _doc.History.CanUndo)) return;
        int pageIndex = redo ? _doc.History.Redo() : _doc.History.Undo();
        if (pageIndex != CurrentPageIndex) PageList.SelectedIndex = pageIndex; // shows the page and its markups
        else
        {
            MarkupLayer.ShowPage(loaded.Pages[pageIndex], loaded.MarkupsByPage[pageIndex]);
            LoadToolData(); // ShowPage drops the page text and line work
        }
        UpdateUndoState();
        HideChangedFileMarkups(); // an undone change to a file markup shows the file's own appearance again
    }

    /// <summary>Unsaved-changes mark and undo buttons, after any change to the markups or the history.</summary>
    void UpdateUndoState()
    {
        UpdateTitle();
        UndoButton.IsEnabled = _doc?.History.CanUndo == true;
        RedoButton.IsEnabled = _doc?.History.CanRedo == true;
    }

    /// <summary>Asks to save the unsaved work in the document in view. Returns false if the user cancelled.</summary>
    bool ConfirmDiscardChanges()
    {
        MarkupLayer.FinishTextEditing();
        if (_doc is not { HasUnsavedWork: true } doc) return true;
        string fileName = Path.GetFileName(doc.FilePath);
        string question = doc.IsOnlyInMemory ? $"{fileName} hasn't been saved yet. Save it first?" : $"Save your markups to {fileName} first?";
        var answer = MessageBox.Show(this, question, "PurpleStreamPDF",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => Save(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    /// <summary>Asks about each document with unsaved work, showing its tab; a cancel keeps the window open.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        MarkupLayer.FinishTextEditing(); // text being typed is unsaved work too
        foreach (var doc in Documents.Where(doc => doc.HasUnsavedWork).ToList())
        {
            TabStrip.SelectedItem = doc.Tab;
            if (ConfirmDiscardChanges()) continue;
            e.Cancel = true;
            break;
        }
        base.OnClosing(e);
        if (e.Cancel) return;
        // Read here, not in OnClosed: once the window is gone RestoreBounds is Rect.Empty, whose infinities JSON can't hold.
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (double.IsFinite(bounds.Left + bounds.Top + bounds.Width + bounds.Height)) // otherwise keep the last good bounds
            (_settings.Left, _settings.Top, _settings.Width, _settings.Height) = (bounds.Left, bounds.Top, bounds.Width, bounds.Height);
    }

    // ---- Pages --------------------------------------------------------------------------------

    void OnPageSelected(object sender, SelectionChangedEventArgs e) => ShowCurrentPage();

    void OnRotateClockwise(object sender, RoutedEventArgs e) => RotatePage(90);

    void OnRotateCounterClockwise(object sender, RoutedEventArgs e) => RotatePage(-90);

    void OnRotate180(object sender, RoutedEventArgs e) => RotatePage(180);

    /// <summary>Turns the page in view, the drawing and its markups together. Saving keeps it turned.</summary>
    void RotatePage(int degrees)
    {
        if (!CanEditMarkups || _doc is not { } doc) return;
        MarkupLayer.FinishTextEditing();
        int pageIndex = CurrentPageIndex;
        doc.TurnPage(pageIndex, degrees);
        MarkupLayer.ShowPage(doc.Loaded.Pages[pageIndex], doc.Loaded.MarkupsByPage[pageIndex]);
        if (_isFitted) FitPage(); // turned, it has another shape
        LoadToolData(); // ShowPage drops the page text and line work
        UpdateUndoState(); // the * for unsaved work
        HideChangedFileMarkups(); // the page image, drawn turned
    }

    void ShowCurrentPage()
    {
        if (_doc == null || CurrentPageIndex < 0) return;
        var page = _doc.Loaded.Pages[CurrentPageIndex];
        _documentSelected = false; // Ctrl+A twice was for the page left behind: Delete mustn't still empty the document
        ShowPageNumber();
        PageList.ScrollIntoView(PageList.SelectedItem);
        ClearPageImage();
        MarkupLayer.ShowPage(page, _doc.Loaded.MarkupsByPage[CurrentPageIndex]);
        if (_isFitted) FitPage(); // it can be another size than the last page
        RenderPage();
        ShowScale();
        MeasureStatus.Text = "";
        LoadToolData();
        // Once laid out: the new page can be the same size as the last, and then the view doesn't scroll.
        Dispatcher.BeginInvoke(new Action(ShowViewArea), DispatcherPriority.Loaded);
    }

    // ---- Page buttons (status bar) -------------------------------------------------------------

    /// <summary>Shows the page, or the first or last one for a number past either end.</summary>
    void GoToPage(int pageIndex)
    {
        if (_doc != null) PageList.SelectedIndex = Math.Clamp(pageIndex, 0, _doc.Pdf.PageCount - 1); // shows it
    }

    void OnFirstPage(object sender, RoutedEventArgs e) => GoToPage(0);

    void OnPreviousPage(object sender, RoutedEventArgs e) => GoToPage(CurrentPageIndex - 1);

    void OnNextPage(object sender, RoutedEventArgs e) => GoToPage(CurrentPageIndex + 1);

    void OnLastPage(object sender, RoutedEventArgs e) => GoToPage(int.MaxValue);

    /// <summary>"3 of 40" in the page box, and the arrows on only where they lead somewhere.</summary>
    void ShowPageNumber()
    {
        int pageCount = _doc?.Pdf.PageCount ?? 0;
        if (!PageBox.IsKeyboardFocused) PageBox.Text = $"{CurrentPageIndex + 1} of {pageCount}";
        FirstPageButton.IsEnabled = PreviousPageButton.IsEnabled = CurrentPageIndex > 0;
        NextPageButton.IsEnabled = LastPageButton.IsEnabled = CurrentPageIndex < pageCount - 1;
    }

    /// <summary>The first click into a number box (the page, the CAD sizes) selects its text, so a number typed replaces it.</summary>
    void OnSelectAllMouseDown(object sender, MouseButtonEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.IsKeyboardFocused)
        {
            box.Tag = null; // a click in the box places the caret to edit the value, see OnCadInputPreviewTextInput
            return;
        }
        box.Focus();
        e.Handled = true;
    }

    void OnSelectAllGotFocus(object sender, KeyboardFocusChangedEventArgs e) => ((TextBox)sender).SelectAll();

    void OnPageBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape) PageBox.Text = ""; // LostKeyboardFocus then stays on the page
        Focus(); // the window, not Keyboard.ClearFocus(): with nothing focused, keys reach no handler
        e.Handled = true;
    }

    /// <summary>Goes to the number typed (the first number in the box, so "3 of 40" left as it is stays on page 3).</summary>
    void OnPageBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (int.TryParse(PageBox.Text.Trim().Split(' ')[0], NumberStyles.None, CultureInfo.CurrentCulture, out int pageNumber)) GoToPage(pageNumber - 1);
        ShowPageNumber();
    }

    /// <summary>Reads what the current tool needs from the page (its text, or its line work for snapping), in the background.</summary>
    void LoadToolData()
    {
        LoadPageText();
        LoadLineWork();
        FindScaleOnSheet();
    }

    /// <summary>
    /// A sheet with no scale set takes the one written on it, the "1:###" furthest bottom right, until the user confirms
    /// or changes it (see <see cref="ShowScale"/>). Looked up once per page, as it is shown.
    /// </summary>
    async void FindScaleOnSheet()
    {
        if (_doc is not { ComparePdf: null } doc || CurrentPageIndex < 0 || doc.TurnedPages.Contains(CurrentPageIndex) // looked up once it is drawn turned
            || doc.Loaded.MmPerPointByPage.ContainsKey(CurrentPageIndex) || doc.FoundScaleByPage.ContainsKey(CurrentPageIndex)) return;
        var pdf = doc.Pdf;
        int pageIndex = CurrentPageIndex;
        int? ratio;
        try
        {
            ratio = await Task.Run(() => DrawingScale.FindScaleOnSheet(pdf.GetText(pageIndex)));
        }
        catch (Exception ex)
        {
            NoticeStatus.Text = $"Couldn't read the text on this page: {ex.Message}";
            return;
        }
        doc.FoundScaleByPage[pageIndex] = ratio is { } found ? DrawingScale.FromRatio(found) : null;
        if (doc != _doc || pageIndex != CurrentPageIndex || doc.Loaded.MmPerPointByPage.ContainsKey(pageIndex)) return; // the user moved on meanwhile
        ShowScale();
        if (ratio != null)
            NoticeStatus.Text = $"Scale 1:{ratio} read from the sheet and used for measuring. Click it in the status bar to confirm or change it";
        else if (MarkupLayer.Tool == MarkupTool.Measure)
            NoticeStatus.Text = "No scale ref found on the sheet: measuring at 1:1. Set the scale in the status bar, or calibrate";
    }

    /// <summary>Reads the page's line work, for snapping and offset. Only while a tool that needs it is on: big CAD sheets take a moment.</summary>
    async void LoadLineWork()
    {
        if (!MarkupLayer.NeedsLineWork || _doc?.Pdf is not { } pdf || _doc.Loaded is not { } loaded || CurrentPageIndex < 0 || MarkupLayer.Snaps != null) return;
        int pageIndex = CurrentPageIndex;
        var page = loaded.Pages[pageIndex];
        SnapIndex snaps;
        Mouse.OverrideCursor = Cursors.AppStarting;
        try
        {
            snaps = await Task.Run(() => new SnapIndex(
                pdf.GetLineWork(pageIndex).Select(segment => (page.ToView(segment.A), page.ToView(segment.B))), pdf.GetCircleCenters(pageIndex).Select(page.ToView),
                pdf.GetArcQuadrants(pageIndex).Select(page.ToView)));
        }
        catch (Exception ex)
        {
            NoticeStatus.Text = $"Couldn't read the drawing's lines on this page: {ex.Message}";
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (pageIndex != CurrentPageIndex || !ReferenceEquals(loaded, _doc?.Loaded) || !MarkupLayer.NeedsLineWork) return; // the user moved on meanwhile
        MarkupLayer.Snaps = snaps;
        if (snaps.Count == 0 && !MarkupLayer.IsPlacing && MarkupLayer.Tool != MarkupTool.Select) NoticeStatus.Text = "No line work to snap to on this page (a scan?)"; // placing keeps its hint
        else if (snaps.Count >= VectorExtractor.MaxSegments) NoticeStatus.Text = "Very dense page: snapping covers only part of it";
    }

    // ---- Create similar ------------------------------------------------------------------------

    void OnCreateSimilar(object sender, RoutedEventArgs e) => CreateSimilar();

    void OnMatchProperties(object sender, RoutedEventArgs e) => MarkupLayer.StartMatchProperties();

    /// <summary>
    /// Starts the tool that draws the (first) selected markup, with its colour, weight, line style, fill and shape picked, as
    /// a tool palette template of it would. A dimension's tool keeps the dimension style from Settings.
    /// </summary>
    void CreateSimilar()
    {
        if (MarkupLayer.Selection.FirstOrDefault() is not { } markup)
        {
            NoticeStatus.Text = "Create similar: select a markup first, with the Select tool";
            return;
        }
        if ((ToolThatDraws(markup) ?? (markup is CadDimensionMarkup ? nameof(CadDimensionTool) : null)) is not { } name
            || FindName(name) is not RadioButton { IsEnabled: true } tool)
        {
            NoticeStatus.Text = "Create similar: no tool draws this kind of markup";
            return;
        }
        ShowMarkupStyle(markup); // into the pickers, for StylesOf: with more than one selected, they show none
        var styles = StylesOf(markup);
        if (tool.IsChecked == true) OnToolChecked(tool, new RoutedEventArgs());
        else tool.IsChecked = true; // drops the selection and sets the tool's starting style, which the markup's overrides
        ApplyPickerStyles(styles);
        MarkupLayer.CurrentSubject = markup.Subject;
    }

    // ---- Scale --------------------------------------------------------------------------------

    void OnRescaleDashes(object sender, RoutedEventArgs e) =>
        NoticeStatus.Text = MarkupLayer.RefreshToScale()
            ? $"Dashed lines and dimensions on this page refreshed to {DrawingScale.Describe(CurrentMmPerPoint)}"
            : "Every dashed line and dimension on this page is already at this scale";

    /// <summary>The page's scale: the one set (by the user, or saved with the file), else the one written on the sheet, else 1:1.</summary>
    double CurrentMmPerPoint =>
        _doc is not { } doc ? DrawingScale.PaperMmPerPoint
        : doc.Loaded.MmPerPointByPage.TryGetValue(CurrentPageIndex, out double set) ? set
        : FoundScale ?? DrawingScale.PaperMmPerPoint;

    /// <summary>The scale written on the current sheet, while none is set.</summary>
    double? FoundScale => _doc is { } doc && !doc.Loaded.MmPerPointByPage.ContainsKey(CurrentPageIndex) ? doc.FoundScaleByPage.GetValueOrDefault(CurrentPageIndex) : null;

    bool HasScale => _doc?.Loaded.MmPerPointByPage.ContainsKey(CurrentPageIndex) == true || FoundScale != null;

    static readonly Brush ScaleSetBrush = Frozen("#43A047"), ScaleFoundBrush = Frozen("#EF6C00"), ScaleMissingBrush = Frozen("#E53935");

    static SolidColorBrush Frozen(string color)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        brush.Freeze();
        return brush;
    }

    /// <summary>The scale in the status bar: green once set, orange while read off the sheet, red when there is none.</summary>
    void ShowScale()
    {
        MarkupLayer.MmPerPoint = CurrentMmPerPoint;
        string scale = DrawingScale.Describe(CurrentMmPerPoint);
        var (text, brush, tip) =
            _doc?.Loaded.MmPerPointByPage.ContainsKey(CurrentPageIndex) == true
                ? ($"Scale {scale}", ScaleSetBrush, "Drawing scale of this page, set by hand: click to pick another or calibrate")
            : FoundScale != null
                ? ($"Scale {scale}?", ScaleFoundBrush, $"Drawing scale of this page as written on the sheet, not confirmed yet: click and pick {scale} (or calibrate) to confirm it")
            : _doc?.FoundScaleByPage.ContainsKey(CurrentPageIndex) == true
                ? ("Scale not set (1:1)", ScaleMissingBrush, "No 1:### found on the sheet, so measuring at 1:1: click to pick the scale or calibrate")
                : ("Scale not set (1:1)", null, "Drawing scale of this page, for measuring: pick one, or calibrate on a known length");
        ScaleButton.Content = text;
        ScaleButton.ToolTip = tip;
        if (brush == null) ScaleButton.ClearValue(ForegroundProperty);
        else ScaleButton.Foreground = brush;
        UpdateCadTools();
    }

    // ---- CAD tools -------------------------------------------------------------

    /// <summary>Shows the size boxes in the status bar that fit the CAD tool: a length, width × length, a circle's size, or the offset.</summary>
    void ShowCadInput(MarkupTool tool)
    {
        bool line = tool is MarkupTool.CadLine or MarkupTool.CadPolyline, rectangle = tool == MarkupTool.CadRectangle;
        bool circle = tool == MarkupTool.CadCircle, offset = tool == MarkupTool.CadOffset, fillet = tool == MarkupTool.CadFillet;
        if (CadInputBar.IsKeyboardFocusWithin) Focus();
        CadInputBar.Visibility = line || rectangle || circle || offset || fillet ? Visibility.Visible : Visibility.Collapsed;
        CadFilletOptions.Visibility = fillet ? Visibility.Visible : Visibility.Collapsed;
        bool area = tool is MarkupTool.Cloud or MarkupTool.Callout;
        AreaShapeBar.Visibility = area ? Visibility.Visible : Visibility.Collapsed;
        CadChainOptions.Visibility = tool == MarkupTool.CadLine ? Visibility.Visible : Visibility.Collapsed;
        CadCircleSizeKind.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
        CadInputLabel.Visibility = circle ? Visibility.Collapsed : Visibility.Visible;
        CadInputLabel.Text = line ? "Length" : rectangle ? "Width" : fillet ? FilletLabel : "Offset";
        CadPickFirst.Visibility = Visibility.Visible;
        CadInputSecondLabel.Visibility = CadInputSecond.Visibility = rectangle ? Visibility.Visible : Visibility.Collapsed;
        CadInputSecondLabel.Text = "× length"; // a symbol's Depth while placing (ShowSymbolSize)
        CadInputFirst.Text = offset ? FormatMm(MarkupLayer.OffsetDistanceMm) : fillet ? FormatMm(MarkupLayer.FilletDistanceMm) : "";
        CadInputSecond.Text = "";
        CadInputFirst.Tag = CadInputSecond.Tag = true; // shown, not typed: the first key typed replaces it
        _offsetBeforeTyping = null;
        string typing = "or type a size in the status bar and press Enter (it goes towards the cursor)";
        string areaHint = (ShapePicker.SelectedItem as FrameworkElement)?.Tag switch
        {
            "Oval" => "click the centre, then a corner of the box round it (hold Shift: two opposite corners)",
            "Circle" => "click the centre, then a point on it (hold Shift: two opposite corners of the box it fits in)",
            "Polygon" => "click the corners, double-click to close",
            _ => "click a corner, then the opposite one",
        };
        MeasureStatus.Text = tool switch
        {
            MarkupTool.Cloud => $"Cloud: {areaHint}",
            MarkupTool.Callout => $"Callout: {areaHint}, then where its text goes",
            MarkupTool.CadLine when MarkupLayer.CadChain =>
                $"Polyline: click its points, or type a length (minus: the other way), then click, Enter or Space. Shift: 0, 30, 45, 60, 90°…. Esc ends it at the last point; Enter or Space closes it{(MarkupLayer.CadChainFill ? " and fills it" : "")}",
            MarkupTool.CadLine => "Line: click the start, then the end. Or type a length, then click, Enter or Space: it goes towards the cursor (minus: away from it). Shift: 0, 30, 45, 60, 90°…",
            MarkupTool.CadPolyline => "Polyline: click its points, or type a length, then click or Enter. Shift: 0, 30, 45, 60, 90°…. Double-click or Enter ends it",
            MarkupTool.CadRectangle => "Rectangle: click a corner, then the opposite one. Or type the width, Enter, Space or Tab (or move the mouse a second), the height, then click or Enter: it goes towards the cursor (minus: away from it). Shift: whole mm (to 1:20) or tens",
            MarkupTool.CadCircle => $"Circle: click the centre, then a point on it, {typing}",
            MarkupTool.CadOffset => OffsetHint(),
            MarkupTool.CadTrim => "Trim: point at a line to see the piece that goes (dashed), click to cut it away, or drag a window across lines to trim them all where its edge crosses. Shift: extend instead, to the next line or the page edge",
            MarkupTool.CadFillet => FilletHint(),
            MarkupTool.CadHatch => "Hatch: click inside a closed region",
            MarkupTool.CadDimension => "Dimension: click two points, then where the dimension line goes. Double-click one with the Select tool to type a new length: the shape it ends on changes to fit",
            _ => "",
        };
    }

    /// <summary>The line tool's Polyline and Fill boxes: kept for next time, and the hint follows them.</summary>
    void OnCadChainChanged(object sender, RoutedEventArgs e)
    {
        (_settings.CadChain, _settings.CadChainFill) = (CadChainBox.IsChecked == true, CadChainFillBox.IsChecked == true);
        (MarkupLayer.CadChain, MarkupLayer.CadChainFill) = (_settings.CadChain, _settings.CadChainFill);
        if (MarkupLayer.Tool == MarkupTool.CadLine) ShowCadInput(MarkupTool.CadLine);
    }

    string FilletLabel => MarkupLayer.FilletChamfer ? "Distance" : "Radius";

    string FilletHint() => $"{(MarkupLayer.FilletChamfer ? "Chamfer" : "Fillet")} {DrawingScale.FormatLength(MarkupLayer.FilletDistanceMm)}: click two CAD lines, each on the side to keep, or two segments of one polyline, then Enter or Accept. Type a {FilletLabel.ToLowerInvariant()} to change it (0: a sharp corner)";

    void OnCadFilletKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return; // the XAML setting its first item
        MarkupLayer.FilletChamfer = CadFilletKind.SelectedIndex == 1;
        CadInputLabel.Text = FilletLabel;
        MeasureStatus.Text = FilletHint();
        MarkupLayer.RefreshFillet();
    }

    void OnCadFilletAccept(object sender, RoutedEventArgs e)
    {
        if (CadInputBar.IsKeyboardFocusWithin && DrawingScale.ParseLengthMm(CadInputFirst.Text) is >= 0 and var distance) MarkupLayer.FilletDistanceMm = distance;
        Focus();
        if (!MarkupLayer.ApplyFillet()) MeasureStatus.Text = "Fillet: click two CAD lines first, each on the side to keep, or two segments of one polyline";
    }

    string OffsetHint() =>
        $"Offset {DrawingScale.FormatLength(MarkupLayer.OffsetDistanceMm)}: click a CAD or drawing line, or a circle, then the side. Type a distance to change it";

    /// <summary>The offset distance before the user started typing a new one, for Esc to go back to. Null when not typing.</summary>
    double? _offsetBeforeTyping;

    static string FormatMm(double mm) => mm.ToString("0.#", CultureInfo.CurrentCulture);

    /// <summary>The size so far follows the cursor, unless the user is typing one.</summary>
    void ShowCadSize(double firstMm, double secondMm)
    {
        if (CadInputBar.IsKeyboardFocusWithin || MarkupLayer.Tool == MarkupTool.CadOffset) return;
        bool diameter = MarkupLayer.Tool == MarkupTool.CadCircle && CadCircleSizeKind.SelectedIndex == 0;
        CadInputFirst.Text = FormatMm(diameter ? 2 * firstMm : firstMm);
        CadInputSecond.Text = FormatMm(secondMm);
        CadInputFirst.Tag = CadInputSecond.Tag = true;
    }

    void OnCadCircleSizeKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CadInputFirst != null) CadInputFirst.Text = ""; // the next move shows it the new way
    }

    /// <summary>A number typed while a CAD tool is on goes straight into the size box.</summary>
    void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (CadInputBar.Visibility != Visibility.Visible || Keyboard.FocusedElement is TextBox) return;
        bool signed = MarkupLayer.Transforming == TransformCommand.Rotate
            || MarkupLayer.Transforming == null && MarkupLayer.Tool is MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle; // -600: the other way
        if (e.Text is not [var typed] || !(char.IsDigit(typed) || typed is '.' or ',' || (typed == '-' && signed))) return;
        CadInputFirst.Focus();
        CadInputFirst.Text = e.Text;
        CadInputFirst.Tag = null;
        CadInputFirst.CaretIndex = 1;
        e.Handled = true;
    }

    /// <summary>
    /// A size the app put in a box (the offset distance, the size under the cursor) is replaced by the first key typed,
    /// however the box got focus. Once the user has typed, or placed the caret, keys edit the value as usual.
    /// </summary>
    void OnCadInputPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.Tag is true) box.SelectAll();
        box.Tag = null;
    }

    void OnCadInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None) // as Enter; a unit goes on without a space ("10cm")
        {
            AcceptCadInput((TextBox)sender, Key.Space);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.Back or Key.Delete) ((TextBox)sender).Tag = null;
    }

    /// <summary>
    /// A CAD line's length, a rectangle's width or height, or the offset distance, as typed, shows in the preview at once;
    /// the next click (or Enter) uses it. Only typing counts: the boxes also show the size under the cursor.
    /// </summary>
    void OnCadInputTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox { IsKeyboardFocused: true } box) return;
        _acceptTypedTimer.Stop(); // still typing: a second of moving counts from the next move
        if (MarkupLayer.Transforming is { } command)
        {
            MarkupLayer.TypedTransform = command == TransformCommand.Rotate ? ParseDegrees(box.Text) : DrawingScale.ParseLengthMm(box.Text);
            return;
        }
        if (MarkupLayer.Tool == MarkupTool.CadFillet)
        {
            if (DrawingScale.ParseLengthMm(box.Text) is not (>= 0 and var radius)) return; // half typed: keeps the last one
            MarkupLayer.FilletDistanceMm = radius;
            MeasureStatus.Text = FilletHint();
            MarkupLayer.RefreshFillet();
            return;
        }
        if (MarkupLayer.Tool == MarkupTool.CadOffset)
        {
            if (DrawingScale.ParseLengthMm(box.Text) is not (> 0 and var distance)) return; // half typed: keeps the last distance
            _offsetBeforeTyping ??= MarkupLayer.OffsetDistanceMm;
            MarkupLayer.OffsetDistanceMm = distance;
            MeasureStatus.Text = OffsetHint(); // the preview copy follows on the next mouse move
            return;
        }
        if (MarkupLayer.Tool is not (MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle)) return;
        var typed = DrawingScale.ParseSignedLengthMm(box.Text);
        if (box == CadInputFirst) MarkupLayer.TypedFirstMm = typed;
        else MarkupLayer.TypedSecondMm = typed;
    }

    /// <summary>
    /// Shift (angle steps) or Ctrl (ortho) let go: the preview follows the cursor freely again. After Shift, typing replaces
    /// the length instead of adding to it.
    /// </summary>
    void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (HandleAltKeyUp(e)) return;
        if (e.Key is not (Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl)) return;
        MarkupLayer.RefreshCursor();
        if (e.Key is Key.LeftShift or Key.RightShift && CadInputBar.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox box) box.SelectAll();
    }

    /// <summary>
    /// The picker beside a size box: what is being drawn waits while two points are clicked on the sheet, then their
    /// distance goes in the box as if typed, and the command carries on (Enter or a click uses it). Esc drops the pick.
    /// </summary>
    void OnPickCadLength(object sender, RoutedEventArgs e)
    {
        var box = sender == CadPickFirst ? CadInputFirst : CadInputSecond;
        if (CadInputBar.IsKeyboardFocusWithin) Focus(); // Esc goes to the pick, not the box
        string hint = MeasureStatus.Text;
        MeasureStatus.Text = "Pick a length: click the first point, Esc cancels";
        MarkupLayer.StartLengthPick(mm =>
        {
            MeasureStatus.Text = hint;
            if (mm is not { } length) return;
            box.Focus();
            box.Text = FormatMm(length); // focused: taken as typed (OnCadInputTextChanged)
            box.Tag = null;
            box.SelectAll();
        });
    }

    void OnCadInputKeyDown(object sender, KeyEventArgs e)
    {
        if (AcceptCadInput((TextBox)sender, e.Key)) e.Handled = true;
    }

    /// <summary>
    /// Enter or Space (or a second of moving the mouse, <paramref name="byMouse"/>) takes the typed size: with a second box
    /// to fill (a rectangle's height, a symbol's depth) it moves on to that first, Tab too. Esc drops it. True if the key was used.
    /// </summary>
    bool AcceptCadInput(TextBox sender, Key key, bool byMouse = false)
    {
        _acceptTypedTimer.Stop();
        var tool = MarkupLayer.Tool;
        bool accept = key is Key.Enter or Key.Space;
        if (sender == CadInputFirst && (accept || key == Key.Tab) && CadInputSecond.Visibility == Visibility.Visible
            && MarkupLayer.Transforming == null && (_sizingSymbol != null || tool == MarkupTool.CadRectangle))
        {
            if (_sizingSymbol != null && SymbolSizeTyped != _symbolSizeApplied) ApplySymbolSize(); // redrawn at the length so far
            CadInputSecond.Focus();
            if (_sizingSymbol == null) CadInputSecond.Text = ""; // a rectangle's height follows the cursor until one is typed
            CadInputSecond.SelectAll();
            CadInputSecond.Tag = true; // the first key typed replaces it
            return true;
        }
        if (_sizingSymbol != null && (accept || key == Key.Escape))
        {
            if (accept && SymbolSizeTyped != _symbolSizeApplied && !ApplySymbolSize())
            {
                MeasureStatus.Text = "Type a size, for example 100, 10 cm or 0.1 m";
                return true;
            }
            Focus(); // out of the box: Space and R turn the symbol again
            if (key == Key.Escape) EscapeCommand(); // the typed size and the placing both dropped
            return true;
        }
        if (byMouse) return false; // a line, circle, offset or move takes the typed size at once: the click places it
        if (key == Key.Escape)
        {
            if (tool == MarkupTool.CadOffset)
            {
                if (_offsetBeforeTyping is { } before) MarkupLayer.OffsetDistanceMm = before;
                ShowCadInput(MarkupTool.CadOffset); // the distance as it was
            }
            (MarkupLayer.TypedFirstMm, MarkupLayer.TypedSecondMm) = (null, null);
            MarkupLayer.TypedTransform = null;
            Focus();
            EscapeCommand(); // Esc ends the command, typing or not
            return true;
        }
        if (!accept) return false;
        if (MarkupLayer.Transforming is { } transform)
        {
            bool rotate = transform == TransformCommand.Rotate;
            if ((rotate ? ParseDegrees(CadInputFirst.Text) : DrawingScale.ParseLengthMm(CadInputFirst.Text)) is not { } value)
            {
                MeasureStatus.Text = rotate ? "Type an angle in degrees, for example 90 or 22.5" : "Type a distance, for example 600, 60 cm or 0.6 m";
                return true;
            }
            Focus();
            if (!MarkupLayer.ApplyTypedTransform(value))
                MeasureStatus.Text = rotate ? "Click the centre and a reference point first, then type the angle" : "Click the base point first, then type the distance";
            return true;
        }
        if (tool == MarkupTool.CadRectangle) // the width and height typed so far are already with the markup layer
        {
            Focus();
            if (!MarkupLayer.ApplyTypedSize(0)) MeasureStatus.Text = "Click the first corner, then type the size";
            return true;
        }
        if (tool == MarkupTool.CadFillet)
        {
            if (DrawingScale.ParseLengthMm(CadInputFirst.Text) is not (>= 0 and var radius))
            {
                MeasureStatus.Text = "Type a radius or distance, for example 50, 5 cm or 0 for a sharp corner";
                return true;
            }
            MarkupLayer.FilletDistanceMm = radius;
            Focus();
            ShowCadInput(tool); // shows the new distance
            MarkupLayer.RefreshFillet();
            MarkupLayer.ApplyFillet(); // with both lines picked, Enter makes it
            return true;
        }
        bool signed = tool is MarkupTool.CadLine or MarkupTool.CadPolyline; // -600: the other way from the cursor
        double? first = signed ? DrawingScale.ParseSignedLengthMm(CadInputFirst.Text) : DrawingScale.ParseLengthMm(CadInputFirst.Text);
        if (first == null)
        {
            MeasureStatus.Text = "Type a length, for example 600, 60 cm or 0.6 m";
            return true;
        }
        Focus();
        if (tool == MarkupTool.CadOffset)
        {
            MarkupLayer.OffsetDistanceMm = first.Value;
            ShowCadInput(tool); // shows the new distance
        }
        else if (!MarkupLayer.ApplyTypedSize(tool == MarkupTool.CadCircle && CadCircleSizeKind.SelectedIndex == 0 ? first.Value / 2 : first.Value))
            MeasureStatus.Text = "Click the first point, then type the size";
        return true;
    }

    /// <summary>The CAD tools take real lengths, so they're on only once the sheet has a scale.</summary>
    void UpdateCadTools()
    {
        bool on = _doc?.ComparePdf == null && HasScale;
        foreach (var button in new System.Windows.Controls.Primitives.ButtonBase[] { CadLineTool, CadPolylineTool, CadRectangleTool, CadCircleTool, CadOffsetTool, CadTrimTool, CadFilletTool, CadHatchTool, CadDimensionTool, CadJoinButton, CadExplodeButton })
            button.IsEnabled = on;
        if (!on && MarkupCanvas.IsCadTool(MarkupLayer.Tool)) SelectTool.IsChecked = true;
    }

    void OnCadJoin(object sender, RoutedEventArgs e) => MarkupLayer.JoinSelectedCadLines();

    void OnCadExplode(object sender, RoutedEventArgs e) => MarkupLayer.ExplodeSelectedCadLines();

    void OnRestack(object sender, RoutedEventArgs e) => MarkupLayer.Restack(Enum.Parse<Stacking>((string)((FrameworkElement)sender).Tag));

    void OnAlignMarkups(object sender, RoutedEventArgs e) => MarkupLayer.Align(Enum.Parse<Alignment>((string)((FrameworkElement)sender).Tag));

    void OnRemoveLeaders(object sender, RoutedEventArgs e) => MarkupLayer.RemoveLeaders();

    void OnAlignTextWidths(object sender, RoutedEventArgs e) => MarkupLayer.AlignTextWidths();

    void OnTextAlignChecked(object sender, RoutedEventArgs e) =>
        MarkupLayer?.ApplyTextAlign(Enum.Parse<TextAlign>((string)((FrameworkElement)sender).Tag)); // null while the window loads

    void OnTextVerticalAlignChecked(object sender, RoutedEventArgs e) =>
        MarkupLayer?.ApplyTextVerticalAlign(Enum.Parse<TextVerticalAlign>((string)((FrameworkElement)sender).Tag)); // null while the window loads

    /// <summary>A Move, Copy, Rotate or Mirror started with nothing selected: it waits for a selection, and Enter starts it on that.</summary>
    TransformCommand? _transformAfterSelect;

    /// <summary>
    /// Move, Copy, Rotate or Mirror (the sender's tag) on the selected markups, with a box in the status bar for a typed
    /// distance or angle. With nothing selected it first asks for a selection (the Select tool), and Enter carries on.
    /// </summary>
    void OnTransform(object sender, RoutedEventArgs e) => StartTransform(Enum.Parse<TransformCommand>((string)((FrameworkElement)sender).Tag));

    void StartTransform(TransformCommand command)
    {
        _transformAfterSelect = null;
        if (!CanEditMarkups) return;
        if (MarkupLayer.Selection.Count == 0)
        {
            if (MarkupLayer.Tool != MarkupTool.Select) SelectTool.IsChecked = true;
            _transformAfterSelect = command;
            NoticeStatus.Text = $"{(command == TransformCommand.MirrorPick ? "Mirror" : command)}: select the markups, then press Enter. Esc cancels";
            return;
        }
        if (!MarkupLayer.StartTransform(command)) return;
        if (CadInputBar.IsKeyboardFocusWithin) Focus();
        if (command is TransformCommand.Mirror or TransformCommand.MirrorPick)
        {
            CadInputBar.Visibility = Visibility.Collapsed; // nothing to type: a mirror takes only points or a line
            return;
        }
        CadInputBar.Visibility = Visibility.Visible;
        CadChainOptions.Visibility = CadFilletOptions.Visibility = Visibility.Collapsed;
        CadCircleSizeKind.Visibility = CadInputSecondLabel.Visibility = CadInputSecond.Visibility = Visibility.Collapsed;
        CadInputLabel.Visibility = Visibility.Visible;
        CadInputLabel.Text = command == TransformCommand.Rotate ? "Angle °" : "Distance";
        CadPickFirst.Visibility = command == TransformCommand.Rotate ? Visibility.Collapsed : Visibility.Visible; // an angle isn't picked as a length
        CadInputFirst.Text = "";
        CadInputFirst.Tag = true;
    }

    /// <summary>An angle typed in degrees (a ° sign allowed, either decimal mark), or null.</summary>
    static double? ParseDegrees(string text)
    {
        text = text.Replace("°", "").Trim();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double degrees)
            || double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out degrees) ? degrees : null;
    }

    void OnCadLayerToggled(object sender, RoutedEventArgs e)
    {
        MarkupLayer.ShowCadLayer = CadLayerMenuItem.IsChecked;
        if (!CadLayerMenuItem.IsChecked && MarkupCanvas.IsCadTool(MarkupLayer.Tool)) SelectTool.IsChecked = true; // nothing to draw on
        HideCadInPageImage();
    }

    /// <summary>With the CAD layer off, the page image is drawn without the CAD saved in the file, which it has until a markup is changed.</summary>
    void HideCadInPageImage()
    {
        if (!MarkupLayer.ShowCadLayer) HideChangedFileMarkups();
    }

    void OnScale(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var menu = new ContextMenu { PlacementTarget = ScaleButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        if (FoundScale is { } found)
        {
            var confirm = new MenuItem { Header = $"Confirm {DrawingScale.Describe(found)} (as written on the sheet)", FontWeight = FontWeights.SemiBold };
            confirm.Click += (_, _) => SetScale(found);
            menu.Items.Add(confirm);
        }
        var calibrate = new MenuItem { Header = "Calibrate… (click two points of a known length)" };
        calibrate.Click += (_, _) => StartCalibration();
        menu.Items.Add(calibrate);
        bool isCommon = DrawingScale.CommonRatios.Any(ratio => Math.Abs(DrawingScale.FromRatio(ratio) - CurrentMmPerPoint) < 1e-9);
        var custom = new MenuItem
        {
            Header = isCommon ? "Custom… (type the scale)" : $"Custom… ({DrawingScale.Describe(CurrentMmPerPoint)})", IsCheckable = true, IsChecked = !isCommon,
        };
        custom.Click += (_, _) =>
        {
            custom.IsChecked = !isCommon; // the dialog decides, not the click
            if (AskForRatio() is not var (ratio, allSheets)) return;
            SetScale(DrawingScale.FromRatio(ratio), allSheets);
            NoticeStatus.Text = $"Scale set to {DrawingScale.Describe(CurrentMmPerPoint)} on {(allSheets ? "all sheets" : "this sheet")}";
        };
        menu.Items.Add(custom);
        menu.Items.Add(new Separator());
        foreach (int ratio in DrawingScale.CommonRatios)
        {
            double mmPerPoint = DrawingScale.FromRatio(ratio);
            var item = new MenuItem { Header = $"1:{ratio}", IsCheckable = true, IsChecked = Math.Abs(mmPerPoint - CurrentMmPerPoint) < 1e-9 };
            item.Click += (_, _) => SetScale(mmPerPoint);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>
    /// Sets the drawing scale. Dimensions and dashed lines keep the scale they were drawn at; the refresh button beside the
    /// scale brings a page's up to it.
    /// </summary>
    /// <param name="pageIndex">The sheet to set; null for the one on screen.</param>
    void SetScale(double mmPerPoint, bool allSheets = false, int? pageIndex = null)
    {
        if (_doc == null || CurrentPageIndex < 0) return;
        List<int> pages = allSheets ? [.. Enumerable.Range(0, _doc.Loaded.Pages.Count)] : [pageIndex ?? CurrentPageIndex];
        foreach (int index in pages)
            _doc.Loaded.MmPerPointByPage[index] = mmPerPoint;
        if (!IsViewOnly) _doc.ScaleChanged = true;
        UpdateTitle();
        ShowScale();
    }

    void OnCalibrate(object sender, RoutedEventArgs e) => StartCalibration();

    void StartCalibration()
    {
        if (_doc == null || _doc.ComparePdf != null) return;
        MarkupLayer.StartCalibration(lengthInPoints =>
        {
            NoticeStatus.Text = "";
            if (AskForLength(lengthInPoints) is not var (realMm, allSheets)) return;
            SetScale(DrawingScale.FromCalibration(lengthInPoints, realMm), allSheets);
            NoticeStatus.Text = $"Scale set to {DrawingScale.Describe(CurrentMmPerPoint)} on {(allSheets ? "all sheets" : "this sheet")}";
        });
        NoticeStatus.Text = "Calibrate: click both ends of a known length (a dimension or grid spacing). Esc cancels";
        LoadLineWork(); // calibration snaps too
    }

    static readonly string[] CalibrationUnits = ["mm", "cm", "m"];

    /// <summary>
    /// Asks for the real length of the dimension just picked (shown on the sheet meanwhile), and which sheets the scale is for.
    /// Null if cancelled.
    /// </summary>
    (double RealMm, bool AllSheets)? AskForLength(double lengthInPoints)
    {
        double measuredMm = lengthInPoints * CurrentMmPerPoint; // what it measures at the current scale: a starting value to correct
        var box = new TextBox { Text = measuredMm.ToString("0.##", CultureInfo.CurrentCulture), MinWidth = 140 };
        var unit = new ComboBox { ItemsSource = CalibrationUnits, SelectedIndex = 0, Width = 80, Margin = new Thickness(8, 0, 0, 0) };
        double realMm = 0;
        bool? allSheets = AskForScale("Calibrate", "Real length of the dimension you picked (in blue on the sheet):", box,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { box, unit } }, () =>
            {
                if (!double.TryParse(box.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out double length) || length <= 0)
                    return "Type the length as a number, for example 6000.";
                realMm = length * DrawingScale.MmPerUnit((string)unit.SelectedItem)!.Value;
                return null;
            });
        return allSheets is { } all ? (realMm, all) : null;
    }

    /// <summary>A scale typed as its ratio: "75" or "1:75" for 1:75. Null if cancelled.</summary>
    (double Ratio, bool AllSheets)? AskForRatio()
    {
        double current = CurrentMmPerPoint / DrawingScale.PaperMmPerPoint;
        var box = new TextBox { Text = Math.Round(current, 2).ToString(CultureInfo.CurrentCulture), MinWidth = 120 };
        double ratio = 0;
        bool? allSheets = AskForScale("Custom scale", "The drawing's scale:", box,
            new StackPanel { Orientation = Orientation.Horizontal, Children = { new TextBlock { Text = "1 :", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, box } }, () =>
            {
                string typed = box.Text.Trim();
                if (typed.StartsWith("1:") || typed.StartsWith("1/")) typed = typed[2..].Trim(); // "1:75" typed out in full
                if (!double.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out ratio) || ratio <= 0)
                    return "Type the scale as a number, for example 75 for 1:75.";
                return null;
            });
        return allSheets is { } all ? (ratio, all) : null;
    }

    /// <summary>
    /// The scale dialogs: a prompt, the <paramref name="input"/> row, which sheets, and Apply or Cancel. <paramref name="accept"/>
    /// reads the input and returns what is wrong with it, or null. Returns whether it is for all sheets, or null if cancelled.
    /// </summary>
    bool? AskForScale(string title, string prompt, TextBox box, UIElement input, Func<string?> accept)
    {
        var allSheets = new RadioButton { Content = "Apply to all sheets", IsChecked = true, Margin = new Thickness(0, 14, 0, 4) };
        var thisSheet = new RadioButton { Content = "Apply to this sheet only" };
        var ok = new Button { Content = "Apply scale", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), Style = TryFindResource("AccentButtonStyle") as Style };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 4, 12, 4) };
        var dialog = new Window
        {
            Title = title, Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8) },
                    input,
                    allSheets,
                    thisSheet,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) =>
        {
            if (accept() is { } problem) MessageBox.Show(dialog, problem, title);
            else dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? allSheets.IsChecked == true : null;
    }

    /// <summary>Reads the page's text for the Text-select tool, in the background. Only while that tool is on: most drawings never need it.</summary>
    async void LoadPageText()
    {
        NoticeStatus.Text = "";
        if (MarkupLayer.Tool != MarkupTool.SelectText || _doc is not { } doc || CurrentPageIndex < 0 || MarkupLayer.PageText != null
            || doc.TurnedPages.Contains(CurrentPageIndex)) return; // read once it is drawn turned: its boxes would lie the old way
        var pdf = doc.Pdf;
        int pageIndex = CurrentPageIndex;
        PageText text;
        try
        {
            text = await Task.Run(() => pdf.GetText(pageIndex));
        }
        catch (Exception ex)
        {
            NoticeStatus.Text = $"Couldn't read the text on this page: {ex.Message}";
            return;
        }
        if (doc != _doc || pageIndex != CurrentPageIndex || MarkupLayer.Tool != MarkupTool.SelectText) return; // the user moved on meanwhile
        if (pdf != doc.Pdf) // drawn anew meanwhile, perhaps turned
        {
            LoadPageText();
            return;
        }
        if (doc.TurnedPages.Contains(pageIndex)) return; // turned, not drawn so yet: read again once it is
        if (MarkupLayer.PageText != null) return; // Search got there first and shows a match: keep it
        MarkupLayer.PageText = text;
        if (text.IsEmpty) NoticeStatus.Text = "No selectable text on this page (the text may be drawn as lines)";
    }

    /// <summary>
    /// Esc, as in CAD: drops whatever command is on (what is being drawn or placed, Move, Copy…, one waiting for a selection)
    /// and goes back to the select arrow; with nothing on, it clears the selection. While a length is picked for a size box
    /// it drops only the pick, and the command carries on.
    /// </summary>
    void EscapeCommand()
    {
        if (MarkupLayer.IsPickingLength)
        {
            MarkupLayer.HandleKey(Key.Escape);
            return;
        }
        if (_transformAfterSelect != null) (_transformAfterSelect, NoticeStatus.Text) = (null, "");
        if (MarkupLayer.EscapeEndsPolyline)
        {
            MarkupLayer.HandleKey(Key.Escape); // the polyline ends at its last point; the line tool stays on for the next one
            return;
        }
        MarkupLayer.HandleKey(Key.Escape); // the drawing in progress, or else the selection
        if (MarkupLayer.Tool != MarkupTool.Select && SelectTool.IsEnabled) SelectTool.IsChecked = true; // OnToolChecked switches the tool
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleAltKey(e)) return;
        if (HandleTricksKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F1)
        {
            ShowTricks();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Save();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            SaveAs();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.System && e.SystemKey == Key.Enter && MarkupLayer.SelectedMarkup != null)
        {
            ShowMarkupProperties();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Print();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowOpenDialog();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowNewDialog();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control && _doc != null)
        {
            CloseDocument(_doc);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab && (Keyboard.Modifiers & ~ModifierKeys.Shift) == ModifierKeys.Control)
        {
            StepTab(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl && !e.IsRepeat) MarkupLayer.RefreshCursor(); // the preview turns without a mouse move
        if (e.Key == Key.Escape && _alignPoints != null)
        {
            EndAlign();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && _doc != null && Keyboard.FocusedElement is not (TextBox or ComboBoxItem or MenuItem))
        {
            EscapeCommand();
            e.Handled = true;
            return;
        }
        if (_doc == null || Keyboard.FocusedElement is TextBox) return; // a TextBox has its own Ctrl+Z
        if (_transformAfterSelect is { } waiting && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
        {
            if (MarkupLayer.Selection.Count > 0) StartTransform(waiting);
            else NoticeStatus.Text = "Nothing selected yet: select the markups, then press Enter. Esc cancels";
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Shift && e.Key == Key.F)
        {
            ToggleSearch();
            e.Handled = true;
            return;
        }
        if ((e.Key is Key.D0 or Key.NumPad0) && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FitPage();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract)
        {
            if (RotateClockwiseButton.IsEnabled) RotatePage(e.Key is Key.OemPlus or Key.Add ? 90 : -90);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Shift && e.Key == Key.T && SelectTextTool.IsEnabled)
        {
            SelectTextTool.IsChecked = true;
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.R or Key.Space && !CadInputBar.IsKeyboardFocusWithin && MarkupLayer.TurnPlacing()) // before R picks the rectangle tool; not while typing a size ("10 cm")
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is >= Key.A and <= Key.Z && TypeShortcutLetter(e.Key)) // MV, CO… (MainWindow.Shortcuts)
        {
            e.Handled = true;
            return;
        }
        bool isRedo = (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
            || (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift));
        if (isRedo || (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control))
        {
            UndoOrRedo(isRedo);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None && _documentSelected)
        {
            DeleteSelection();
            e.Handled = true;
            return;
        }
        if (MarkupLayer.HandleKey(e.Key)) // first: with the Select text tool, Ctrl+A and Ctrl+C are for the page text
        {
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.A or Key.C or Key.V)
        {
            if (e.Key == Key.A && MarkupLayer.Tool != MarkupTool.SelectText) SelectAll();
            else if (e.Key == Key.C) Copy();
            else if (e.Key == Key.V) Paste(inPlace: false);
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.V)
        {
            Paste(inPlace: true);
            e.Handled = true;
            return;
        }
        int? pageIndex = e.Key switch
        {
            Key.PageDown => CurrentPageIndex + 1, Key.PageUp => CurrentPageIndex - 1, Key.Home => 0, Key.End => int.MaxValue, _ => null,
        };
        if (pageIndex == null) return;
        GoToPage(pageIndex.Value);
        e.Handled = true;
    }

    /// <summary>
    /// Markups from the file are drawn by the page image until the user changes or deletes one; from then on the markup
    /// layer draws it, so the page must be redrawn without the file's version. Pages just turned are redrawn even if no
    /// markup changed, and so are their thumbnails.
    /// </summary>
    /// <param name="layersChanged">A layer switched on or off, or deleted: the page is redrawn even if no markup changed.</param>
    async void HideChangedFileMarkups(bool layersChanged = false)
    {
        if (_doc is not { } doc) return;
        var loaded = doc.Loaded;
        var annotationsToHide = MarkupFile.AnnotationsToHide(loaded);
        if (doc.TurnedPages.Count == 0 && !layersChanged && annotationsToHide.SetEquals(doc.HiddenAnnotations)) return;
        doc.HiddenAnnotations = annotationsToHide;
        try
        {
            var pdf = doc.Pdf;
            bool isTurned = doc.TurnedPages.Count > 0; // the text and line work read so far lie the old way
            var redrawn = await Task.Run(() =>
            {
                var renderBytes = MarkupFile.RenderBytes(loaded, annotationsToHide);
                return isTurned ? new PdfRenderer(renderBytes) : pdf.WithAnnotationsOf(renderBytes);
            });
            if (!ReferenceEquals(annotationsToHide, doc.HiddenAnnotations)) return; // another change came in meanwhile
            doc.Pdf = redrawn; // the document's, even when another tab is in view by now
            var turnedPages = doc.TurnedPages.ToList(); // also those of a turn this one overtook
            doc.TurnedPages.Clear();
            if (doc == _doc)
            {
                RenderPage();
                if (turnedPages.Contains(CurrentPageIndex))
                {
                    MarkupLayer.PageText = null;
                    LoadToolData();
                }
            }
            foreach (int pageIndex in turnedPages) await RenderThumbnail(doc.Thumbnails[pageIndex], doc.Pdf);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not redraw the page.\n\n{ex.Message}", "PurpleStreamPDF");
        }
    }

    void OnLineWeightsToggled(object sender, RoutedEventArgs e)
    {
        MarkupLayer.CadHairlines = !LineWeightsMenuItem.IsChecked;
        RenderPage();
    }

    void OnSharpZoomToggled(object sender, RoutedEventArgs e) => _ = RenderSharpPatch(); // draws the part in view, or takes it away

    async void RenderPage()
    {
        if (_doc == null || CurrentPageIndex < 0) return;
        _rerenderTimer.Stop(); // this render is at the zoom it was waiting for
        var pdf = _doc.Pdf;
        var comparePdf = _doc.ComparePdf;
        var alignment = _doc.Alignment;
        bool showOld = CompareView.SelectedIndex != 2, showNew = CompareView.SelectedIndex != 1;
        int pageIndex = CurrentPageIndex;
        bool hairlines = !LineWeightsMenuItem.IsChecked;
        var page = _doc.Loaded.Pages[pageIndex];
        double scale = DipPerPoint * Zoom.ScaleX * VisualTreeHelper.GetDpi(this).DpiScaleX;
        double sharpestScale = Math.Sqrt(MaxPixels / (page.ViewWidth * page.ViewHeight));
        bool isWholePageSharp = scale <= sharpestScale;
        scale = Math.Min(scale, sharpestScale);
        var view = new PageView(pdf, pageIndex, scale, hairlines, comparePdf, comparePdf == null ? PageAlignment.None : alignment, comparePdf == null || showOld, comparePdf == null || showNew);
        bool isUnderWay = view == _viewBeingDrawn;
        if (!isUnderWay) StopPageRender();
        if (isUnderWay || view == _shownView) // zoomed in past the sharpest page image, say: only the part in view changes
        {
            _ = RenderSharpPatch();
            return;
        }
        _viewBeingDrawn = view;
        int version = _renderVersion;
        var cancel = _renderCancel.Token;
        var doc = _doc;
        await RenderSharpPatch(); // first: it is the part in view, and much smaller than the page
        await _renderGate.WaitAsync();
        try
        {
            if (version != _renderVersion) return; // a newer render was asked for while this one waited: skip it
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (pixels, width, height) = await Task.Run(() => comparePdf == null
                ? pdf.Render(pageIndex, scale, hairlines: hairlines, cancel: cancel)
                : RenderOverlay(pdf, comparePdf, pageIndex, scale, alignment, showOld, showNew, cancel));
            if (version != _renderVersion) return; // a newer render was requested meanwhile
            _slowPage = watch.Elapsed > SlowRender ? (doc, pageIndex) : null;
            // scale is pixels per point, so 72 × scale is the bitmap's DPI: it then shows at exactly the page size,
            // and at the current zoom each bitmap pixel lands on one screen pixel.
            double bitmapDpi = 72 * scale;
            PageImage.Source = BitmapSource.Create(width, height, bitmapDpi, bitmapDpi, PixelFormats.Bgra32, null, pixels, width * 4);
            _shownView = view;
            if (isWholePageSharp) StopSharpPatch(); // it stood in for this
            if (comparePdf != null && pageIndex >= comparePdf.PageCount) NoticeStatus.Text = NotInOldRevision(pageIndex);
        }
        catch (OperationCanceledException)
        {
            // Another page, zoom or change is being drawn instead.
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not render page {pageIndex + 1}.\n\n{ex.Message}", "PurpleStreamPDF");
        }
        finally
        {
            if (version == _renderVersion) _viewBeingDrawn = null;
            _renderGate.Release();
        }
    }

    /// <summary>Drops the page render under way or waiting, if any.</summary>
    void StopPageRender()
    {
        _renderVersion++;
        _viewBeingDrawn = null;
        _renderCancel.Cancel();
        _renderCancel = new();
    }

    void ClearPageImage()
    {
        StopPageRender();
        _shownView = null;
        PageImage.Source = null;
    }

    /// <summary>Takes the sharp patch away and drops the one being drawn.</summary>
    void StopSharpPatch()
    {
        _sharpVersion++;
        _sharpCancel.Cancel();
        ClearSharpPatch();
    }

    /// <summary>
    /// Takes the sharp patch away, margin too: an empty image still takes up its margin, so a patch's margin left over from a
    /// big sheet zoomed in kept the page that size, the next page drawn small in the top-left of a much bigger white sheet.
    /// </summary>
    void ClearSharpPatch()
    {
        SharpPatch.Source = null;
        SharpPatch.Margin = default;
    }

    /// <summary>
    /// Zoomed in past what the page image can hold (<see cref="MaxPixels"/>), or while a page that takes long is being drawn:
    /// draws the part of the page in view, and a margin round it, at the full zoom over the page image. Otherwise, or for
    /// another page or file, the patch goes. Done once the patch is there or not needed any more.
    /// </summary>
    async Task RenderSharpPatch()
    {
        int version = ++_sharpVersion;
        _sharpCancel.Cancel(); // the one under way is for a view already left
        _sharpCancel = new();
        var cancel = _sharpCancel.Token;
        if (!SharpZoomMenuItem.IsChecked || _doc is not { ComparePdf: null } doc || CurrentPageIndex < 0) // switched off; the compare overlay is drawn whole
        {
            ClearSharpPatch();
            return;
        }
        var pdf = doc.Pdf;
        int pageIndex = CurrentPageIndex;
        bool hairlines = !LineWeightsMenuItem.IsChecked;
        if (_sharpPatchOf != (pdf, pageIndex, hairlines)) ClearSharpPatch(); // it shows something else: never leave it over this page
        var page = doc.Loaded.Pages[pageIndex];
        double scale = DipPerPoint * Zoom.ScaleX * VisualTreeHelper.GetDpi(this).DpiScaleX;
        bool isWholePageSharp = scale <= Math.Sqrt(MaxPixels / (page.ViewWidth * page.ViewHeight));
        if ((isWholePageSharp && (_viewBeingDrawn == null || _slowPage != (doc, pageIndex))) || Scroller.ViewportWidth <= 0)
        {
            ClearSharpPatch(); // the page image is sharp at this zoom
            return;
        }
        // The view in the page image's own units (points × DipPerPoint), a quarter of it more on each side so a short scroll stays sharp.
        var view = PageImage.TransformToAncestor(Scroller).Inverse?.TransformBounds(new Rect(0, 0, Scroller.ViewportWidth, Scroller.ViewportHeight));
        if (view is not { } inView) return;
        inView.Inflate(inView.Width / 4, inView.Height / 4);
        inView.Intersect(new Rect(0, 0, page.ViewWidth * DipPerPoint, page.ViewHeight * DipPerPoint));
        if (inView.IsEmpty) return;
        double pixelsPerUnit = scale / DipPerPoint;
        int left = (int)Math.Floor(inView.Left * pixelsPerUnit), top = (int)Math.Floor(inView.Top * pixelsPerUnit);
        var area = new PixelArea(left, top, (int)Math.Ceiling(inView.Right * pixelsPerUnit) - left, (int)Math.Ceiling(inView.Bottom * pixelsPerUnit) - top);
        double areaPixels = (double)area.Width * area.Height;
        if (area.Width <= 0 || area.Height <= 0 || areaPixels > MaxPixels) return;
        if (isWholePageSharp && areaPixels > page.ViewWidth * page.ViewHeight * scale * scale / 2) return; // most of the page is in view: drawing it is as quick
        try
        {
            var (pixels, width, height) = await Task.Run(() => pdf.Render(pageIndex, scale, hairlines: hairlines, area: area, cancel: cancel));
            if (version != _sharpVersion) return; // the view moved on meanwhile
            double bitmapDpi = 72 * scale; // as the page image: one bitmap pixel on one screen pixel
            SharpPatch.Source = BitmapSource.Create(width, height, bitmapDpi, bitmapDpi, PixelFormats.Bgra32, null, pixels, width * 4);
            SharpPatch.Margin = new Thickness(left / pixelsPerUnit, top / pixelsPerUnit, 0, 0);
            _sharpPatchOf = (pdf, pageIndex, hairlines);
        }
        catch (Exception)
        {
            // Only sharper: the page image still shows the page, and reports render errors itself.
        }
    }

    // ---- Compare revisions --------------------------------------------------------------------

    /// <summary>Renders the new and old revision of a page and mixes them. Safe to run off the UI thread.</summary>
    static (byte[] BgraPixels, int Width, int Height) RenderOverlay(PdfRenderer newPdf, PdfRenderer oldPdf, int pageIndex, double scale,
        PageAlignment alignment, bool showOld, bool showNew, CancellationToken cancel = default)
    {
        var (pixels, width, height) = OverlayCompare.Render(newPdf, oldPdf, pageIndex, scale, alignment, showOld, showNew, cancel);
        return (pixels, width, height);
    }

    static string NotInOldRevision(int pageIndex) => $"The old revision has no page {pageIndex + 1}: everything on this page shows as new";

    /// <summary>A page's overlay as a PNG for <see cref="OverlayExport"/>. Safe to run off the UI thread.</summary>
    static OverlayPage RenderOverlayPage(PdfRenderer newPdf, PdfRenderer oldPdf, PageGeometry page, int pageIndex,
        PageAlignment alignment, bool showOld, bool showNew)
    {
        // 150 dpi on the drawing's own sheet size is 300 dpi when an A1 is printed on A3.
        var (pixels, width, height) = RenderOverlay(newPdf, oldPdf, pageIndex, ScaleForDpi(page, 150), alignment, showOld, showNew);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var png = new MemoryStream();
        encoder.Save(png);
        return new OverlayPage(png.ToArray(), page.ViewWidth, page.ViewHeight, pageIndex + 1);
    }

    /// <summary>Pixels per point for a fixed resolution, independent of the zoom, within the render size cap.</summary>
    static double ScaleForDpi(PageGeometry page, double dpi) =>
        Math.Min(dpi / 72, Math.Sqrt(MaxPixels / (page.ViewWidth * page.ViewHeight)));

    void UpdateMarkupLayerVisibility() =>
        // Hidden, not collapsed, while comparing: the canvas still gives page coordinates for aligning and zooming.
        MarkupLayer.Visibility = _doc?.ComparePdf == null || (_doc.ShowMarkupsWhileComparing && _alignPoints == null) ? Visibility.Visible : Visibility.Hidden;

    void OnCompare(object sender, RoutedEventArgs e)
    {
        if (_doc == null) return;
        var dialog = new OpenFileDialog
        {
            Title = "Choose the old revision to compare with",
            Filter = "PDF files (*.pdf)|*.pdf",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath),
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _doc.ComparePdf = new PdfRenderer(File.ReadAllBytes(dialog.FileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {Path.GetFileName(dialog.FileName)}.\n\n{ex.Message}", "PurpleStreamPDF",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        MarkupLayer.FinishTextEditing();
        EndAlign();
        _doc.Alignment = PageAlignment.None;
        _doc.CompareFileName = Path.GetFileName(dialog.FileName);
        CompareLegend.Text = _doc.CompareLegendText = $"Red: {_doc.CompareFileName}   Blue: {Path.GetFileName(_doc.FilePath)}";
        CompareControls.Visibility = Visibility.Visible;
        _doc.ShowMarkupsWhileComparing = false; // markups belong to one revision, not the comparison
        MarkupLayer.Tool = MarkupTool.Select; // drops the selection, so the colour picker (for auto-clouds) can't restyle a hidden markup
        SelectTool.IsChecked = true;
        UpdateEditingState();
        UpdateMarkupLayerVisibility();
        RenderPage();
    }

    /// <summary>
    /// While comparing, the page shows the overlay rather than the drawing, so the markup tools are off until the
    /// comparison is accepted (Accept) or dropped (Stop compare). Colour and line weight stay on: auto-clouds use them.
    /// </summary>
    void UpdateEditingState()
    {
        bool comparing = _doc?.ComparePdf != null;
        MarkupLayer.IsEnabled = !comparing && !IsViewOnly;
        foreach (var tool in MainToolBar.Items.OfType<RadioButton>().Concat(ToolsBar.Items.OfType<RadioButton>())) tool.IsEnabled = !comparing;
        LineStartPicker.IsEnabled = LineEndPicker.IsEnabled = FontSizePicker.IsEnabled = ScaleButton.IsEnabled = RescaleDashesButton.IsEnabled = CalibrateButton.IsEnabled = CompareMenuItem.IsEnabled = !comparing;
        RotateClockwiseButton.IsEnabled = RotateCounterClockwiseButton.IsEnabled = Rotate180Button.IsEnabled = OverlapsButton.IsEnabled = PlaceSheetButton.IsEnabled = !comparing && !IsViewOnly;
        UpdateCadTools();
    }

    /// <summary>
    /// Carries on in the comparison: the overlay of every page becomes the open document, in memory, with the drawing's
    /// markups (auto-clouds included), their layers and scales carried over, so it can be marked up like any drawing. Nothing is
    /// written until Save As (or Export, for the overlay alone).
    /// </summary>
    async void OnAcceptCompare(object sender, RoutedEventArgs e)
    {
        if (_doc?.ComparePdf is not { } comparePdf || _doc.Pdf is not { } pdf || _doc.Loaded is not { } loaded || CurrentPageIndex < 0) return;
        MarkupLayer.FinishTextEditing();
        EndAlign();
        string newFileName = Path.GetFileName(_doc.FilePath), oldFileName = _doc.CompareFileName;
        string suggestedPath = Path.Combine(Path.GetDirectoryName(_doc.FilePath)!,
            $"{Path.GetFileNameWithoutExtension(newFileName)} vs {Path.GetFileNameWithoutExtension(oldFileName)} overlay.pdf");
        var pages = loaded.Pages;
        var alignment = _doc.Alignment;
        bool showOld = CompareView.SelectedIndex != 2, showNew = CompareView.SelectedIndex != 1;
        LoadedPdf overlay;
        PdfRenderer renderer;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            (overlay, renderer) = await Task.Run(() =>
            {
                var bytes = OverlayExport.Create(
                    pages.Select((page, pageIndex) => RenderOverlayPage(pdf, comparePdf, page, pageIndex, alignment, showOld, showNew)).ToList(),
                    oldFileName, newFileName);
                return (MarkupFile.Load(bytes), new PdfRenderer(bytes));
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not make the overlay.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (!ReferenceEquals(loaded, _doc?.Loaded) || _doc?.ComparePdf == null) return; // the user moved on meanwhile

        OverlayExport.CarryOver(loaded, overlay);
        // The drawing's unsaved markups now live on the overlay, which counts as unsaved until Save As, so nothing is lost.
        // The overlay takes the drawing's place in its tab.
        var overlayDoc = new DocumentTab(overlay, renderer, suggestedPath, isOnlyInMemory: true) { PageIndex = CurrentPageIndex, Tab = _doc.Tab };
        overlayDoc.Tab.Tag = overlayDoc;
        ShowDocument(overlayDoc);
    }

    void OnStopCompare(object sender, RoutedEventArgs e) => StopCompare();

    void StopCompare()
    {
        if (_doc?.ComparePdf == null) return;
        EndAlign();
        _doc.ComparePdf = null;
        _doc.Alignment = PageAlignment.None;
        CompareControls.Visibility = Visibility.Collapsed;
        UpdateEditingState();
        UpdateMarkupLayerVisibility();
        RenderPage();
    }

    void OnCompareViewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_doc?.ComparePdf != null) RenderPage();
    }

    void OnAlign(object sender, RoutedEventArgs e)
    {
        if (_doc?.ComparePdf == null) return;
        if (CurrentPageIndex >= _doc.ComparePdf.PageCount)
        {
            NoticeStatus.Text = $"The old revision has no page {CurrentPageIndex + 1} to align with: align on another page";
            return;
        }
        _doc.Alignment = PageAlignment.None; // pick on the revisions as exported
        _alignPoints = [];
        Scroller.Cursor = Cursors.Cross;
        UpdateMarkupLayerVisibility();
        ShowAlignStep();
    }

    /// <summary>Shows the revision to click on next and says which point.</summary>
    void ShowAlignStep()
    {
        if (_alignPoints == null) return;
        bool onOld = _alignPoints.Count < 2;
        CompareLegend.Text = $"Click point {_alignPoints.Count % 2 + 1} of 2 on the {(onOld ? "OLD" : "NEW")} revision{(onOld ? "" : " (the same spot)")}. Zoom in for precision; Esc cancels";
        int view = onOld ? 1 : 2;
        if (CompareView.SelectedIndex != view) CompareView.SelectedIndex = view; // re-renders
        else RenderPage();
    }

    void AddAlignPoint(Point pointOnPage)
    {
        if (_alignPoints == null || _doc == null) return;
        _alignPoints.Add(pointOnPage);
        if (_alignPoints.Count % 2 == 0 && (_alignPoints[^1] - _alignPoints[^2]).Length < 20)
        {
            _alignPoints.RemoveAt(_alignPoints.Count - 1);
            MessageBox.Show(this, "The two points are too close together to line up the sheets. Pick a second point further away, ideally across the sheet.", "PurpleStreamPDF");
            return;
        }
        if (_alignPoints.Count < 4)
        {
            ShowAlignStep();
            return;
        }
        var points = _alignPoints.Select(point => (point.X, point.Y)).ToList();
        var alignment = PageAlignment.FromPoints(old1: points[0], old2: points[1], new1: points[2], new2: points[3]);
        EndAlign();
        _doc.Alignment = alignment;
        CompareLegend.Text = $"{_doc.CompareLegendText}   (aligned: scale {alignment.Scale:0.###}, moved {alignment.OffsetX:0.#}, {alignment.OffsetY:0.#} pt)";
        if (CompareView.SelectedIndex != 0) CompareView.SelectedIndex = 0; // re-renders
        else RenderPage();
    }

    void EndAlign()
    {
        if (_alignPoints == null) return;
        _alignPoints = null;
        Scroller.Cursor = null;
        CompareLegend.Text = _doc?.CompareLegendText ?? "";
        UpdateMarkupLayerVisibility();
    }

    async void OnAutoCloud(object sender, RoutedEventArgs e)
    {
        if (_doc?.ComparePdf is not { } comparePdf || _doc.Pdf is not { } pdf || _doc.Loaded is not { } loaded || CurrentPageIndex < 0) return;
        if (IsViewOnly)
        {
            MessageBox.Show(this, "This file opened view only, so markups can't be added to it.", "PurpleStreamPDF");
            return;
        }
        EndAlign();
        int pageIndex = CurrentPageIndex;
        if (pageIndex >= comparePdf.PageCount)
        {
            NoticeStatus.Text = NotInOldRevision(pageIndex); // no use clouding all of it
            return;
        }
        var page = loaded.Pages[pageIndex];
        var alignment = _doc.Alignment;
        // A fixed resolution, so the clouds don't depend on the zoom. 150 dpi catches a changed digit in 2.5 mm text; 100 dpi missed it.
        double scale = ScaleForDpi(page, 150);
        List<ViewRect> changedAreas;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            changedAreas = await Task.Run(() =>
            {
                var (pixels, width, height) = RenderOverlay(pdf, comparePdf, pageIndex, scale, alignment, showOld: true, showNew: true);
                return ChangeFinder.FindChangedAreas(new PageBitmap(pixels, width, height), scale);
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not look for changes.\n\n{ex.Message}", "PurpleStreamPDF");
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (!ReferenceEquals(loaded, _doc?.Loaded) || pageIndex != CurrentPageIndex || _doc?.ComparePdf == null) return; // the user moved on meanwhile
        if (changedAreas.Count == 0)
        {
            MessageBox.Show(this, $"No changes found on page {pageIndex + 1}.", "PurpleStreamPDF");
            return;
        }
        var markups = loaded.MarkupsByPage[pageIndex];
        foreach (var area in changedAreas)
            markups.Add(new CloudMarkup
            {
                Vertices = area.Corners().Select(page.ToPdf).ToList(),
                Color = _settings.DiffCloud.Color,
                LineWidth = _settings.DiffCloud.LineWidth,
                Style = _settings.DiffCloud.Outline,
            });
        MarkupLayer.ShowPage(page, markups);
        LoadToolData(); // ShowPage drops the page text and line work
        _doc.History.Commit(pageIndex); // all clouds of one click are one undo step
        UpdateUndoState();
        _doc.ShowMarkupsWhileComparing = true;
        UpdateMarkupLayerVisibility();
        CompareLegend.Text = _doc.CompareLegendText + $"   Added {changedAreas.Count} cloud{(changedAreas.Count == 1 ? "" : "s")}";
    }

    /// <summary>Boxes the text on this page that lines or fills run through.</summary>
    async void OnFindOverlaps(object sender, RoutedEventArgs e)
    {
        if (_doc?.Pdf is not { } pdf || _doc.Loaded is not { } loaded || CurrentPageIndex < 0 || _doc.ComparePdf != null || IsViewOnly) return;
        MarkupLayer.FinishTextEditing();
        int pageIndex = CurrentPageIndex;
        var page = loaded.Pages[pageIndex];
        double scale = ScaleForDpi(page, 150); // like auto-cloud: enough pixels for 2.5 mm text
        PageText text;
        List<ViewRect> overlaps;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            (text, overlaps) = await Task.Run(() =>
            {
                var pageText = pdf.GetText(pageIndex);
                if (pageText.IsEmpty) return (pageText, new List<ViewRect>());
                var (withText, withoutText) = pdf.RenderWithAndWithoutText(pageIndex, scale);
                return (pageText, OverlapFinder.FindOverlaps(pageText, withText, withoutText, scale));
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not check the text.\n\n{ex.Message}", "PurpleStreamPDF");
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (!ReferenceEquals(loaded, _doc?.Loaded) || pageIndex != CurrentPageIndex) return; // the user moved on meanwhile
        if (text.IsEmpty)
        {
            MessageBox.Show(this, $"Page {pageIndex + 1} has no text PurpleStreamPDF can read (it may be drawn as lines), so overlaps can't be checked.", "PurpleStreamPDF");
            return;
        }
        if (overlaps.Count == 0)
        {
            MessageBox.Show(this, $"No text overlaps found on page {pageIndex + 1}.", "PurpleStreamPDF");
            return;
        }
        // The finder pads each area to join a word's letters: take that back off, so the box sits as close as the spelling's.
        AddQaBoxes(pageIndex, overlaps.Select(area => area.Inflate(-OverlapFinder.Padding)));
        NoticeStatus.Text = $"Boxed {overlaps.Count} text overlap{(overlaps.Count == 1 ? "" : "s")}: delete any you don't need, undo them all, or Tools ▸ Clear QA markers";
    }

    /// <summary>QA boxes, in the style set in Settings, round these areas of the current page (tight round what was found), as one undo step.</summary>
    void AddQaBoxes(int pageIndex, IEnumerable<ViewRect> areas)
    {
        var page = _doc!.Loaded!.Pages[pageIndex];
        var style = _settings.QaBox;
        foreach (var area in areas)
        {
            var edge = area.Inflate(style.Margin);
            _doc.Loaded.MarkupsByPage[pageIndex].Add(new RectangleMarkup
            {
                Corner1 = page.ToPdf(new ViewPoint(edge.Left, edge.Top)),
                Corner2 = page.ToPdf(new ViewPoint(edge.Right, edge.Bottom)),
                Color = style.Color,
                LineWidth = style.LineWidth,
                Subject = RectangleMarkup.QaSubject,
            });
        }
        CommitPages([pageIndex]);
    }

    /// <summary>Removes the QA boxes from every page of the document, as one undo step.</summary>
    void OnClearQaMarkers(object sender, RoutedEventArgs e)
    {
        if (_doc?.Loaded is not { } loaded || !CanEditMarkups) return;
        MarkupLayer.FinishTextEditing();
        int removed = 0;
        var pages = new List<int>();
        foreach (var (pageIndex, markups) in loaded.MarkupsByPage)
            if (markups.RemoveAll(RectangleMarkup.IsQaMarker) is > 0 and var count)
            {
                removed += count;
                pages.Add(pageIndex);
            }
        if (removed == 0)
        {
            NoticeStatus.Text = "No QA markers in this document";
            return;
        }
        CommitPages(pages);
        NoticeStatus.Text = $"Removed {removed} QA marker{(removed == 1 ? "" : "s")} from {pages.Count} page{(pages.Count == 1 ? "" : "s")}";
    }

    void OnSettings(object sender, RoutedEventArgs e) => ShowSettings(null);

    /// <summary>Settings, opened on the tab with this header (null for the first).</summary>
    void ShowSettings(string? tab)
    {
        bool ok = new SettingsWindow(_settings, _symbolGroups, tab) { Owner = this }.ShowDialog() == true;
        ReloadShortcutsIfChanged(); // also on Cancel: Open file lets the user edit it from there
        if (!ok) return;
        _settings.Save();
        UpdateToolPalette();
        ShowSymbols(); // the switch or the folders may have changed
        UpdateAssistantConnection();
        ReadSnapKinds(); // Snap to grid is on the Grid tab too
        ApplyGridStyle();
    }

    /// <summary>Boxes the words on this page that the Windows spell checker doesn't know.</summary>
    async void OnCheckSpelling(object sender, RoutedEventArgs e)
    {
        if (_doc?.Pdf is not { } pdf || _doc.Loaded is not { } loaded || CurrentPageIndex < 0 || _doc.ComparePdf != null || IsViewOnly) return;
        MarkupLayer.FinishTextEditing();
        int pageIndex = CurrentPageIndex;
        List<(string Word, ViewRect Box)> misspelt;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var text = await Task.Run(() => pdf.GetText(pageIndex));
            if (text.IsEmpty)
            {
                MessageBox.Show(this, $"Page {pageIndex + 1} has no text PurpleStreamPDF can read (it may be drawn as lines), so its spelling can't be checked.", "PurpleStreamPDF");
                return;
            }
            if (WindowsSpellChecker.Create() is not { } checker)
            {
                MessageBox.Show(this, "Windows has no spell checker for your language. Add one under Settings ▸ Time & language ▸ Language & region.", "PurpleStreamPDF");
                return;
            }
            misspelt = SpellingFinder.FindMisspelt(text, checker.IsSpeltRight); // on this thread: the checker is a COM object made here
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not check the spelling.\n\n{ex.Message}", "PurpleStreamPDF");
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (!ReferenceEquals(loaded, _doc?.Loaded) || pageIndex != CurrentPageIndex) return; // the user moved on meanwhile
        if (misspelt.Count == 0)
        {
            MessageBox.Show(this, $"No spelling mistakes found on page {pageIndex + 1}.", "PurpleStreamPDF");
            return;
        }
        AddQaBoxes(pageIndex, misspelt.Select(found => found.Box));
        var words = misspelt.Select(found => found.Word).Distinct().ToList();
        NoticeStatus.Text = $"Boxed {misspelt.Count} word{(misspelt.Count == 1 ? "" : "s")} not in the dictionary: "
            + string.Join(", ", words.Take(8)) + (words.Count > 8 ? "…" : "") + ". Delete any that are right, or undo them all";
    }

    async void OnExportOverlay(object sender, RoutedEventArgs e)
    {
        if (_doc?.ComparePdf is not { } comparePdf || _doc.Pdf is not { } pdf || _doc.Loaded is not { } loaded || CurrentPageIndex < 0) return;
        int pageIndex = CurrentPageIndex;
        string newFileName = Path.GetFileName(_doc.FilePath), oldFileName = _doc.CompareFileName;
        var dialog = new SaveFileDialog
        {
            Title = "Save the overlay as a PDF",
            Filter = "PDF files (*.pdf)|*.pdf",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath),
            FileName = $"{Path.GetFileNameWithoutExtension(newFileName)} vs {Path.GetFileNameWithoutExtension(oldFileName)} overlay p{pageIndex + 1}.pdf",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        var page = loaded.Pages[pageIndex];
        var alignment = _doc.Alignment;
        bool showOld = CompareView.SelectedIndex != 2, showNew = CompareView.SelectedIndex != 1;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            await Task.Run(() => OverlayExport.Save(dialog.FileName,
                [RenderOverlayPage(pdf, comparePdf, page, pageIndex, alignment, showOld, showNew)], oldFileName, newFileName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not export the overlay.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        // Printing goes through the PDF viewer: it already knows the printers, paper sizes and fit-to-page.
        if (MessageBox.Show(this, $"Saved {Path.GetFileName(dialog.FileName)}.\n\nOpen it now, to print?", "PurpleStreamPDF",
                MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });
    }

    // ---- Selection, copy and paste ------------------------------------------------------------

    void OnSelectAll(object sender, RoutedEventArgs e) => SelectAll();

    void OnMarkupProperties(object sender, RoutedEventArgs e) => ShowMarkupProperties();

    /// <summary>What the selected markup is, who drew it and when, and who last changed it.</summary>
    void ShowMarkupProperties()
    {
        if (MarkupLayer.SelectedMarkup is not { } markup)
        {
            MessageBox.Show(this, "Select one markup first.", "Properties");
            return;
        }
        string kind = markup.GetType().Name.Replace("Markup", "") switch
        {
            "Text" when markup is TextMarkup { Leaders.Count: > 0, HasBorder: false } => "Tag",
            "Text" when markup is TextMarkup { Leaders.Count: > 0 } => "Text with leader",
            "Cloud" when markup is CloudMarkup { TextPosition: not null } => "Callout",
            var name when name.StartsWith("Cad") => $"CAD {name[3..].ToLowerInvariant()}",
            var name => name,
        };
        static string When(DateTime? time) => time?.ToString("g", CultureInfo.CurrentCulture) ?? "not known";
        var lines = new List<string> { $"Type: {kind}" };
        if (markup is CadMarkup cad && CadGeometry.Size(cad) is var (length, area))
        {
            double mmPerPoint = CurrentMmPerPoint;
            lines.Add($"Length: {DrawingScale.FormatLength(length * mmPerPoint)} at {DrawingScale.Describe(mmPerPoint)}");
            if (area is { } squarePoints) lines.Add($"Area: {DrawingScale.FormatArea(squarePoints * mmPerPoint * mmPerPoint)}");
        }
        if (markup.Subject != null) lines.Add($"Subject: {markup.Subject}");
        lines.Add($"Drawn by: {markup.Author ?? "not known"}");
        lines.Add($"Drawn: {When(markup.Created)}");
        if (markup.ModifiedBy != null || markup.Modified != null && markup.Modified != markup.Created)
            lines.Add($"Last changed: {When(markup.Modified)}, by {markup.ModifiedBy ?? "not known"}");
        if (!markup.IsUnchangedFromFile && markup.FileBounds != null) lines.Add("Changed since the file was opened");
        MessageBox.Show(this, string.Join(Environment.NewLine, lines), "Properties");
    }

    void OnCopy(object sender, RoutedEventArgs e) => Copy();

    void OnPaste(object sender, RoutedEventArgs e) => Paste(inPlace: false);

    void OnPasteInPlace(object sender, RoutedEventArgs e) => Paste(inPlace: true);

    void OnDelete(object sender, RoutedEventArgs e) => DeleteSelection();

    bool CanEditMarkups => _doc != null && CurrentPageIndex >= 0 && _doc.ComparePdf == null && !IsViewOnly;

    /// <summary>Every markup on the page; when they already are, every markup in the document.</summary>
    void SelectAll()
    {
        if (_doc?.Loaded is not { } loaded || !CanEditMarkups) return;
        MarkupLayer.FinishTextEditing();
        bool wholeDocument = MarkupLayer.IsAllSelected || loaded.MarkupsByPage[CurrentPageIndex].Count == 0;
        if (MarkupLayer.Tool != MarkupTool.Select) SelectTool.IsChecked = true; // OnToolChecked switches the tool
        MarkupLayer.SelectAll();
        int count = loaded.MarkupsByPage.Values.Sum(markups => markups.Count);
        if (!wholeDocument || count == 0) return;
        _documentSelected = true;
        NoticeStatus.Text = $"All {count} markups in the document selected: Delete removes them, Copy copies them. Esc to clear";
    }

    void Copy()
    {
        if (_doc?.Loaded is not { } loaded || CurrentPageIndex < 0) return;
        MarkupLayer.FinishTextEditing();
        try
        {
            Clipboard.SetDataObject(new DataObject("PurpleStreamPDF.Markups", "")); // Ctrl+V then pastes these, not an image copied earlier
        }
        catch (System.Runtime.InteropServices.ExternalException) { } // another app holds the clipboard: the markups still paste
        IEnumerable<(int PageIndex, IReadOnlyList<Markup> Markups)> pages = _documentSelected
            ? loaded.MarkupsByPage.Select(page => (page.Key, (IReadOnlyList<Markup>)page.Value))
            : [(CurrentPageIndex, MarkupLayer.Selection)];
        var copied = pages.SelectMany(page => page.Markups.Select(markup => (loaded.Pages[page.PageIndex], page.PageIndex, markup.CopyMapped(point => point)))).ToList();
        if (copied.Count == 0) return;
        _clipboard = copied;
        if (!_documentSelected) NoticeStatus.Text = $"Copied {copied.Count} markup{(copied.Count == 1 ? "" : "s")}";
    }

    /// <summary>
    /// Pastes the copied markups onto this page, centred on the cursor (or a little off the originals when the cursor
    /// isn't on the page). In place, they keep their spot on the sheet; markups copied from several pages go back onto
    /// pages with those numbers, as when copying every markup from one revision to the next.
    /// </summary>
    void Paste(bool inPlace)
    {
        if (!inPlace && PasteSheet()) return;
        if (_doc?.Loaded is not { } loaded || !CanEditMarkups || _clipboard.Count == 0) return;
        MarkupLayer.FinishTextEditing();
        bool toOwnPages = inPlace && _clipboard.Select(copy => copy.PageIndex).Distinct().Count() > 1;
        double moveX = 0, moveY = 0; // in view points
        if (!inPlace)
        {
            var points = new List<ViewPoint>();
            foreach (var (page, _, markup) in _clipboard) markup.Clone().Map(point => { points.Add(page.ToView(point)); return point; });
            var box = ViewRect.Around(points);
            var center = new ViewPoint((box.Left + box.Right) / 2, (box.Top + box.Bottom) / 2);
            var target = MarkupLayer.MousePosition ?? new ViewPoint(center.X + 20, center.Y + 20);
            (moveX, moveY) = (target.X - center.X, target.Y - center.Y);
        }
        var pasted = new List<(int PageIndex, Markup Markup)>();
        foreach (var (page, pageIndex, markup) in _clipboard)
        {
            int targetIndex = toOwnPages ? pageIndex : CurrentPageIndex;
            if (targetIndex >= loaded.Pages.Count) continue; // this document has fewer pages
            var targetPage = loaded.Pages[targetIndex];
            var copy = markup.CopyMapped(point =>
            {
                var onSheet = page.ToView(point);
                return targetPage.ToPdf(new ViewPoint(onSheet.X + moveX, onSheet.Y + moveY));
            });
            loaded.MarkupsByPage[targetIndex].Add(copy);
            pasted.Add((targetIndex, copy));
        }
        CommitPages(pasted.Select(item => item.PageIndex));
        if (MarkupLayer.Tool != MarkupTool.Select) SelectTool.IsChecked = true;
        MarkupLayer.Select(pasted.Where(item => item.PageIndex == CurrentPageIndex).Select(item => item.Markup));
    }

    // ---- Placed sheets ---------------------------------------------------------------------------

    static readonly string[] SheetImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];

    static bool IsSheetFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is var extension && (extension == ".pdf" || SheetImageExtensions.Contains(extension));

    void OnPlaceSheet(object sender, RoutedEventArgs e)
    {
        if (!CanEditMarkups) return;
        var dialog = new OpenFileDialog
        {
            Title = "Place a PDF page or an image on this page",
            Filter = "PDF or image|*.pdf;" + string.Join(";", SheetImageExtensions.Select(extension => "*" + extension)) + "|All files|*.*",
            InitialDirectory = _doc != null ? Path.GetDirectoryName(_doc.FilePath) : _settings.LastFolder,
        };
        if (dialog.ShowDialog(this) == true) PlaceSheetFile(dialog.FileName, at: null);
    }

    /// <summary>Ctrl+V with an image, or a PDF or image file copied in Explorer, on the clipboard: places it. False if there is none.</summary>
    bool PasteSheet()
    {
        if (!CanEditMarkups) return false;
        try
        {
            if (Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string>().FirstOrDefault(IsSheetFile) is { } file)
            {
                PlaceSheetFile(file, MarkupLayer.MousePosition);
                return true;
            }
            if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image)
            {
                PlaceSheet(() => PlacedSheet.FromImage(ToPng(image)), isPdf: false, MarkupLayer.MousePosition, "the copied image");
                return true;
            }
        }
        catch (System.Runtime.InteropServices.ExternalException) { } // the clipboard is busy: paste markups as usual
        return false;
    }

    void PlaceSheetFile(string path, ViewPoint? at)
    {
        string name = Path.GetFileName(path);
        if (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            PlaceSheet(() => PlacedSheet.FromImage(ToPng(BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(path)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad))),
                isPdf: false, at, name);
            return;
        }
        byte[] pdf;
        int pageCount;
        try
        {
            pdf = File.ReadAllBytes(path);
            pageCount = new PdfRenderer(pdf).PageCount;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {name}.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int pageNumber = 1;
        if (pageCount > 1)
        {
            if (AskForPageNumber(name, pageCount) is not { } chosen) return;
            pageNumber = chosen;
        }
        PlaceSheet(() => PlacedSheet.FromPdfPage(pdf, pageNumber - 1), isPdf: true, at, pageCount > 1 ? $"page {pageNumber} of {name}" : name);
    }

    /// <summary>
    /// Places the sheet <paramref name="makeSource"/> makes. A PDF page goes at its own size in the same spot on the sheet,
    /// so a drawing from the same set lines up near enough to finish with Align; an image goes at the cursor. Either shrinks to fit the page.
    /// </summary>
    void PlaceSheet(Func<byte[]> makeSource, bool isPdf, ViewPoint? at, string name)
    {
        if (_doc?.Loaded is not { } loaded || !CanEditMarkups) return;
        var page = loaded.Pages[CurrentPageIndex];
        PlacedSheetMarkup sheet;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var source = makeSource();
            var (width, height) = new PdfRenderer(source).PageSize(0);
            double scale = Math.Min(1, Math.Min(page.ViewWidth / width, page.ViewHeight / height) * (isPdf ? 1 : 0.8));
            var center = at ?? new ViewPoint(page.ViewWidth / 2, page.ViewHeight / 2);
            var topLeft = isPdf && scale == 1 ? new ViewPoint(0, 0) : new ViewPoint(center.X - width * scale / 2, center.Y - height * scale / 2);
            sheet = PlacedSheet.Create(source, topLeft, page, scale);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not place {name}.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        MarkupLayer.FinishTextEditing();
        if (MarkupLayer.Tool != MarkupTool.Select) SelectTool.IsChecked = true; // OnToolChecked switches the tool
        MarkupLayer.PlaceSheet(sheet);
        NoticeStatus.Text = $"Placed {name}. Set its opacity, colour, clip and alignment in the bar above; drag it to move it, a corner to resize it. Accept when done";
    }

    static byte[] ToPng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Which page of a PDF to place, 1 to <paramref name="pageCount"/>. Null if cancelled.</summary>
    int? AskForPageNumber(string name, int pageCount)
    {
        var box = new TextBox { Text = "1", MinWidth = 80 };
        var ok = new Button { Content = "Place", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), Style = TryFindResource("AccentButtonStyle") as Style };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 4, 12, 4) };
        var dialog = new Window
        {
            Title = "Place PDF", Owner = this, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = $"{name} has {pageCount} pages. Which one?", Margin = new Thickness(0, 0, 0, 8) },
                    box,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { ok, cancel } },
                },
            },
        };
        int pageNumber = 0;
        ok.Click += (_, _) =>
        {
            if (int.TryParse(box.Text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out pageNumber) && pageNumber >= 1 && pageNumber <= pageCount) dialog.DialogResult = true;
            else MessageBox.Show(dialog, $"Type a page number from 1 to {pageCount}.", "Place PDF");
        };
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true ? pageNumber : null;
    }

    bool _showingSheet; // while the bar shows the selected sheet's settings, its controls' change events aren't edits
    bool _sheetOpacityDragged; // the slider moved under the mouse: one undo step when it's let go

    void ShowSheetControls()
    {
        var sheet = CanEditMarkups ? MarkupLayer.SelectedSheet : null;
        SheetControls.Visibility = sheet != null ? Visibility.Visible : Visibility.Collapsed;
        if (sheet == null) return;
        _showingSheet = true;
        SheetOpacity.Value = Math.Round(sheet.Opacity * 100);
        SheetTint.IsChecked = sheet.Tinted;
        SheetShowAll.IsEnabled = sheet.IsClipped;
        _showingSheet = false;
    }

    void OnSheetOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SheetOpacityText == null) return; // fires while the window is still loading
        SheetOpacityText.Text = $"{e.NewValue:0} %";
        if (_showingSheet) return;
        _sheetOpacityDragged = Mouse.LeftButton == MouseButtonState.Pressed;
        MarkupLayer.SetSheetOpacity(e.NewValue / 100, commit: !_sheetOpacityDragged); // keys: one undo step each
    }

    void OnSheetOpacityReleased(object sender, MouseButtonEventArgs e)
    {
        if (!_sheetOpacityDragged) return;
        _sheetOpacityDragged = false;
        MarkupLayer.SetSheetOpacity(SheetOpacity.Value / 100, commit: true);
    }

    void OnSheetTint(object sender, RoutedEventArgs e)
    {
        if (!_showingSheet) MarkupLayer.SetSheetTinted(SheetTint.IsChecked == true);
    }

    void OnSheetClip(object sender, RoutedEventArgs e) => MarkupLayer.StartSheetClip(text => NoticeStatus.Text = text);

    void OnSheetShowAll(object sender, RoutedEventArgs e) => MarkupLayer.ShowWholeSheet();

    void OnSheetAccept(object sender, RoutedEventArgs e) => MarkupLayer.Select([]);

    async void OnSheetAlign(object sender, RoutedEventArgs e)
    {
        if (MarkupLayer.SelectedSheet is not { } sheet || _doc?.Loaded is not { } loaded || CurrentPageIndex < 0) return;
        var page = loaded.Pages[CurrentPageIndex];
        SnapIndex? sheetLines = null;
        Mouse.OverrideCursor = Cursors.AppStarting;
        try
        {
            sheetLines = await Task.Run(() => new SnapIndex(PlacedSheet.Lines(sheet, page)));
        }
        catch (Exception ex)
        {
            NoticeStatus.Text = $"Couldn't read the sheet's lines, so clicks on it won't snap: {ex.Message}";
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (MarkupLayer.SelectedSheet != sheet) return; // the user moved on meanwhile
        MarkupLayer.StartSheetAlign(sheetLines, text => NoticeStatus.Text = text);
        LoadLineWork(); // the second two clicks snap to the drawing
    }

    void DeleteSelection()
    {
        if (_doc?.Loaded is not { } loaded || !CanEditMarkups) return;
        if (!_documentSelected)
        {
            MarkupLayer.HandleKey(Key.Delete);
            return;
        }
        var pages = loaded.MarkupsByPage.Where(page => page.Value.Count > 0).Select(page => page.Key).ToList();
        foreach (int pageIndex in pages) loaded.MarkupsByPage[pageIndex].Clear();
        CommitPages(pages);
    }

    /// <summary>After markups changed on these pages outside the markup layer: one undo step, and the current page shown again.</summary>
    void CommitPages(IEnumerable<int> pageIndexes)
    {
        var pages = pageIndexes.Distinct().OrderBy(pageIndex => pageIndex != CurrentPageIndex).ToList(); // this page first: undo stays on it
        if (_doc?.Loaded is not { } loaded || pages.Count == 0) return;
        _doc.History.Commit(pages);
        UpdateUndoState();
        MarkupLayer.ShowPage(loaded.Pages[CurrentPageIndex], loaded.MarkupsByPage[CurrentPageIndex]);
        LoadToolData(); // ShowPage drops the page text and line work
        HideChangedFileMarkups(); // deleted file markups must leave the page image too
    }

    // ---- Export PNG ---------------------------------------------------------------------------

    /// <summary>Saves the page in view, with its markups as shown (unsaved ones included), as a PNG at 300 dpi on paper, less for sheets too big for that.</summary>
    void OnExportPng(object sender, RoutedEventArgs e)
    {
        if (_doc?.Loaded is not { } loaded || _doc.Pdf is not { } shownPdf || CurrentPageIndex < 0) return;
        MarkupLayer.FinishTextEditing();
        int pageIndex = CurrentPageIndex;
        var dialog = new SaveFileDialog
        {
            Title = $"Export page {pageIndex + 1} as PNG",
            Filter = "PNG picture (*.png)|*.png",
            FileName = $"{Path.GetFileNameWithoutExtension(_doc.FilePath)} page {pageIndex + 1}.png",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // The page image leaves out markups not saved yet: render from a copy saved with them.
            var pdf = IsViewOnly ? shownPdf : new PdfRenderer(MarkupFile.ShownToBytes(loaded));
            var page = loaded.Pages[pageIndex];
            // 100 million pixels (400 MB) at most: 300 dpi up to A1, about 250 dpi on A0.
            double scale = Math.Min(300.0 / 72, Math.Sqrt(100_000_000 / (page.ViewWidth * page.ViewHeight)));
            double dpi = scale * 72;
            // As an area the whole page is drawn on white, not see-through.
            var (pixels, width, height) = pdf.Render(pageIndex, scale, area: new PixelArea(0, 0, (int)(page.ViewWidth * scale), (int)(page.ViewHeight * scale)));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, dpi, dpi, PixelFormats.Bgra32, null, pixels, width * 4)));
            // Write next to the target and swap at the end, so a failed export never damages an existing file.
            string temporaryPath = dialog.FileName + ".saving";
            try
            {
                using (var stream = File.Create(temporaryPath)) encoder.Save(stream);
                File.Move(temporaryPath, dialog.FileName, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
            NoticeStatus.Text = $"Exported page {pageIndex + 1} to {Path.GetFileName(dialog.FileName)}: {width} × {height} pixels, {dpi:0} dpi";
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"Could not export page {pageIndex + 1} as PNG.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    // ---- Print --------------------------------------------------------------------------------

    void OnPrint(object sender, RoutedEventArgs e) => Print();

    /// <summary>Prints the drawing with its markups as shown, unsaved ones included, each sheet fitted (and turned if that fits better) to the paper.</summary>
    void Print()
    {
        if (_doc?.Loaded is not { } loaded || _doc.Pdf is not { } shownPdf || CurrentPageIndex < 0) return;
        MarkupLayer.FinishTextEditing();
        int pageCount = loaded.Pages.Count;
        var dialog = new PrintDialog { UserPageRangeEnabled = true, CurrentPageEnabled = true, MinPage = 1, MaxPage = (uint)pageCount };
        if (dialog.ShowDialog() != true) return;
        List<int> pageIndexes = dialog.PageRangeSelection switch
        {
            PageRangeSelection.CurrentPage => [CurrentPageIndex],
            PageRangeSelection.UserPages => Enumerable.Range(0, pageCount).Where(pageIndex => pageIndex + 1 >= dialog.PageRange.PageFrom && pageIndex + 1 <= dialog.PageRange.PageTo).ToList(),
            _ => Enumerable.Range(0, pageCount).ToList(),
        };
        var paper = new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight);
        var document = new System.Windows.Documents.FixedDocument();
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // The page image leaves out markups not saved yet: print from a copy with them.
            var pdf = IsViewOnly ? shownPdf : new PdfRenderer(MarkupFile.ShownToBytes(loaded));
            foreach (int pageIndex in pageIndexes)
            {
                var page = loaded.Pages[pageIndex];
                bool turn = page.ViewWidth > page.ViewHeight != paper.Width > paper.Height; // a landscape sheet on portrait paper
                double fit = Math.Min(paper.Width / ((turn ? page.ViewHeight : page.ViewWidth) * DipPerPoint),
                    paper.Height / ((turn ? page.ViewWidth : page.ViewHeight) * DipPerPoint));
                // shortcut: every page is rendered up front at 150 dpi on paper and held until printing ends, so a long set takes a lot of memory; render on demand in a DocumentPaginator if that bites.
                double scale = Math.Min(fit * DipPerPoint * 150 / 96, Math.Sqrt(MaxPixels / (page.ViewWidth * page.ViewHeight)));
                var (pixels, pixelWidth, pixelHeight) = pdf.Render(pageIndex, scale);
                var bitmap = BitmapSource.Create(pixelWidth, pixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, pixelWidth * 4);
                bitmap.Freeze();
                var image = new Image
                {
                    Source = bitmap, Stretch = Stretch.Fill,
                    Width = page.ViewWidth * DipPerPoint * fit, Height = page.ViewHeight * DipPerPoint * fit,
                    LayoutTransform = turn ? new RotateTransform(90) : Transform.Identity,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                var sheet = new System.Windows.Documents.FixedPage { Width = paper.Width, Height = paper.Height };
                sheet.Children.Add(new Grid { Width = paper.Width, Height = paper.Height, Children = { image } });
                sheet.Measure(paper);
                sheet.Arrange(new Rect(paper));
                document.Pages.Add(new System.Windows.Documents.PageContent { Child = sheet });
            }
            Mouse.OverrideCursor = null;
            if (!ShowPrintPreview(document)) return;
            Mouse.OverrideCursor = Cursors.Wait;
            dialog.PrintDocument(document.DocumentPaginator, Path.GetFileName(_doc.FilePath));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not print.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    /// <summary>Shows the pages as they will come out on the paper picked. True to print them.</summary>
    bool ShowPrintPreview(System.Windows.Documents.FixedDocument document)
    {
        var viewer = new DocumentViewer { Document = document };
        var print = new Button { Content = "Print", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), Style = TryFindResource("AccentButtonStyle") as Style };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(12, 4, 12, 4) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16), Children = { print, cancel } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var dialog = new Window
        {
            Title = $"Print preview - {document.Pages.Count} {(document.Pages.Count == 1 ? "page" : "pages")}", Owner = this,
            Width = Math.Min(1000, ActualWidth * 0.9), Height = Math.Min(900, ActualHeight * 0.9),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new DockPanel { Children = { buttons, viewer } },
        };
        print.Click += (_, _) => dialog.DialogResult = true;
        // The viewer's own print button would open a new print window and lose the printer and paper picked: it prints from here instead.
        viewer.CommandBindings.Add(new CommandBinding(ApplicationCommands.Print, (_, _) => dialog.DialogResult = true));
        dialog.Loaded += (_, _) => viewer.FitToMaxPagesAcross(1);
        return dialog.ShowDialog() == true;
    }

    // ---- Markup toolbar -----------------------------------------------------------------------

    void OnToolMenu(object sender, RoutedEventArgs e)
    {
        var button = (RadioButton)FindName((string)((FrameworkElement)sender).Tag);
        if (button.IsChecked == true) OnToolChecked(button, e); // picked again: starts over
        else button.IsChecked = true;
    }

    void OnToolChecked(object sender, RoutedEventArgs e)
    {
        if (MarkupLayer == null) return; // fires while the window is still loading
        var tool = Enum.Parse<MarkupTool>((string)((FrameworkElement)sender).Tag);
        if (tool != MarkupTool.Select) _transformAfterSelect = null; // drawing instead: the waiting command is dropped
        RememberToolStyle(); // the tool being left keeps its own colour and style
        MarkupLayer.CurrentSubject = null; // a plain tool; a template sets its own after this
        if (MarkupCanvas.IsCadTool(tool) && !CadLayerMenuItem.IsChecked)
        {
            CadLayerMenuItem.IsChecked = true;
            MarkupLayer.ShowCadLayer = true;
        }
        MarkupLayer.Tool = tool;
        ShowCadInput(tool); // also the hint in the status bar
        LoadToolData();
        if (MarkupLayer.Tool == MarkupTool.Highlight)
            ColorPicker.SelectedItem = ColorPicker.Items.Cast<FrameworkElement>().First(item => (string)item.Tag == HighlightMarkup.DefaultColor);
        // A rectangle starts as an outline, a mask as a white box; the fill picker changes either.
        if (MarkupLayer.Tool is MarkupTool.Rectangle or MarkupTool.Mask)
            PickFill(MarkupLayer.Tool == MarkupTool.Mask ? RectangleMarkup.MaskFill : null);
        // Lines start solid, not in the callout's dashes.
        if (MarkupLayer.Tool is MarkupTool.Line or MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle)
            SelectByTag(LineStylePicker, tag => tag == nameof(AreaLineStyle.Solid));
        // A cloud first opens red and bold; after that in the colour and weight it was last left in.
        if (MarkupLayer.Tool == MarkupTool.Cloud && !_settings.ToolStyles.ContainsKey(nameof(MarkupTool.Cloud)))
            ApplyPickerStyles(new() { ["ColorPicker"] = "#E53935", ["LineWidthPicker"] = "2" });
        RestoreToolStyle(); // the style it was last left in, over those starting ones
        // A cloud is a callout without a tag that always starts clouded, whatever it was left in; it can still change.
        if (MarkupLayer.Tool == MarkupTool.Cloud) SelectByTag(LineStylePicker, tag => tag == nameof(AreaLineStyle.Cloud));
        UpdateFontPicker();
        LineStylePicker.IsEnabled = MarkupLayer.Tool != MarkupTool.Tag; // a tag points at a spot, so it has no outline
    }

    void OnShapeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer == null || ShapePicker.SelectedItem is not FrameworkElement { Tag: string shape }) return;
        // An oval and a circle are both a circle shape: a circle's box is kept square while drawing.
        MarkupLayer.ApplyShape(shape is "Oval" ? AreaShape.Circle : Enum.Parse<AreaShape>(shape), round: shape == "Circle");
        if (IsLoaded) ShowCadInput(MarkupLayer.Tool); // the hint follows the shape
    }

    void OnLineStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer != null && LineStylePicker.SelectedItem is FrameworkElement { Tag: string style }) MarkupLayer.ApplyLineStyle(Enum.Parse<AreaLineStyle>(style));
    }

    void OnStyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer == null) return; // fires while the window is still loading
        if (sender == ColorPicker && ColorPicker.SelectedItem == CustomColorItem)
        {
            var previous = e.RemovedItems.Count > 0 ? e.RemovedItems[0]! : ColorPicker.Items[0];
            Dispatcher.BeginInvoke(() => PickCustomColor(ColorPicker, CustomColorItem, MarkupLayer.CurrentColor, previous)); // after the drop-down has closed
            return;
        }
        if (((ComboBox)sender).SelectedItem is not FrameworkElement { Tag: string value }) return;
        if (sender == ColorPicker) MarkupLayer.ApplyColor(value);
        else if (sender == LineWidthPicker) MarkupLayer.ApplyLineWidth(double.Parse(value, CultureInfo.InvariantCulture));
        else if (sender == FontSizePicker) MarkupLayer.ApplyFontSize(double.Parse(value, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Shows the selected markup's style in the pickers. Applying a markup's own value back to it changes nothing,
    /// so this only updates the style for new markups. A value the picker doesn't list (another viewer's colour) leaves it as it is.
    /// </summary>
    void ShowSelectedMarkupStyle() => ShowMarkupStyle(MarkupLayer.SelectedMarkup);

    void ShowMarkupStyle(Markup? markup)
    {
        if (markup == null) return;
        if (markup is CadHatchMarkup filledHatch) PickFill(filledHatch.Color);
        else SelectByTag(ColorPicker, tag => string.Equals(tag, markup.Color, StringComparison.OrdinalIgnoreCase));
        SelectPoints(LineWidthPicker, markup.LineWidth);
        double? fontSize = markup switch
        {
            TextMarkup text => text.FontSize, CloudMarkup { TextPosition: not null } cloud => cloud.FontSize, _ => null,
        };
        if (fontSize is { } size) SelectPoints(FontSizePicker, size);
        LineEnding? ending = markup switch
        {
            TextMarkup { Leaders.Count: > 0 } tag => tag.Ending, LineMarkup line => line.Ending, CloudMarkup { TextPosition: not null } cloud => cloud.Ending,
            CadDimensionMarkup dimension => dimension.Ending, _ => null,
        };
        AreaLineStyle? lineStyle = markup switch
        {
            CloudMarkup area => area.Style, LineMarkup line => line.Style, CadLineMarkup line => line.Style,
            TextMarkup { HasBorder: true } boxed => boxed.BorderStyle, // a box without one leaves the picker, so new clouds keep theirs
            _ => null,
        };
        if (lineStyle is { } style) SelectByTag(LineStylePicker, tag => tag == style.ToString());
        if (markup is CadHatchMarkup hatch)
        {
            SelectByTag(HatchPicker, tag => tag == hatch.Pattern.ToString());
            PickHatchScale(hatch.Spacing / CadHatchMarkup.DefaultSpacing);
        }
        if (markup is IFillable { CanFill: true } shape)
        {
            PickFill(shape.FillColor);
            if (shape.FillColor != null)
            {
                SelectByTag(HatchPicker, tag => tag == shape.FillPattern.ToString());
                PickHatchScale(shape.FillScale);
            }
        }
        if (FillOpacityOf(markup) is { } opacity) PickFillOpacity(opacity);
        if (MarkupCanvas.TakesFont(markup)) FontPicker.SelectedItem = markup.Font ?? TextLayout.ScreenFontFamily;
        if (ending is { } end) SelectByTag(LineEndPicker, tag => tag == end.ToString());
        if (markup is LineMarkup { StartEnding: var tail }) SelectByTag(LineStartPicker, tag => tag == tail.ToString());
        if (StyleMatch.AlignOf(markup) is { } align) (align switch { TextAlign.Right => AlignRightButton, TextAlign.Center => AlignCenterButton, _ => AlignLeftButton }).IsChecked = true;
        if (StyleMatch.VerticalAlignOf(markup) is { } verticalAlign)
            (verticalAlign switch { TextVerticalAlign.Bottom => AlignBottomButton, TextVerticalAlign.Middle => AlignMiddleButton, _ => AlignTopButton }).IsChecked = true;
    }

    /// <summary>
    /// Selects a size in the line weight or text size picker, adding it in order if the list lacks it (typed, or a
    /// markup's own), so it takes effect and saves with templates like the listed ones.
    /// </summary>
    static void SelectPoints(ComboBox picker, double points)
    {
        static double Of(ComboBoxItem item) => double.Parse((string)item.Tag, CultureInfo.InvariantCulture);
        var items = picker.Items.Cast<ComboBoxItem>().ToList();
        var item = items.FirstOrDefault(listed => Of(listed) == points);
        if (item == null)
        {
            string tag = points.ToString(CultureInfo.InvariantCulture);
            item = new ComboBoxItem { Content = $"{tag} pt", Tag = tag };
            picker.Items.Insert(items.Count(listed => Of(listed) < points), item);
        }
        picker.SelectedItem = item;
        picker.Text = (string)item.Content; // what was typed ("1,5", "1.50") reads as the list does
    }

    /// <summary>Enter takes the size typed in the line weight, text size, fill opacity or hatch scale picker; Esc puts back the one picked.</summary>
    void OnPointsPickerKey(object sender, KeyEventArgs e)
    {
        var picker = (ComboBox)sender;
        if (e.Key == Key.Enter) TakeTypedPoints(picker);
        else if (e.Key == Key.Escape) picker.Text = (picker.SelectedItem as ComboBoxItem)?.Content as string ?? "";
        else return;
        e.Handled = true;
        Focus(); // out of the box, so letters are shortcuts again
    }

    void OnPointsPickerLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        var picker = (ComboBox)sender;
        if (!picker.IsKeyboardFocusWithin) TakeTypedPoints(picker);
    }

    /// <summary>A size typed as "1.5", "1,5" or "1.5 pt", within reason; anything else puts back the one picked.</summary>
    void TakeTypedPoints(ComboBox picker)
    {
        var current = (picker.SelectedItem as ComboBoxItem)?.Content as string ?? "";
        if (picker.Text == current) return;
        if (picker == FillOpacityPicker)
        {
            string percent = picker.Text.Replace("%", "").Trim().Replace(',', '.');
            if (double.TryParse(percent, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value >= 1 && value <= 100)
                PickFillOpacity(Math.Round(value) / 100);
            else
            {
                picker.Text = current;
                NoticeStatus.Text = "Fill opacity: type a percentage from 1 to 100";
            }
            return;
        }
        if (picker == HatchScalePicker)
        {
            string factor = picker.Text.Replace("×", "").Replace("x", "", StringComparison.OrdinalIgnoreCase).Trim().Replace(',', '.');
            if (double.TryParse(factor, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value >= 0.1 && value <= 20)
                PickHatchScale(value);
            else
            {
                picker.Text = current;
                NoticeStatus.Text = "Hatch scale: type a factor from 0.1 to 20, 1 as the pattern goes";
            }
            return;
        }
        var (min, max) = picker == LineWidthPicker ? (0.1, 20.0) : (2.0, 200.0);
        string typed = picker.Text.Replace("pt", "", StringComparison.OrdinalIgnoreCase).Trim().Replace(',', '.');
        if (double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out double points) && points >= min && points <= max)
            SelectPoints(picker, Math.Round(points, 2));
        else
        {
            picker.Text = current;
            NoticeStatus.Text = $"{(picker == LineWidthPicker ? "Line weight" : "Text size")}: type a size from {min} to {max} pt";
        }
    }

    void OnFontChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer != null && FontPicker.SelectedItem is string font) MarkupLayer.ApplyFont(font);
    }

    /// <summary>The font picker is on for the tools that write text or measurements, and while one is selected.</summary>
    void UpdateFontPicker() =>
        FontPicker.IsEnabled = MarkupLayer.Tool is MarkupTool.Text or MarkupTool.Callout or MarkupTool.Tag or MarkupTool.Measure
            || MarkupLayer.Selection.Any(MarkupCanvas.TakesFont);

    /// <summary>The fill picker's colours: between Company / Standard colours and Custom….</summary>
    List<ComboBoxItem> FillColorItems => [.. FillPicker.Items.OfType<ComboBoxItem>().Skip(FillPicker.Items.IndexOf(FillSetItem) + 1).TakeWhile(item => item != CustomFillItem)];

    List<ComboBoxItem> _standardFills = []; // the picker's own colours, kept while the company's are listed
    bool _switchingFills; // the fill picker's colours are being swapped: what it selects meanwhile changes nothing

    static readonly string CompanyColoursPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PurpleStreamPDF", "company-colours.txt");

    /// <summary>
    /// Lists the company's colours in the fill picker, read afresh from company-colours.txt (written with the material key's
    /// colours if missing), or the picker's own again. No fill and Custom… stay; the fill in use stays picked.
    /// </summary>
    void ShowFillSet(bool company)
    {
        List<ComboBoxItem> colors = _standardFills;
        if (company)
        {
            try
            {
                if (!File.Exists(CompanyColoursPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CompanyColoursPath)!);
                    File.WriteAllText(CompanyColoursPath, CompanyColours.DefaultText);
                }
                colors = [.. CompanyColours.Parse(File.ReadAllText(CompanyColoursPath)).Select(color => new ComboBoxItem { Tag = color.Hex, Content = ColorSwatch(color.Hex, color.Name) })];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                NoticeStatus.Text = $"Company colours can't be read: {ex.Message}";
                PickCurrentFill(); // the colours listed stay
                return;
            }
            if (colors.Count == 0) NoticeStatus.Text = $"No colours in {CompanyColoursPath}: one per line, #RRGGBB then its name";
        }
        _switchingFills = true;
        foreach (var item in FillColorItems) FillPicker.Items.Remove(item);
        foreach (var item in colors) FillPicker.Items.Insert(FillPicker.Items.IndexOf(CustomFillItem), item);
        _switchingFills = false;
        (FillSetItem.Content, FillSetItem.Tag) = company ? ("Standard colours", "Standard") : ("Company colours", "Company");
        FillSetItem.ToolTip = company ? $"Back to the standard fill colours. The company's are in {CompanyColoursPath}" : $"List the company's fill colours, from {CompanyColoursPath} (edit it to change them)";
        PickCurrentFill();
        _settings.ShowCompanyFills = company;
        _settings.Save();

        void PickCurrentFill()
        {
            _switchingFills = true;
            FillPicker.SelectedItem = MarkupLayer.CurrentFill is { } fill ? ColorItem(FillPicker, CustomFillItem, fill) : FillPicker.Items[0];
            _switchingFills = false;
        }
    }

    void OnFillChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer == null || _switchingFills) return; // fires while the window is still loading
        if (FillPicker.SelectedItem == FillSetItem)
        {
            Dispatcher.BeginInvoke(() =>
            {
                ShowFillSet(company: (string)FillSetItem.Tag == "Company");
                FillPicker.IsDropDownOpen = true; // open on the colours just listed
            });
            return;
        }
        if (FillPicker.SelectedItem == CustomFillItem)
        {
            var previous = e.RemovedItems.Count > 0 ? e.RemovedItems[0]! : FillPicker.Items[0];
            Dispatcher.BeginInvoke(() => PickCustomColor(FillPicker, CustomFillItem, MarkupLayer.CurrentFill ?? RectangleMarkup.MaskFill, previous));
            return;
        }
        if (FillPicker.SelectedItem is FrameworkElement { Tag: string fill }) MarkupLayer.ApplyFill(fill == "None" ? null : fill);
    }

    void OnFillOpacityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer != null && FillOpacityPicker.SelectedItem is FrameworkElement { Tag: string percent })
            MarkupLayer.ApplyFillOpacity(double.Parse(percent, CultureInfo.InvariantCulture) / 100);
    }

    /// <summary>The opacity of a markup's fill or hatch, or null if it has none.</summary>
    static double? FillOpacityOf(Markup markup) => markup switch
    {
        CadHatchMarkup hatch => hatch.FillOpacity,
        IFillable { CanFill: true, FillColor: not null } shape => shape.FillOpacity,
        _ => null,
    };

    static string Percent(double opacity) => Math.Round(opacity * 100).ToString(CultureInfo.InvariantCulture);

    /// <summary>Shows an opacity in its picker, adding it in order if the list lacks it (a markup's own).</summary>
    void PickFillOpacity(double opacity)
    {
        string tag = Percent(opacity);
        var items = FillOpacityPicker.Items.Cast<ComboBoxItem>().ToList();
        var item = items.FirstOrDefault(listed => (string)listed.Tag == tag);
        if (item == null)
        {
            item = new ComboBoxItem { Content = $"{tag}%", Tag = tag };
            FillOpacityPicker.Items.Insert(items.Count(listed => double.Parse((string)listed.Tag, CultureInfo.InvariantCulture) > opacity * 100), item);
        }
        FillOpacityPicker.SelectedItem = item;
        FillOpacityPicker.Text = (string)item.Content;
    }

    void OnHatchScaleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer != null && HatchScalePicker.SelectedItem is FrameworkElement { Tag: string factor })
            MarkupLayer.ApplyHatchScale(double.Parse(factor, CultureInfo.InvariantCulture));
    }

    /// <summary>Shows a hatch scale in its picker, adding it in order if the list lacks it (a hatch's own, or one typed).</summary>
    void PickHatchScale(double scale)
    {
        // The tag keeps the scale exactly, so showing a hatch's own (a symbol's, say) changes nothing when it gets picked.
        static double Of(ComboBoxItem item) => double.Parse((string)item.Tag, CultureInfo.InvariantCulture);
        var items = HatchScalePicker.Items.Cast<ComboBoxItem>().ToList();
        var item = items.FirstOrDefault(listed => Math.Abs(Of(listed) - scale) < 1e-9);
        if (item == null)
        {
            item = new ComboBoxItem { Content = $"×{Math.Round(scale, 2).ToString(CultureInfo.InvariantCulture)}", Tag = scale.ToString("R", CultureInfo.InvariantCulture) };
            HatchScalePicker.Items.Insert(items.Count(listed => Of(listed) < scale), item);
        }
        HatchScalePicker.SelectedItem = item;
        HatchScalePicker.Text = (string)item.Content;
    }

    void OnHatchPatternChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer == null || _switchingHatches) return;
        if (HatchPicker.SelectedItem == HatchSetItem)
        {
            var previous = e.RemovedItems.Count > 0 ? e.RemovedItems[0]! : HatchPicker.Items[0];
            Dispatcher.BeginInvoke(() =>
            {
                ShowHatchSet(ansi: (string)HatchSetItem.Tag == "Ansi");
                _switchingHatches = true;
                HatchPicker.SelectedItem = previous; // the pattern in use stays picked
                _switchingHatches = false;
                HatchPicker.IsDropDownOpen = true; // open on the patterns just listed
            });
            return;
        }
        if (HatchPicker.SelectedItem is FrameworkElement { Tag: string pattern }) MarkupLayer.ApplyHatchPattern(Enum.Parse<HatchPattern>(pattern));
    }

    bool _switchingHatches; // the hatch picker is going back to the pattern in use: that changes nothing

    /// <summary>Lists the ANSI patterns in the hatch picker in place of hatch and crosshatch, or those again. Solid fill stays.</summary>
    void ShowHatchSet(bool ansi)
    {
        foreach (var item in HatchPicker.Items.OfType<ComboBoxItem>().Where(item => item != HatchSetItem && (string)item.Tag != "Solid"))
            item.Visibility = ((string)item.Tag).StartsWith("Ansi") == ansi ? Visibility.Visible : Visibility.Collapsed; // a hidden one still shows when picked
        (HatchSetItem.Content, HatchSetItem.Tag) = ansi ? ("Standard hatching", "Standard") : ("ANSI hatching", "Ansi");
        HatchSetItem.ToolTip = ansi ? "Back to hatch and crosshatch" : "List the basic ANSI hatch patterns, ANSI31 to ANSI38";
        _settings.ShowAnsiHatches = ansi;
        _settings.Save();
    }

    /// <summary>A small picture of a hatch pattern, drawn as it hatches, with its name.</summary>
    StackPanel HatchSwatch(HatchPattern pattern, string name)
    {
        // Hatched at a third of its size in a 20 x 14 box, upside down as the screen counts y.
        var strokes = CadGeometry.HatchStrokes([new(2.5, 2.5), new(17.5, 2.5), new(17.5, 11.5), new(2.5, 11.5)], pattern, CadHatchMarkup.DefaultSpacing / 3);
        string Point(PdfPoint point) => string.Create(CultureInfo.InvariantCulture, $"{point.X:0.##},{14 - point.Y:0.##}");
        var data = "M2.5,2.5 H17.5 V11.5 H2.5 Z" + string.Concat(strokes.Select(stroke => $" M{Point(stroke.A)} L{Point(stroke.B)}"));
        var swatch = new StackPanel { Orientation = Orientation.Horizontal };
        swatch.Children.Add(new Grid { Width = 20, Height = 14, Margin = new Thickness(0, 0, 6, 0), Children = { new System.Windows.Shapes.Path { Style = (Style)FindResource("IconLine"), Data = Geometry.Parse(data) } } });
        swatch.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        return swatch;
    }

    void OnLineStartChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer != null && LineStartPicker.SelectedItem is FrameworkElement { Tag: string ending }) MarkupLayer.ApplyStartEnding(Enum.Parse<LineEnding>(ending));
    }

    void OnLineEndChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkupLayer != null && LineEndPicker.SelectedItem is FrameworkElement { Tag: string ending }) MarkupLayer.ApplyEnding(Enum.Parse<LineEnding>(ending));
    }

    /// <summary>Asks for any colour and adds it to <paramref name="picker"/> (once). Cancel goes back to <paramref name="previous"/>.</summary>
    static void PickCustomColor(ComboBox picker, ComboBoxItem customItem, string current, object previous)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.ColorTranslator.FromHtml(current) };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            picker.SelectedItem = previous;
            return;
        }
        picker.SelectedItem = ColorItem(picker, customItem, $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}"); // the picker's SelectionChanged applies it
    }

    /// <summary>The picker's item for a colour, added (once) in front of <paramref name="customItem"/> if it isn't listed.</summary>
    static ComboBoxItem ColorItem(ComboBox picker, ComboBoxItem customItem, string hex)
    {
        var item = picker.Items.OfType<ComboBoxItem>().FirstOrDefault(item => string.Equals(item.Tag as string, hex, StringComparison.OrdinalIgnoreCase));
        if (item == null)
        {
            item = new ComboBoxItem { Tag = hex, Content = ColorSwatch(hex, hex) };
            picker.Items.Insert(picker.Items.IndexOf(customItem), item);
        }
        return item;
    }

    static StackPanel ColorSwatch(string hex, string name) => new()
    {
        Orientation = Orientation.Horizontal,
        Children =
        {
            new Border
            {
                Width = 14, Height = 14, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)new BrushConverter().ConvertFromString(hex)!, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            },
            new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    /// <summary>Shows <paramref name="hex"/> (null: No fill) in the fill picker, added if the colours listed don't have it.</summary>
    void PickFill(string? hex) => FillPicker.SelectedItem = hex is null or "None" ? FillPicker.Items[0] : ColorItem(FillPicker, CustomFillItem, hex);

    static void SelectByTag(ComboBox picker, Func<string, bool> matches)
    {
        if (picker.Items.Cast<FrameworkElement>().FirstOrDefault(item => matches((string)item.Tag)) is { } item) picker.SelectedItem = item;
    }

    // ---- Zoom and pan -------------------------------------------------------------------------

    void SetZoom(double zoom)
    {
        _isFitted = false;
        zoom = Math.Clamp(zoom, 0.05, 32);
        Zoom.ScaleX = Zoom.ScaleY = zoom;
        MarkupLayer.ScreenUnitsPerPoint = GridLayer.ScreenUnitsPerPoint = zoom * DipPerPoint;
        if (!ZoomBox.IsKeyboardFocused) ShowZoom();
        _rerenderTimer.Stop();
        _rerenderTimer.Start();
    }

    void FitPage()
    {
        if (_doc == null || CurrentPageIndex < 0) return;
        var page = _doc.Loaded.Pages[CurrentPageIndex];
        UpdateLayout();
        // The whole of the scroll area, not its viewport: that is less the scroll bars a fitted page doesn't need.
        // Round the page go its margin (20 each side) and border (1, up to 1.5 when rounded to whole pixels), or it would still scroll by a pixel or two.
        const double around = 2 * (20 + 2);
        SetZoom(Math.Min((Scroller.ActualWidth - around) / (page.ViewWidth * DipPerPoint), (Scroller.ActualHeight - around) / (page.ViewHeight * DipPerPoint)));
        _isFitted = true;
    }

    void OnFit(object sender, RoutedEventArgs e) => FitPage();

    string ZoomText => $"{Zoom.ScaleX * 100:0}";

    void ShowZoom() => ZoomBox.Text = ZoomText;

    void OnZoomBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape) ShowZoom(); // LostKeyboardFocus then applies the unchanged value
        Focus();
        e.Handled = true;
    }

    void OnZoomBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ZoomBox.Text == ZoomText) return; // left as it was: the zoom itself isn't a whole percentage
        bool isPercentage = double.TryParse(ZoomBox.Text.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.CurrentCulture, out double percent);
        if (_doc != null && isPercentage && percent > 0) SetZoom(percent / 100);
        else ShowZoom();
    }

    /// <summary>Cursor position on the sheet as it's shown, in mm from the bottom-left corner.</summary>
    void ShowCursorPosition(MouseEventArgs e)
    {
        const double MmPerPoint = 25.4 / 72;
        if (_doc == null || CurrentPageIndex < 0 || StartPanel.Visibility == Visibility.Visible) return;
        var page = _doc.Loaded.Pages[CurrentPageIndex];
        var position = e.GetPosition(MarkupLayer); // canvas units are view points
        bool isOnSheet = position.X >= 0 && position.Y >= 0 && position.X <= page.ViewWidth && position.Y <= page.ViewHeight;
        CursorStatus.Text = isOnSheet ? $"x {position.X * MmPerPoint:0} mm   y {(page.ViewHeight - position.Y) * MmPerPoint:0} mm" : "";
    }

    void OnScrollerMouseLeave(object sender, MouseEventArgs e) => CursorStatus.Text = "";

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_doc == null) return;
        e.Handled = true;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            WheelToPage(CurrentPageIndex + (e.Delta > 0 ? -1 : 1));
            return;
        }
        // Keep the drawing point under the cursor fixed while zooming.
        var mouseInViewport = e.GetPosition(Scroller);
        var pointOnPage = e.GetPosition(MarkupLayer); // the canvas always covers the whole page, even before the first render
        SetZoom(Zoom.ScaleX * (e.Delta > 0 ? 1.2 : 1 / 1.2));
        Scroller.UpdateLayout();
        var pointAfterZoom = MarkupLayer.TranslatePoint(pointOnPage, Scroller);
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + pointAfterZoom.X - mouseInViewport.X);
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + pointAfterZoom.Y - mouseInViewport.Y);
    }

    /// <summary>
    /// Ctrl+wheel: the next or previous page. Zoom and scroll stay, so a page of the same size shows the same spot;
    /// a page of another size is fitted in the window.
    /// </summary>
    void WheelToPage(int pageIndex)
    {
        if (_doc == null || CurrentPageIndex < 0) return;
        var pages = _doc.Loaded.Pages;
        var from = pages[CurrentPageIndex];
        GoToPage(pageIndex);
        var to = pages[CurrentPageIndex];
        if (Math.Abs(to.ViewWidth - from.ViewWidth) > 1 || Math.Abs(to.ViewHeight - from.ViewHeight) > 1) FitPage();
    }

    void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _alignPoints != null && PageImage.IsMouseOver)
        {
            AddAlignPoint(e.GetPosition(MarkupLayer)); // canvas units are view points
            e.Handled = true;
            return;
        }
        if (e.ChangedButton != MouseButton.Middle) return;
        if (e.ClickCount == 2)
        {
            FitPage(); // double-click the wheel to see the whole page
            e.Handled = true;
            return;
        }
        _panPreviousPosition = e.GetPosition(Scroller);
        Scroller.CaptureMouse();
        e.Handled = true;
    }

    void OnMouseMove(object sender, MouseEventArgs e)
    {
        ShowCursorPosition(e);
        if (_panPreviousPosition is not { } previousPosition) return;
        var currentPosition = e.GetPosition(Scroller);
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset - (currentPosition.X - previousPosition.X));
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset - (currentPosition.Y - previousPosition.Y));
        _panPreviousPosition = currentPosition;
    }

    void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _panPreviousPosition == null) return;
        _panPreviousPosition = null;
        Scroller.ReleaseMouseCapture();
    }

    /// <summary>Windows took the mouse mid-pan (Alt+Tab, a pop-up): stop, or the page follows the mouse with no button held.</summary>
    void OnScrollerLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (e.OriginalSource == Scroller) _panPreviousPosition = null; // not the canvas's capture, bubbling up
    }
}
