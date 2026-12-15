using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// A short list of what's new: after an update (the changes since the version the user had, see Updater) and from
/// Help ▸ What's new. One click or Esc closes it; it never stops the user getting on.
/// </summary>
static class WhatsNewWindow
{
    /// <summary>The notes the updater left for this start, read and deleted; null if they can't be read.</summary>
    public static string? TakeNotes(string path)
    {
        try
        {
            string notes = File.ReadAllText(path);
            File.Delete(path);
            return notes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Shows the sections in the notes over the window; nothing if they have no changes.</summary>
    public static void Show(Window owner, string notes, string title) => Show(owner, WhatsNew.Parse(notes), title);

    public static void Show(Window owner, IReadOnlyList<WhatsNew.Section> sections, string title)
    {
        if (sections.All(section => section.Items.Count == 0)) return;
        var list = new StackPanel();
        foreach (var section in sections.Where(section => section.Items.Count > 0))
        {
            list.Children.Add(new TextBlock
            {
                Text = WhatsNew.Title(section.Heading), FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 12, 0, 4),
            });
            foreach (string item in section.Items)
                list.Children.Add(new BulletDecorator
                {
                    Margin = new Thickness(4, 2, 0, 2),
                    Bullet = new TextBlock { Text = "•", Margin = new Thickness(0, 0, 8, 0) },
                    Child = new TextBlock { Text = item, TextWrapping = TextWrapping.Wrap },
                });
        }
        var ok = new Button { Content = "Got it", IsDefault = true, IsCancel = true, Padding = new Thickness(18, 4, 18, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var dialog = new Window
        {
            Title = "What's new in PurpleStreamPDF", Owner = owner, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Children =
                {
                    new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) },
                    new ScrollViewer { Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
                    ok,
                },
            },
        };
        ok.Click += (_, _) => dialog.Close();
        dialog.Show(); // not modal: the drawing can be worked on with it open
    }
}
