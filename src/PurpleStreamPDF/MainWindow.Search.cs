using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>One match in the Search panel: page text (<see cref="Text"/> set) or a markup's own text (<see cref="Markup"/> set).</summary>
public sealed record SearchHit(int PageIndex, string Where, string Before, string Match, string After,
    PageText? Text = null, int Start = 0, int End = 0, Markup? Markup = null);

/// <summary>Search (Shift+F): finds text on every page of the document in view, and in its markups, and goes to each match.</summary>
public partial class MainWindow
{
    const int ExcerptLength = 30; // characters shown either side of a match
    DocumentTab? _searchedDoc; // the document the results are from
    bool _searchOpen; // the side panel's Search tab is shown: for this session only

    void OnSearchMenu(object sender, RoutedEventArgs e) => ToggleSearch();

    void OnCloseSearch(object sender, RoutedEventArgs e) => ToggleSearch();

    /// <summary>Shows the Search tab, or brings it to the front; hides it if it is in front already.</summary>
    void ToggleSearch()
    {
        bool show = !_searchOpen || SideTabs.SelectedItem != SearchTab;
        _searchOpen = show;
        UpdateSidePanel(pick: SearchTab);
        if (show)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
        else Focus(); // the window, so the tool keys work again
    }

    void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Search();
        else if (e.Key == Key.Escape) ToggleSearch();
        else return;
        e.Handled = true;
    }

    void OnSearch(object sender, RoutedEventArgs e) => Search();

    async void Search()
    {
        string query = SearchBox.Text.Trim();
        if (_doc is not { } doc || query.Length == 0) return;
        bool matchCase = SearchMatchCase.IsChecked == true, wholeWords = SearchWholeWords.IsChecked == true;
        var pdf = doc.Pdf;
        SearchResults.ItemsSource = null;
        SearchStatus.Text = "Searching…";
        List<SearchHit> hits;
        try
        {
            hits = await Task.Run(() =>
            {
                var found = new List<SearchHit>();
                for (int pageIndex = 0; pageIndex < pdf.PageCount; pageIndex++)
                {
                    var text = pdf.GetText(pageIndex); // read once per page, then kept
                    foreach (var (start, end) in text.Find(query, matchCase, wholeWords))
                        found.Add(new SearchHit(pageIndex, $"(p.{pageIndex + 1}) ", text.Excerpt(start - ExcerptLength, start - 1).TrimStart(),
                            text.Excerpt(start, end), text.Excerpt(end + 1, end + ExcerptLength).TrimEnd(), text, start, end));
                }
                return found;
            });
        }
        catch (Exception ex)
        {
            SearchStatus.Text = $"Couldn't read the text: {ex.Message}";
            return;
        }
        if (doc != _doc) return; // the user switched documents meanwhile
        if (SearchMarkups.IsChecked == true) hits.AddRange(FindInMarkups(doc, query, matchCase, wholeWords));
        _searchedDoc = doc;
        SearchResults.ItemsSource = hits.OrderBy(hit => hit.PageIndex).ToList(); // stable: page text first, then that page's markups
        SearchStatus.Text = hits.Count == 0 ? "No matches" : $"{hits.Count} match{(hits.Count == 1 ? "" : "es")}";
    }

    /// <summary>Markups whose own text (text boxes, callouts, tags, cloud tags) holds the query, matched the same way as the page text.</summary>
    static IEnumerable<SearchHit> FindInMarkups(DocumentTab doc, string query, bool matchCase, bool wholeWords)
    {
        foreach (var (pageIndex, markups) in doc.Loaded.MarkupsByPage)
            foreach (var markup in markups)
            {
                string text = markup switch
                {
                    TextMarkup textMarkup => textMarkup.Text,
                    CloudMarkup cloud => cloud.Text,
                    _ => "",
                };
                if (text.Length == 0) continue;
                var characters = new PageText(text.Select(c => new PageCharacter(c, default)).ToList()); // the same matching as the page text
                if (characters.Find(query, matchCase, wholeWords) is not [var (start, end), ..]) continue;
                yield return new SearchHit(pageIndex, $"(p.{pageIndex + 1}, markup) ", characters.Excerpt(start - ExcerptLength, start - 1).TrimStart(),
                    characters.Excerpt(start, end), characters.Excerpt(end + 1, end + ExcerptLength).TrimEnd(), Markup: markup);
            }
    }

    /// <summary>Goes to the picked match: its page, scrolled so the match is in the middle, shown selected.</summary>
    void OnSearchResultPicked(object sender, SelectionChangedEventArgs e)
    {
        if (SearchResults.SelectedItem is not SearchHit hit || _doc == null) return;
        if (_doc != _searchedDoc || hit.PageIndex >= _doc.Pdf.PageCount)
        {
            SearchStatus.Text = "These results are from another document: search again";
            return;
        }
        MarkupLayer.FinishTextEditing();
        GoToPage(hit.PageIndex);
        ViewRect area;
        if (hit.Markup is { } markup)
        {
            if (!_doc.Loaded.MarkupsByPage.TryGetValue(hit.PageIndex, out var markups) || !markups.Contains(markup))
            {
                SearchStatus.Text = "That markup has gone since the search: search again";
                return;
            }
            MarkupLayer.Select([markup]);
            var points = new List<PdfPoint>();
            markup.Map(point => { points.Add(point); return point; }); // every point the markup has, left where it is
            area = ViewRect.Around(points.Select(_doc.Loaded.Pages[hit.PageIndex].ToView));
        }
        else
        {
            MarkupLayer.ShowFoundText(hit.Text!, hit.Start, hit.End);
            area = ViewRect.Around(hit.Text!.LineRects(hit.Start, hit.End).SelectMany(line => line.Corners()));
        }
        Scroller.UpdateLayout(); // the new page's size, before scrolling to a point on it
        var middle = MarkupLayer.TranslatePoint(new Point((area.Left + area.Right) / 2, (area.Top + area.Bottom) / 2), Scroller);
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + middle.X - Scroller.ViewportWidth / 2);
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + middle.Y - Scroller.ViewportHeight / 2);
    }
}
