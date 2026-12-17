using System.Windows;
using System.Windows.Controls;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// The side panel's Layers tab: the document's layers, ticked to show. They can be added, deleted and moved, and the
/// selected markups put on one. Saving writes them into the file, as the file then opens in any viewer.
/// </summary>
public partial class MainWindow
{
    void OnLayersToggled(object sender, RoutedEventArgs e)
    {
        _settings.LayersOpen = LayersMenuItem.IsChecked;
        _settings.Save();
        UpdateSidePanel(pick: LayersTab);
    }

    void OnCloseLayers(object sender, RoutedEventArgs e)
    {
        _settings.LayersOpen = false;
        _settings.Save();
        UpdateSidePanel();
    }

    /// <summary>Lists the document's layers, the picked one (or <paramref name="pick"/>) picked; the markup layer hides markups on those that are off.</summary>
    void ShowLayers(int? pick = null)
    {
        int picked = pick ?? LayerList.SelectedIndex;
        var layers = _doc?.Loaded.Layers ?? [];
        bool canChange = _doc is { IsViewOnly: false };
        LayerList.Items.Clear();
        for (int index = 0; index < layers.Count; index++)
        {
            int layerIndex = index;
            var shown = new CheckBox { IsChecked = layers[index].Visible, IsEnabled = canChange, MinWidth = 0, ToolTip = "Tick to show the layer, untick to hide it" };
            shown.Click += (_, _) => ChangeLayers(all => all[layerIndex] = all[layerIndex] with { Visible = shown.IsChecked == true }, pick: layerIndex);
            LayerList.Items.Add(new ListBoxItem
            {
                Content = new DockPanel
                {
                    Children = { shown, new TextBlock { Text = layers[index].Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } },
                },
                ToolTip = layers[index].Name,
            });
        }
        LayerList.SelectedIndex = Math.Min(picked, layers.Count - 1);
        LayersHint.Text = _doc == null ? "Open a PDF to see its layers."
            : !canChange ? "This file can only be viewed, so its layers can't be shown or changed here."
            : layers.Count == 0 ? "This PDF has no layers. + adds one: then select markups and put them on it with the last button." : "";
        LayersHint.Visibility = LayersHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkupLayer.HiddenLayers = layers.Where(layer => !layer.Visible).Select(layer => layer.Name).ToHashSet();
        UpdateLayerButtons();
    }

    void OnLayerPicked(object sender, SelectionChangedEventArgs e) => UpdateLayerButtons();

    void UpdateLayerButtons()
    {
        int picked = LayerList.SelectedIndex, count = LayerList.Items.Count;
        bool canChange = _doc is { IsViewOnly: false };
        NewLayerButton.IsEnabled = canChange;
        DeleteLayerButton.IsEnabled = PutOnLayerButton.IsEnabled = canChange && picked >= 0;
        LayerUpButton.IsEnabled = canChange && picked > 0;
        LayerDownButton.IsEnabled = canChange && picked >= 0 && picked < count - 1;
        // The picked layer is the active one: new CAD lines go on it, as PdfLayers.ForNewCad has it.
        MarkupLayer.NewCadLayer = PdfLayers.ForNewCad(_doc?.Loaded.Layers ?? [], picked);
    }

    /// <summary>Changes the document's layers: not a markup, so not in the undo history, but unsaved work. The page is redrawn with them.</summary>
    void ChangeLayers(Action<List<PdfLayer>> change, int? pick = null)
    {
        if (_doc is not { IsViewOnly: false } doc) return;
        change(doc.Loaded.Layers);
        doc.LayersChanged = true;
        UpdateUndoState(); // the * in the title
        ShowLayers(pick);
        HideChangedFileMarkups(layersChanged: true);
    }

    void OnNewLayer(object sender, RoutedEventArgs e)
    {
        if (_doc is not { IsViewOnly: false } doc || AskForName("New layer", "Name of the new layer:", "") is not { } name) return;
        if (doc.Loaded.Layers.Any(layer => string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"There is a layer called “{name}” already.", "PurpleStreamPDF");
            return;
        }
        int at = LayerList.SelectedIndex < 0 ? doc.Loaded.Layers.Count : LayerList.SelectedIndex + 1; // under the picked one
        ChangeLayers(layers => layers.Insert(at, new PdfLayer(name, Visible: true)), pick: at);
    }

    void OnDeleteLayer(object sender, RoutedEventArgs e)
    {
        if (_doc is not { IsViewOnly: false } doc || LayerList.SelectedIndex is not (>= 0 and var index)) return;
        string name = doc.Loaded.Layers[index].Name;
        if (MessageBox.Show(this, $"Delete the layer “{name}”?\n\nWhat is on it stays, on no layer, and then always shows.", "PurpleStreamPDF",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        // Its markups leave it, as one undo step. CAD entities stay on the CAD layer, which saving brings back for them.
        var pages = doc.Loaded.MarkupsByPage.Where(page => page.Value.Any(markup => markup.Layer == name)).Select(page => page.Key).ToList();
        foreach (var markup in pages.SelectMany(page => doc.Loaded.MarkupsByPage[page]).Where(markup => markup.Layer == name)) markup.Layer = null;
        CommitPages(pages);
        ChangeLayers(layers => layers.RemoveAt(index), pick: Math.Min(index, doc.Loaded.Layers.Count - 2));
    }

    void OnLayerUp(object sender, RoutedEventArgs e) => MovePickedLayer(-1);

    void OnLayerDown(object sender, RoutedEventArgs e) => MovePickedLayer(1);

    void MovePickedLayer(int step)
    {
        int from = LayerList.SelectedIndex, to = from + step;
        if (_doc is not { } doc || from < 0 || to < 0 || to >= doc.Loaded.Layers.Count) return;
        ChangeLayers(layers => (layers[from], layers[to]) = (layers[to], layers[from]), pick: to);
    }

    void OnPutOnLayer(object sender, RoutedEventArgs e)
    {
        if (_doc is not { IsViewOnly: false } doc || LayerList.SelectedIndex < 0) return;
        if (MarkupLayer.Selection.Count == 0)
        {
            NoticeStatus.Text = "Select the markups to put on the layer first, with the Select tool";
            return;
        }
        var layer = doc.Loaded.Layers[LayerList.SelectedIndex];
        int count = MarkupLayer.Selection.Count;
        MarkupLayer.PutSelectionOnLayer(layer.Name);
        NoticeStatus.Text = $"{count} markup{(count == 1 ? "" : "s")} on the layer “{layer.Name}”{(layer.Visible ? "" : ", which is hidden")}";
    }
}
