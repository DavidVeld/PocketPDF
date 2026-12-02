using System.IO;
using System.Windows;
using Microsoft.Win32;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>File ▸ Import DXF… and Export DXF… (work in progress, with the tool palette): CAD line work in and out in real mm.</summary>
public partial class MainWindow
{
    const string NoScaleMessage = "This page has no scale yet, so real millimetres can't be put on it. Set one first: "
        + "Tools ▸ Calibrate, or pick the scale on the right of the status bar.";

    void OnImportDxf(object sender, RoutedEventArgs e)
    {
        if (!CanEditMarkups) return;
        if (!HasScale)
        {
            MessageBox.Show(this, NoScaleMessage, "Import DXF");
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = "Import DXF line work onto this page",
            Filter = "DXF drawing (*.dxf)|*.dxf|All files|*.*",
            InitialDirectory = _doc != null ? Path.GetDirectoryName(_doc.FilePath) : _settings.LastFolder,
        };
        if (dialog.ShowDialog(this) != true) return;
        DxfDrawing drawing;
        try
        {
            drawing = DxfReader.Read(dialog.FileName);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't read {Path.GetFileName(dialog.FileName)}: {ex.Message}", "Import DXF");
            return;
        }
        string skipped = SkippedText(drawing);
        if (drawing.Polylines.Count == 0 && drawing.Circles.Count == 0)
        {
            MessageBox.Show(this, $"{Path.GetFileName(dialog.FileName)} has no lines, polylines, arcs or circles to place.{skipped}", "Import DXF");
            return;
        }
        StartPlacing(drawing, $"Click to place {Path.GetFileNameWithoutExtension(dialog.FileName)}: R or Space turns it 90°, Esc cancels.{skipped}");
    }

    /// <summary>Carries line work under the cursor to place with a click, as CAD markups, in <paramref name="color"/> or the current colours. Needs a sheet scale.</summary>
    void StartPlacing(DxfDrawing drawing, string hint, string? color = null)
    {
        PrepareForLineWork();
        MarkupLayer.StartPlacing(drawing, color);
        NoticeStatus.Text = hint;
        LoadLineWork(); // the insertion point snaps to the drawing
    }

    /// <summary>Before line work is placed: the Select tool (it ends up selected) and the CAD layer shown.</summary>
    void PrepareForLineWork()
    {
        MarkupLayer.FinishTextEditing();
        if (MarkupLayer.Tool != MarkupTool.Select) SelectTool.IsChecked = true;
        if (!CadLayerMenuItem.IsChecked)
        {
            CadLayerMenuItem.IsChecked = true;
            MarkupLayer.ShowCadLayer = true;
        }
    }

    /// <summary>" Skipped: 3 HATCH, 1 TEXT." for what the reader left out, or nothing.</summary>
    static string SkippedText(DxfDrawing drawing) =>
        drawing.Skipped.Count == 0 ? "" : $" Skipped: {string.Join(", ", drawing.Skipped.Select(item => $"{item.Value} {item.Key}"))}.";

    void OnExportDxf(object sender, RoutedEventArgs e)
    {
        if (_doc?.Loaded is not { } loaded || CurrentPageIndex < 0) return;
        if (!HasScale)
        {
            MessageBox.Show(this, NoScaleMessage, "Export DXF");
            return;
        }
        MarkupLayer.FinishTextEditing();
        var selected = MarkupLayer.Selection.OfType<CadMarkup>().ToList();
        var markups = selected.Count > 0 ? selected : loaded.MarkupsByPage[CurrentPageIndex].OfType<CadMarkup>().ToList();
        if (markups.Count == 0)
        {
            MessageBox.Show(this, "There is nothing drawn with the CAD tools on this page to export.", "Export DXF");
            return;
        }
        var dialog = new SaveFileDialog
        {
            Title = selected.Count > 0 ? "Export the selected CAD line work as DXF" : "Export this page's CAD line work as DXF",
            Filter = "DXF drawing (*.dxf)|*.dxf",
            FileName = $"{Path.GetFileNameWithoutExtension(_doc.FilePath)} page {CurrentPageIndex + 1}.dxf",
            InitialDirectory = Path.GetDirectoryName(_doc.FilePath),
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var (written, skipped) = DxfWriter.Write(dialog.FileName, markups, loaded.Pages[CurrentPageIndex], CurrentMmPerPoint);
            NoticeStatus.Text = $"Exported {written} CAD shape{(written == 1 ? "" : "s")} to {Path.GetFileName(dialog.FileName)}, in mm"
                + (skipped > 0 ? $"; {skipped} left out (hatches and dimensions aren't exported yet)" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't write {Path.GetFileName(dialog.FileName)}: {ex.Message}", "Export DXF");
        }
    }
}
