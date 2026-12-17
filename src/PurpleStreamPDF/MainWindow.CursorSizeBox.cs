using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PurpleStreamPDF;

/// <summary>
/// Experimental, switched in View ▸ Size box at cursor: the CAD size boxes of the status bar (a line's length, a
/// rectangle's width × length…) mirrored in a small box next to the cursor, so the eye can stay on the drawing.
/// Typing still goes into the status bar boxes (a number typed while drawing lands there, see OnPreviewTextInput); the
/// box beside the cursor shows the same text, and is marked while a box is being typed in. It never takes focus or
/// clicks: it follows the cursor, so it couldn't be clicked anyway. To take it out: delete this file, the
/// CursorSizeLayer canvas and CursorSizeMenuItem in MainWindow.xaml, the two calls to it in MainWindow.xaml.cs and
/// AppSettings.CursorSizeBox.
/// </summary>
public partial class MainWindow
{
    /// <summary>How far right of and below the cursor the box sits, in screen units.</summary>
    static readonly Vector CursorSizeOffset = new(18, 20);

    void SetUpCursorSizeBox()
    {
        CursorSizeMenuItem.IsChecked = _settings.CursorSizeBox;
        Scroller.PreviewMouseMove += (_, e) => PlaceCursorSizeBox(e.GetPosition(CursorSizeLayer));
        Scroller.MouseLeave += (_, _) => CursorSizeBox.Visibility = Visibility.Collapsed;
        CadInputBar.IsVisibleChanged += (_, _) => { if (!CadInputBar.IsVisible) CursorSizeBox.Visibility = Visibility.Collapsed; };
        foreach (var box in new[] { CadInputFirst, CadInputSecond })
        {
            box.GotKeyboardFocus += (_, _) => MarkCursorSizeTyping();
            box.LostKeyboardFocus += (_, _) => MarkCursorSizeTyping();
        }
    }

    void OnCursorSizeToggled(object sender, RoutedEventArgs e)
    {
        _settings.CursorSizeBox = CursorSizeMenuItem.IsChecked;
        if (!_settings.CursorSizeBox) CursorSizeBox.Visibility = Visibility.Collapsed;
    }

    /// <summary>Shows the box beside the cursor while a CAD tool's sizes are in the status bar and the cursor is on the sheet.</summary>
    void PlaceCursorSizeBox(Point cursor)
    {
        bool show = _settings.CursorSizeBox && CadInputBar.IsVisible && MarkupLayer.IsMouseOver && !MarkupLayer.IsPickingLength;
        CursorSizeBox.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        CursorSizeLabel.Text = CadCircleSizeKind.IsVisible ? (CadCircleSizeKind.SelectedItem as ComboBoxItem)?.Content as string ?? "" : CadInputLabel.Text;
        MarkCursorSizeTyping();
        CursorSizeBox.UpdateLayout(); // its size, to keep it inside the view
        var place = cursor + CursorSizeOffset;
        // Near the right or bottom edge it goes to the other side of the cursor, so it stays in view.
        if (place.X + CursorSizeBox.ActualWidth > CursorSizeLayer.ActualWidth) place.X = cursor.X - CursorSizeOffset.X - CursorSizeBox.ActualWidth;
        if (place.Y + CursorSizeBox.ActualHeight > CursorSizeLayer.ActualHeight) place.Y = cursor.Y - CursorSizeOffset.Y - CursorSizeBox.ActualHeight;
        Canvas.SetLeft(CursorSizeBox, Math.Max(0, place.X));
        Canvas.SetTop(CursorSizeBox, Math.Max(0, place.Y));
    }

    /// <summary>The mirror of the status bar box being typed in gets the accent outline, as that box has focus.</summary>
    void MarkCursorSizeTyping()
    {
        foreach (var (source, mirror) in new[] { (CadInputFirst, CursorSizeFirst), (CadInputSecond, CursorSizeSecond) })
        {
            if (source.IsKeyboardFocused) mirror.SetResourceReference(Control.BorderBrushProperty, "AccentFillColorDefaultBrush");
            else mirror.ClearValue(Control.BorderBrushProperty);
            mirror.BorderThickness = new Thickness(source.IsKeyboardFocused ? 2 : 1);
        }
    }
}
