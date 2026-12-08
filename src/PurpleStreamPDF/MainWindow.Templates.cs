using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>Tool templates: a tool and its style under a name, one button each on the tool bar. Markups drawn with one carry its name as their subject.</summary>
public partial class MainWindow
{
    /// <summary>The style pickers a template remembers, by name.</summary>
    static readonly string[] TemplatePickers =
        ["ColorPicker", "LineStartPicker", "LineEndPicker", "LineWidthPicker", "FontSizePicker", "ShapePicker", "LineStylePicker", "FillPicker", "FillOpacityPicker", "HatchPicker", "HatchScalePicker"];

    /// <summary>The template buttons on the tool bar and, in the same buttons, in the tool palette.</summary>
    void ShowTemplateButtons()
    {
        TemplateBar.Children.Clear();
        PaletteReviewTools.Children.Clear();
        PaletteMyTools.Children.Clear();
        foreach (var template in _settings.Templates)
        {
            TemplateBar.Children.Add(TemplateButton(template, editable: true));
            // The review tools can't be removed from the palette: nothing there could bring them back.
            bool mine = template.Section == ToolTemplate.MyTools;
            var row = TemplateButton(template, editable: mine); // in the palette: one full-width row each
            (row.HorizontalAlignment, row.HorizontalContentAlignment, row.Margin) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left, new Thickness(0, 1, 0, 1));
            (mine ? PaletteMyTools : PaletteReviewTools).Children.Add(row);
        }
        PaletteMyToolsHint.Visibility = PaletteMyTools.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A template's button: its colour and name, picking its tool in its style. Editable ones get a right-click Rename and Remove.</summary>
    Button TemplateButton(ToolTemplate template, bool editable)
    {
        var button = new Button
        {
            Tag = template, Margin = new Thickness(2),
            Content = TemplateIcon(template) is { } icon
                ? new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, new TextBlock { Text = template.Name, VerticalAlignment = VerticalAlignment.Center } } }
                : template.Styles.TryGetValue("ColorPicker", out string? color) ? ColorSwatch(color, template.Name) : template.Name,
            ToolTip = $"{template.Name}: the {template.Tool.Replace("Tool", "").ToLowerInvariant()} tool in its saved style. "
                + $"Its markups are marked “{template.Name}” in the file." + (editable ? " Right-click to rename or remove" : ""),
        };
        if (editable)
        {
            var rename = new MenuItem { Header = "Rename…" };
            rename.Click += (_, _) =>
            {
                if (AskForName("Rename", "New name, also what its markups mean:", template.Name) is not { } name) return;
                template.Name = name;
                _settings.Save();
                ShowTemplateButtons();
            };
            var remove = new MenuItem { Header = $"Remove “{template.Name}”" };
            remove.Click += (_, _) =>
            {
                _settings.Templates.Remove(template);
                _settings.Save();
                ShowTemplateButtons();
            };
            button.ContextMenu = new ContextMenu { Items = { rename, remove } };
        }
        button.Click += OnTemplate;
        if (FindName(template.Tool) is RadioButton tool) button.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = tool }); // off where the tool is
        return button;
    }

    /// <summary>The icon of the tool a template draws with, in the template's colour, so a leader reads as a leader. Null if the tool is gone.</summary>
    Rectangle? TemplateIcon(ToolTemplate template)
    {
        if (FindName(template.Tool) is not RadioButton { Content: Visual toolIcon }) return null;
        var icon = new Rectangle
        {
            Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
            OpacityMask = new VisualBrush(toolIcon) { Stretch = Stretch.Uniform }, // the tool bar's own icon, as a stencil
        };
        if (template.Styles.TryGetValue("ColorPicker", out string? color)) icon.Fill = (Brush)new BrushConverter().ConvertFromString(color)!;
        else icon.SetResourceReference(Shape.FillProperty, "TextFillColorPrimaryBrush");
        return icon;
    }

    /// <summary>What the style pickers show, by picker name.</summary>
    Dictionary<string, string> PickerStyles()
    {
        var styles = new Dictionary<string, string>();
        foreach (string pickerName in TemplatePickers)
            if (((ComboBox)FindName(pickerName)).SelectedItem is FrameworkElement { Tag: string tag }) styles[pickerName] = tag;
        return styles;
    }

    /// <summary>Sets the style pickers to <paramref name="styles"/>; a colour no picker lists is added to it.</summary>
    void ApplyPickerStyles(Dictionary<string, string> styles)
    {
        foreach (var (name, tag) in styles)
        {
            if (FindName(name) is not ComboBox picker) continue;
            if (picker == ColorPicker) picker.SelectedItem = ColorItem(ColorPicker, CustomColorItem, tag);
            else if (picker == FillPicker && tag != "None") picker.SelectedItem = ColorItem(FillPicker, CustomFillItem, tag);
            else if (picker == LineWidthPicker || picker == FontSizePicker) SelectPoints(picker, double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture));
            else if (picker == FillOpacityPicker) PickFillOpacity(double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture) / 100);
            else if (picker == HatchScalePicker) PickHatchScale(double.Parse(tag, System.Globalization.CultureInfo.InvariantCulture));
            else SelectByTag(picker, item => item == tag);
        }
    }

    /// <summary>Keeps the style the current tool is left in, for next time it is picked. Not a template's: that has its own.</summary>
    void RememberToolStyle()
    {
        if (MarkupLayer.CurrentSubject == null) _settings.ToolStyles[MarkupLayer.Tool.ToString()] = PickerStyles();
    }

    /// <summary>Shows the current tool's remembered style in the pickers, if it has one.</summary>
    void RestoreToolStyle()
    {
        if (_settings.ToolStyles.TryGetValue(MarkupLayer.Tool.ToString(), out var styles)) ApplyPickerStyles(styles);
    }

    /// <summary>Shows the tool palette and its View menu item as View ▸ Tool palette says.</summary>
    void UpdateToolPalette()
    {
        MarkupLayer.CanSaveToPalette = markup => ToolThatDraws(markup) != null;
        ToolPaletteMenuItem.IsChecked = _settings.ToolPaletteOpen;
        UpdateSidePanel();
    }

    /// <summary>
    /// Shows the side panel's tabs that are switched on (the tool palette, layers, search), and the panel only while
    /// one is. <paramref name="pick"/> is brought to the front.
    /// </summary>
    void UpdateSidePanel(TabItem? pick = null)
    {
        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        ToolPalette.Visibility = Shown(_settings.ToolPaletteOpen);
        LayersTab.Visibility = Shown(_settings.LayersOpen);
        LayersMenuItem.IsChecked = _settings.LayersOpen;
        SearchTab.Visibility = Shown(_searchOpen);
        var shown = SideTabs.Items.OfType<TabItem>().Where(tab => tab.Visibility == Visibility.Visible).ToList();
        SidePanel.Visibility = Shown(shown.Count > 0);
        SidePanel.Width = _settings.ToolPaletteWidth;
        // A hidden tab that stays picked would keep showing its page.
        if (pick is { Visibility: Visibility.Visible }) SideTabs.SelectedItem = pick;
        else if (SideTabs.SelectedItem is not TabItem { Visibility: Visibility.Visible }) SideTabs.SelectedItem = shown.FirstOrDefault();
    }

    /// <summary>The side panel's left edge dragged: wider or narrower, kept for next time once let go.</summary>
    void OnToolPaletteResize(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e) =>
        SidePanel.Width = Math.Clamp(SidePanel.Width - e.HorizontalChange, SidePanel.MinWidth, Math.Max(SidePanel.MinWidth, ActualWidth / 2));

    void OnToolPaletteResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _settings.ToolPaletteWidth = SidePanel.Width;
        _settings.Save();
    }

    void OnToolPaletteToggled(object sender, RoutedEventArgs e)
    {
        _settings.ToolPaletteOpen = ToolPaletteMenuItem.IsChecked;
        UpdateToolPalette();
        if (_settings.ToolPaletteOpen) UpdateSidePanel(pick: ToolPalette);
    }

    void OnCloseToolPalette(object sender, RoutedEventArgs e)
    {
        _settings.ToolPaletteOpen = false;
        UpdateToolPalette();
    }

    /// <summary>The tool button that draws markups like this one, or null for kinds no tool draws in a style of its own.</summary>
    static string? ToolThatDraws(Markup markup) => markup switch
    {
        TextMarkup { Leaders.Count: > 0 } => "TagTool",
        TextMarkup => "TextTool",
        CloudMarkup { TextPosition: not null } => "CalloutTool",
        CloudMarkup => "CloudTool",
        PenMarkup => "PenTool",
        HighlightMarkup => "HighlightTool",
        LineMarkup => "LineTool",
        RectangleMarkup when RectangleMarkup.IsQaMarker(markup) => null,
        RectangleMarkup when Redaction.IsMask(markup) => "MaskTool",
        RectangleMarkup => "RectangleTool",
        MeasureMarkup => "MeasureTool",
        CadLineMarkup { Closed: true, Points: [var a, var b, var c, var d] } when IsUpright(a, b, c, d) => "CadRectangleTool",
        CadLineMarkup => "CadLineTool", // a polyline too: the line tool draws them, its Polyline box ticked
        CadCircleMarkup => "CadCircleTool",
        CadHatchMarkup => "CadHatchTool",
        _ => null, // placed sheets; dimensions take their style from Settings
    };

    /// <summary>Four corners square to the page, as the CAD rectangle tool draws them.</summary>
    static bool IsUpright(PdfPoint a, PdfPoint b, PdfPoint c, PdfPoint d) =>
        (a.X == b.X && b.Y == c.Y && c.X == d.X && d.Y == a.Y) || (a.Y == b.Y && b.X == c.X && c.Y == d.Y && d.X == a.X);

    /// <summary>
    /// The markup's style as picker values, for a template or Create similar. The pickers must show the markup's style already
    /// (<see cref="ShowMarkupStyle"/>); what a picker may not list, or doesn't show, comes from the markup.
    /// </summary>
    Dictionary<string, string> StylesOf(Markup markup)
    {
        var styles = PickerStyles();
        if (markup is not CadHatchMarkup) styles["ColorPicker"] = markup.Color;
        if (markup is CloudMarkup area)
            styles["ShapePicker"] = area is { Shape: AreaShape.Circle, Vertices: [var a, var b] } && Math.Abs(Math.Abs(a.X - b.X) - Math.Abs(a.Y - b.Y)) > 0.5 ? "Oval" : area.Shape.ToString();
        if (markup is IFillable fillable) styles["FillPicker"] = fillable.CanFill ? fillable.FillColor ?? "None" : "None";
        if (markup is CadHatchMarkup hatch)
        {
            styles["FillPicker"] = hatch.Color; // a hatch's colour is the fill picker's
            styles["HatchScalePicker"] = (hatch.Spacing / CadHatchMarkup.DefaultSpacing).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }
        if (FillOpacityOf(markup) is { } opacity) styles["FillOpacityPicker"] = Percent(opacity);
        return styles;
    }

    /// <summary>Right-click a markup ▸ Save to tool palette…: its tool and style under a name, in My tools.</summary>
    void SaveToPalette()
    {
        if (MarkupLayer.SelectedMarkup is not { } markup || ToolThatDraws(markup) is not { } tool) return;
        if (AskForName("Save to tool palette", "Name, also what its markups mean, for example “Check”:", markup.Subject ?? "") is not { } name) return;
        // Selecting the markup has put its style in the pickers (ShowSelectedMarkupStyle).
        var template = new ToolTemplate { Name = name, Tool = tool, Section = ToolTemplate.MyTools, Styles = StylesOf(markup) };
        int existing = _settings.Templates.FindIndex(other => other.Section == ToolTemplate.MyTools && string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) _settings.Templates[existing] = template; // same name: replaces it
        else _settings.Templates.Add(template);
        _settings.Save();
        ShowTemplateButtons();
        NoticeStatus.Text = $"Saved “{name}” to the tool palette";
    }

    void OnTemplate(object sender, RoutedEventArgs e)
    {
        var template = (ToolTemplate)((FrameworkElement)sender).Tag;
        if (FindName(template.Tool) is not RadioButton tool) return; // a tool since renamed
        if (tool.IsChecked == true) OnToolChecked(tool, e); // picked again: starts over
        else tool.IsChecked = true;
        ApplyPickerStyles(template.Styles); // after the tool: picking one sets its own style, which the template overrides
        MarkupLayer.CurrentSubject = template.Name;
    }

    void OnSaveTemplate(object sender, RoutedEventArgs e)
    {
        if (MarkupLayer.Tool is MarkupTool.Select or MarkupTool.SelectText)
        {
            MessageBox.Show(this, "Pick a drawing tool and its style first, then save it as a template.", "Save template");
            return;
        }
        if (AskForName("Save template", "Name, also what its markups mean, for example “Delete”:", MarkupLayer.CurrentSubject ?? "") is not { } name) return;
        var template = new ToolTemplate { Name = name, Tool = $"{MarkupLayer.Tool}Tool", Styles = PickerStyles() };
        int existing = _settings.Templates.FindIndex(other => string.Equals(other.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) _settings.Templates[existing] = template; // same name: replaces it
        else _settings.Templates.Add(template);
        _settings.Save();
        ShowTemplateButtons();
        MarkupLayer.CurrentSubject = name;
    }

    /// <summary>Asks for a short name. Null if cancelled or left empty.</summary>
    string? AskForName(string title, string prompt, string initial)
    {
        var box = new TextBox { Text = initial, MinWidth = 260 };
        var ok = new Button { Content = "Save", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), Style = TryFindResource("AccentButtonStyle") as Style };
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
                    box,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        dialog.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return dialog.ShowDialog() == true && box.Text.Trim() is { Length: > 0 } name ? name : null;
    }
}
