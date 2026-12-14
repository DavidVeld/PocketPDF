using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>File ▸ Export ▸ Word document… : a report as an editable Word file (see <see cref="WordExport"/>).</summary>
public partial class MainWindow
{
    async void OnExportWord(object sender, RoutedEventArgs e)
    {
        if (_doc?.Pdf is not { } pdf) return;
        const string Title = "Export to Word";
        if (WordExport.LooksLikeDrawing(pdf) && MessageBox.Show(this,
                "This looks like a drawing rather than a report: it has sheets bigger than A3. Only its text and pictures go into "
                + "the Word file, not its line work.\n\nExport it anyway?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Export as a Word document",
            Filter = "Word document (*.docx)|*.docx",
            FileName = Path.GetFileNameWithoutExtension(_doc.FilePath) + ".docx",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(this) != true) return;

        int pageCount = pdf.PageCount;
        var progress = new Progress<int>(read => NoticeStatus.Text = $"Reading page {read} of {pageCount} for Word…");
        Mouse.OverrideCursor = Cursors.Wait;
        ReportDocument report;
        try
        {
            report = await Task.Run(() =>
            {
                var read = WordExport.Read(pdf, progress);
                if (read.Blocks.Count > 0) WordExport.Save(read, dialog.FileName);
                return read;
            });
        }
        catch (Exception ex)
        {
            NoticeStatus.Text = "";
            MessageBox.Show(this, $"Could not export to Word.\n\n{ex.Message}", "PurpleStreamPDF", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (report.Blocks.Count == 0)
        {
            NoticeStatus.Text = "";
            MessageBox.Show(this, "There is no text or picture in this PDF to put in a Word file.", Title);
            return;
        }
        int paragraphs = report.Blocks.Count(block => block is ReportParagraph), tables = report.Blocks.Count(block => block is ReportTable),
            pictures = report.Blocks.Count(block => block is ReportPicture);
        NoticeStatus.Text = $"Exported to {Path.GetFileName(dialog.FileName)}: {Count(paragraphs, "paragraph")}, {Count(tables, "table")}, {Count(pictures, "picture")}";
        if (paragraphs == 0)
            MessageBox.Show(this, "The Word file has only pictures: this PDF has no text that can be read, so it may be a scan.", Title);
        else if (MessageBox.Show(this, $"Saved {Path.GetFileName(dialog.FileName)}.\n\nOpen it now?", Title,
                MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(dialog.FileName) { UseShellExecute = true });

        static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
    }
}
