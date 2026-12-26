using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// Editing the pages from the page list's right-click menu: insert a blank sheet or another PDF's pages, replace pages with another PDF's, change their paper size, delete, export, move. Each saves the
/// markups into a copy of the file, changes its pages and shows that copy in the tab; Save writes it over the file.
/// </summary>
public partial class MainWindow
{
    /// <summary>The pages picked in the page list.</summary>
    HashSet<int> PickedPages() => PageList.SelectedItems.Cast<PageThumbnail>().Select(thumbnail => thumbnail.Number - 1).ToHashSet();

    void OnPageMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A right-click on a page that isn't picked picks just that page, as in Explorer.
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(PageList, source) is ListBoxItem { IsSelected: false } item)
            PageList.SelectedItem = item.DataContext;
        var picked = PickedPages();
        if (_doc == null || picked.Count == 0)
        {
            e.Handled = true; // no menu
            return;
        }
        int count = _doc.Thumbnails.Count;
        bool canEdit = CanEditMarkups; // not while comparing, nor for a file that can only be viewed
        bool Moves(int[] order) => canEdit && !order.SequenceEqual(Enumerable.Range(0, count));
        InsertPageItem.IsEnabled = InsertFromPdfItem.IsEnabled = ReplacePagesItem.IsEnabled = PaperSizeItem.IsEnabled = ExportPagesItem.IsEnabled = canEdit;
        ReplacePagesItem.Header = picked.Count == 1 ? "_Replace with PDF…" : $"_Replace {picked.Count} Pages with PDF…";
        DeletePagesItem.IsEnabled = canEdit && picked.Count < count; // a PDF needs a page
        DeletePagesItem.Header = picked.Count == 1 ? "_Delete" : $"_Delete {picked.Count} Pages";
        MovePagesUpItem.IsEnabled = Moves(PageOrder.Up(count, picked));
        MovePagesDownItem.IsEnabled = Moves(PageOrder.Down(count, picked));
        MovePagesToTopItem.IsEnabled = Moves(PageOrder.ToTop(count, picked));
        MovePagesToEndItem.IsEnabled = Moves(PageOrder.ToEnd(count, picked));
    }

    void OnInsertPage(object sender, RoutedEventArgs e)
    {
        int at = PickedPages().DefaultIfEmpty(CurrentPageIndex).Max() + 1;
        if (AskForSheetSize("Insert sheet", $"A blank sheet, put in after page {at}:") is not { } size) return;
        EditPages(bytes => PageEditor.InsertBlank(bytes, at, size.WidthMm, size.HeightMm), [at], page => page < at ? page : page + 1);
    }

    void OnInsertFromPdf(object sender, RoutedEventArgs e)
    {
        if (_doc is not { } doc) return;
        int at = PickedPages().DefaultIfEmpty(CurrentPageIndex).Max() + 1;
        if (AskForPdf($"Insert pages after page {at}", doc) is not { } path) return;
        int count = PdfPageCount(path);
        EditPages(bytes => PageEditor.InsertFrom(bytes, at, path), Enumerable.Range(at, Math.Max(count, 1)), page => page < at ? page : page + count);
    }

    void OnReplacePages(object sender, RoutedEventArgs e)
    {
        if (_doc is not { } doc) return;
        var picked = PickedPages();
        string pages = picked.Count == 1 ? $"page {picked.Single() + 1}" : $"pages {CompactList(picked.Order().ToList())}";
        if (AskForPdf($"Replace {pages} with", doc) is not { } path) return;
        EditPages(bytes => PageEditor.Replace(bytes, picked, path), picked);
    }

    /// <summary>Puts the picked pages on other paper, the drawing staying the size it is: takes the borders off an A1 printed on an A0 sheet.</summary>
    void OnChangePaperSize(object sender, RoutedEventArgs e)
    {
        if (!CanEditMarkups || _doc is not { } doc) return;
        MarkupLayer.FinishTextEditing();
        int shownPage = CurrentPageIndex;
        var picked = PickedPages().Append(shownPage).Distinct().OrderBy(page => page != shownPage).ThenBy(page => page).ToList(); // the page in view first: the preview
        PaperSizeWindow dialog;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // With the markups as they are now: one outside the new paper is cut off too.
            var loaded = MarkupFile.Load(MarkupFile.SaveToBytes(doc.Loaded));
            dialog = new PaperSizeWindow(new PdfRenderer(MarkupFile.RenderBytes(loaded, new HashSet<string>())), loaded.Pages, picked) { Owner = this };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"Could not read the page.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        if (dialog.ShowDialog() != true || !EditPages(bytes => PageEditor.ChangePaper(bytes, dialog.Papers), picked)) return;
        foreach (var (page, paper) in dialog.Papers) _doc.MoveGuides(page, paper.TopLeft); // they are measured from the sheet's corner
        UpdateGrid();
        FitPage(); // the old zoom and place were for the old sheet
        NoticeStatus.Text = $"Changed the paper of {(picked.Count == 1 ? $"page {shownPage + 1}" : $"{picked.Count} pages")}: save to write it to the file";
    }

    string? AskForPdf(string title, DocumentTab doc)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "PDF files (*.pdf)|*.pdf", InitialDirectory = Path.GetDirectoryName(doc.FilePath) };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    /// <summary>How many pages the PDF has, to pick the inserted ones; 0 if it can't be read (inserting it then says why).</summary>
    static int PdfPageCount(string path)
    {
        try
        {
            using var document = PdfSharp.Pdf.IO.PdfReader.Open(path, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import, request => request.Abort = true);
            return document?.PageCount ?? 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return 0;
        }
    }

    /// <summary>Tools ▸ Apply redactions: takes what lies under every mask out of the file for good.</summary>
    void OnApplyRedactions(object sender, RoutedEventArgs e)
    {
        if (!CanEditMarkups || _doc is not { } doc) return;
        MarkupLayer.FinishTextEditing();
        Dictionary<int, List<PdfRect>> masks;
        IReadOnlyList<int> asImages;
        int partlyCovered;
        IReadOnlyList<string> bookmarks;
        try
        {
            var bytes = MarkupFile.SaveToBytes(doc.Loaded);
            masks = Redaction.MaskAreas(bytes);
            asImages = masks.Count == 0 ? [] : Redaction.PagesTurnedToImages(bytes);
            partlyCovered = Redaction.CountPartlyCovered(bytes);
            bookmarks = Redaction.BookmarksWithMaskedWords(bytes);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MessageBox.Show(this, $"Could not read the masks.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (masks.Count == 0)
        {
            NoticeStatus.Text = "No masks in this document: draw them with the Mask tool (W) first";
            return;
        }
        int count = masks.Values.Sum(areas => areas.Count);
        var pages = masks.Keys.Order().ToList();
        string where = pages.Count == 1 ? $"page {pages[0] + 1}" : $"pages {CompactList(pages)}";
        string images = asImages.Count == 0 ? "" :
            $"\n\n{(asImages.Count == 1 ? $"Page {asImages[0] + 1} becomes an image of itself" : $"Pages {CompactList(asImages)} become images of themselves")}, "
            + "because some of what a mask covers there can't be cut out on its own. Its text can then no longer be selected or searched, and its lines no longer snap.";
        string markups = partlyCovered == 0 ? "" :
            $"\n\n{(partlyCovered == 1 ? "1 markup with text or a picture is" : $"{partlyCovered} markups with text or a picture are")} only partly under a mask, and "
            + $"{(partlyCovered == 1 ? "goes" : "go")} completely: a part can't be cut out of {(partlyCovered == 1 ? "it" : "them")}.";
        if (MessageBox.Show(this, $"Take out for good everything under the {count} mask{(count == 1 ? "" : "s")} on {where}?\n\n"
                + "Text that reaches under a mask goes whole, lines and images are cut at its edge, and markups it covers go too. "
                + $"The masks stay, as the boxes that show where something was taken out.{markups}{images}\n\n"
                + "This can't be undone, but the file only changes when you save it.",
                "Apply redactions", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        bool renameBookmarks = false;
        if (bookmarks.Count > 0)
        {
            const int MostListed = 10;
            string titles = string.Join("\n", bookmarks.Take(MostListed).Select(title => $"• {title}")) + (bookmarks.Count > MostListed ? $"\n… and {bookmarks.Count - MostListed} more" : "");
            var answer = MessageBox.Show(this, $"{(bookmarks.Count == 1 ? "1 bookmark has a word" : $"{bookmarks.Count} bookmarks have words")} that {(bookmarks.Count == 1 ? "is" : "are")} also under a mask:\n\n{titles}\n\n"
                    + $"Give {(bookmarks.Count == 1 ? "it a plain title" : "them plain titles")}, such as “Page 3”?", "Apply redactions", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
            renameBookmarks = answer == MessageBoxResult.Yes;
        }
        if (EditPages(bytes => Redaction.Apply(bytes, renameBookmarks), [CurrentPageIndex])) NoticeStatus.Text = $"Applied {count} redaction{(count == 1 ? "" : "s")}: save to write them to the file";
    }

    void OnDeletePages(object sender, RoutedEventArgs e)
    {
        if (_doc is not { } doc) return;
        var picked = PickedPages();
        string pages = picked.Count == 1 ? $"page {picked.Single() + 1}" : $"{picked.Count} pages";
        if (MessageBox.Show(this, $"Delete {pages}, with the markups on them?\n\nThis can't be undone, but the file only changes when you save it.",
                "Delete pages", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var order = PageOrder.Without(doc.Thumbnails.Count, picked);
        EditPages(bytes => PageEditor.Rearrange(bytes, order), [Math.Min(picked.Min(), order.Length - 1)], page => Array.IndexOf(order, page)); // the page that took the first one's place
    }

    void OnMovePagesUp(object sender, RoutedEventArgs e) => MovePages(PageOrder.Up);

    void OnMovePagesDown(object sender, RoutedEventArgs e) => MovePages(PageOrder.Down);

    void OnMovePagesToTop(object sender, RoutedEventArgs e) => MovePages(PageOrder.ToTop);

    void OnMovePagesToEnd(object sender, RoutedEventArgs e) => MovePages(PageOrder.ToEnd);

    /// <summary>Puts the picked pages in a new order; they stay picked in their new places.</summary>
    void MovePages(Func<int, IReadOnlySet<int>, int[]> move)
    {
        if (_doc is not { } doc) return;
        var picked = PickedPages();
        var order = move(doc.Thumbnails.Count, picked);
        EditPages(bytes => PageEditor.Rearrange(bytes, order), picked.Select(page => Array.IndexOf(order, page)), page => Array.IndexOf(order, page));
    }

    /// <summary>Export As picked "markups flattened" last time, so it is offered first again (until the app closes).</summary>
    bool _exportFlattened;

    /// <summary>Writes the picked pages, with their markups as they are now, to a new PDF; flattened into the pages if picked.</summary>
    void OnExportPages(object sender, RoutedEventArgs e)
    {
        if (!CanEditMarkups || _doc is not { } doc) return;
        MarkupLayer.FinishTextEditing();
        var picked = PickedPages().Order().ToList();
        string pages = picked.Count == 1 ? $"page {picked[0] + 1}" : $"pages {string.Join(", ", picked.Select(page => page + 1))}";
        var dialog = new SaveFileDialog
        {
            Title = $"Export {pages}",
            // The second type draws the markups into the pages, so whoever gets the file can't move, edit or hide them.
            Filter = "PDF files (*.pdf)|*.pdf|PDF files, markups flattened (*.pdf)|*.pdf",
            FilterIndex = _exportFlattened ? 2 : 1,
            InitialDirectory = Path.GetDirectoryName(doc.FilePath),
            FileName = $"{Path.GetFileNameWithoutExtension(doc.FilePath)} - {(picked.Count == 1 ? "page" : "pages")} {CompactList(picked)}.pdf",
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        _exportFlattened = dialog.FilterIndex == 2;
        // Write next to the target and swap at the end, so a failed export never damages an existing file.
        string temporaryPath = dialog.FileName + ".saving";
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            // Flattening draws every markup into the page, so the ones on layers that are off stay out of that.
            var bytes = PageEditor.Rearrange(_exportFlattened ? MarkupFile.ShownToBytes(doc.Loaded) : MarkupFile.SaveToBytes(doc.Loaded), picked);
            File.WriteAllBytes(temporaryPath, _exportFlattened ? PdfRenderer.Flatten(bytes) : bytes);
            File.Move(temporaryPath, dialog.FileName, overwrite: true);
        }
        catch (Exception ex)
        {
            File.Delete(temporaryPath);
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"Could not export {pages}.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    /// <summary>"1-3, 5" for pages 0, 1, 2 and 4.</summary>
    internal static string CompactList(IReadOnlyList<int> sortedPages)
    {
        var runs = new List<string>();
        for (int i = 0; i < sortedPages.Count;)
        {
            int start = i;
            while (i + 1 < sortedPages.Count && sortedPages[i + 1] == sortedPages[i] + 1) i++;
            runs.Add(i == start ? $"{sortedPages[i] + 1}" : $"{sortedPages[start] + 1}-{sortedPages[i] + 1}");
            i++;
        }
        return string.Join(", ", runs);
    }

    /// <summary>
    /// Changes the pages of the document in view: <paramref name="change"/> gets the file with the markups saved into it.
    /// The result takes the document's place in its tab, as unsaved work, with <paramref name="pagesToPick"/> picked.
    /// <paramref name="pageAfter"/> gives where a page went (negative: deleted), if the change moves pages.
    /// False if the change failed (the user has been told why).
    /// </summary>
    bool EditPages(Func<byte[], byte[]> change, IEnumerable<int> pagesToPick, Func<int, int>? pageAfter = null)
    {
        if (!CanEditMarkups || _doc is not { } doc) return false;
        MarkupLayer.FinishTextEditing();
        LoadedPdf loaded;
        PdfRenderer renderer;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var bytes = change(MarkupFile.SaveToBytes(doc.Loaded));
            loaded = MarkupFile.Load(bytes);
            renderer = new PdfRenderer(MarkupFile.RenderBytes(loaded, new HashSet<string>())); // without annotations on layers that are off
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"Could not change the pages.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
        // shortcut: the markups are now part of the copy, so undo starts afresh and can't take back a page change; keep a history of whole files if that's wanted.
        var picks = pagesToPick.Order().ToList();
        var edited = new DocumentTab(loaded, renderer, doc.FilePath, doc.IsOnlyInMemory)
        {
            FileTime = doc.FileTime, MayBreakSignature = doc.MayBreakSignature, PagesChanged = true, Tab = doc.Tab,
            PageIndex = picks[0], Zoom = _isFitted ? null : Zoom.ScaleX, ScrollX = Scroller.HorizontalOffset, ScrollY = Scroller.VerticalOffset,
        };
        edited.TakeGuides(doc, pageAfter ?? (page => page));
        edited.Tab.Tag = edited;
        ShowDocument(edited);
        foreach (int page in picks.Skip(1)) PageList.SelectedItems.Add(edited.Thumbnails[page]);
        return true;
    }
}
