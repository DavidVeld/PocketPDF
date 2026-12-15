using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>
/// Updates from the central folder on the server (see <see cref="AppUpdate"/> and the README's Updates). Started from
/// the central folder itself, the app installs itself on the desktop and runs from there. A local copy asks at every
/// start while the central folder has a newer version; taking it closes the app and starts the central one with
/// --install-to, which copies itself over the local copy, with a progress bar, and starts it again.
/// </summary>
static class Updater
{
    static string Here => AppContext.BaseDirectory;
    static string ExeName => Path.GetFileName(Environment.ProcessPath!);
    static string DesktopCopy => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PurpleStreamPDF");

    /// <summary>For Settings: what this copy is and where it updates from.</summary>
    public static string Status() => AppUpdate.CentralFolder(Here) switch
    {
        null => "This copy doesn't update: it wasn't copied from a central folder.",
        { } central when AppUpdate.SameFolder(central, Here) => $"This is the central folder ({central}).",
        { } central => $"This copy updates from {central}.",
    };

    /// <summary>
    /// Started from the central folder: installs or refreshes the copy on the desktop and returns true once it's
    /// starting (or the install failed and was reported), for this one to close. False anywhere else.
    /// </summary>
    public static async Task<bool> RunDesktopCopyInsteadAsync(string[] args)
    {
        if (AppUpdate.CentralFolder(Here) is not { } central || !AppUpdate.SameFolder(central, Here)) return false;
        if (AppUpdate.FolderVersion(DesktopCopy) is { } desktop && desktop >= AppUpdate.FolderVersion(Here))
            return Start(Path.Combine(DesktopCopy, ExeName), args);
        return await InstallAsync(DesktopCopy, args);
    }

    /// <summary>
    /// A local copy: offers the central folder's version if it's newer. True if the user took it and the central one
    /// is starting to install it, for this one to close.
    /// </summary>
    public static bool OfferUpdate(string[] args)
    {
        if (AppUpdate.CentralFolder(Here) is not { } central || AppUpdate.SameFolder(central, Here)) return false;
        // The server may be out of reach (working from home): give it a few seconds, then start without asking.
        var check = Task.Run(() => AppUpdate.FolderVersion(central));
        if (!check.Wait(TimeSpan.FromSeconds(3)) || check.Result is not { } latest) return false;
        var mine = AppUpdate.FolderVersion(Here);
        if (mine != null && latest <= mine) return false;
        var answer = MessageBox.Show(
            $"Great news, a newer version of PurpleStreamPDF is available: {latest} (you have {mine?.ToString() ?? "an older one"}).\n\n" +
            "Press OK to install it now. PurpleStreamPDF closes, updates and opens again. Cancel starts this version for now.",
            "PurpleStreamPDF update", MessageBoxButton.OKCancel, MessageBoxImage.Information);
        return answer == MessageBoxResult.OK && Start(Path.Combine(central, ExeName), ["--install-to", Here, .. args]);
    }

    /// <summary>
    /// Run from the central folder: copies it to <paramref name="target"/> with a progress window, once the copy there
    /// has closed, and starts it with the files. Always true: done, or the problem was reported.
    /// </summary>
    public static async Task<bool> InstallAsync(string target, string[] files)
    {
        var status = new TextBlock { Text = "Copying from the server…", Margin = new Thickness(0, 8, 0, 0) };
        var bar = new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(0, 12, 0, 0) };
        var window = new Window
        {
            Title = "PurpleStreamPDF update", Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Children = { new TextBlock { Text = $"Installing PurpleStreamPDF {AppUpdate.FolderVersion(Here)}", FontSize = 16, FontWeight = FontWeights.SemiBold }, status, bar },
            },
        };
        window.Show();
        // Started by the local copy, this process is in its folder, which Windows then won't let anyone rename.
        Environment.CurrentDirectory = Here;
        string? staging = null;
        try
        {
            var progress = new Progress<(long Done, long Total)>(copied =>
            {
                bar.Value = copied.Total == 0 ? 1 : (double)copied.Done / copied.Total;
                status.Text = $"Copying from the server: {copied.Done / 1048576} of {copied.Total / 1048576} MB";
            });
            bool update = File.Exists(Path.Combine(target, ExeName));
            // Read before the old copy goes: what it already had is left out of the summary of what's new.
            string? oldNotes = update ? WhatsNew.Read(target) : null;
            staging = await Task.Run(() => AppUpdate.Stage(Here, target, ExeName, progress));
            status.Text = "Waiting for PurpleStreamPDF to close…";
            bar.IsIndeterminate = true;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    AppUpdate.Replace(target, staging);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 30) { await Task.Delay(500); continue; } // the copy being updated is still closing
                    if (MessageBox.Show(window, $"PurpleStreamPDF in {target} is still open. Close it, and the Claude desktop app if it's connected to it, then press Retry.",
                        "PurpleStreamPDF update", MessageBoxButton.RetryCancel, MessageBoxImage.Warning) != MessageBoxResult.Retry)
                        break;
                    attempt = 0;
                }
            }
            if (!Directory.Exists(staging))
            {
                // Who has it: a line in the central folder's hidden install log (see AppUpdate.InstallLogFolder).
                string line = AppUpdate.InstallLogLine(DateTime.Now, Environment.UserName, Environment.MachineName, AppUpdate.FolderVersion(Here), update);
                await Task.Run(() => AppUpdate.AppendInstallLog(Here, line));
                Start(Path.Combine(target, ExeName), update ? [.. WhatsNewArgs(oldNotes), .. files] : files);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(window, $"The update couldn't be installed in {target}. The copy there is as it was.\n\n{ex.Message}",
                "PurpleStreamPDF update", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            // A failed or cancelled update leaves no staged copy of the whole app lying about.
            if (staging != null && Directory.Exists(staging))
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Stage clears it next time
            window.Close();
        }
        return true;
    }

    /// <summary>
    /// After an update: the changes since the old copy's version, in a file for the updated copy to show as it opens
    /// (--whats-new). None when there's nothing new to tell, or the file can't be written: the update matters more.
    /// </summary>
    static string[] WhatsNewArgs(string? oldNotes)
    {
        var sections = WhatsNew.Since(oldNotes, WhatsNew.Read(Here), AppUpdate.FolderVersion(Here));
        if (sections.Count == 0) return [];
        try
        {
            string path = Path.Combine(Path.GetTempPath(), $"PurpleStreamPDF-whats-new-{Guid.NewGuid():N}.md");
            File.WriteAllText(path, WhatsNew.Write(sections));
            return ["--whats-new", path];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Starts the exe with the files; true if it started, otherwise says why.</summary>
    static bool Start(string exePath, string[] args)
    {
        try
        {
            // In its own folder: one started in the folder being updated would stop the update renaming it.
            Process.Start(new ProcessStartInfo(exePath, args) { WorkingDirectory = Path.GetDirectoryName(exePath)! })?.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't start {exePath}.\n\n{ex.Message}", "PurpleStreamPDF update", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>
    /// Settings ▸ Updates: makes a release folder on the server the central version, by writing its central.txt. Only
    /// someone who can write to that folder can do it; the folder's permissions are the protection.
    /// </summary>
    public static void SetCentralFolder(Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "The folder on the server that holds the latest release" };
        if (dialog.ShowDialog(owner) != true) return;
        string folder = dialog.FolderName;
        if (!File.Exists(Path.Combine(folder, ExeName)) || AppUpdate.FolderVersion(folder) is not { } version)
        {
            MessageBox.Show(owner, $"{folder} has no {ExeName} and {AppUpdate.VersionFile} in it. Copy a release build there first.", "Central folder");
            return;
        }
        if (MessageBox.Show(owner, $"Make {AppUpdate.ToNetworkPath(folder)} the central version ({version})?\n\nCopies taken from this folder update from it, " +
            "and anyone who opens PurpleStreamPDF here gets a copy on their desktop.", "Central folder", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        try
        {
            string central = AppUpdate.MakeCentral(folder);
            MessageBox.Show(owner, $"{central} is now the central version. To release a new version, copy the new build over it: {AppUpdate.CentralFile} stays.", "Central folder");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(owner, $"Couldn't write {AppUpdate.CentralFile} there: {ex.Message}", "Central folder", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
