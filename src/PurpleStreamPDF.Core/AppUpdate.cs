using System.Runtime.InteropServices;
using System.Text;

namespace PurpleStreamPDF.Core;

/// <summary>
/// Updating from a central folder on a server. That folder holds the latest release build, with <see cref="CentralFile"/>
/// naming the folder itself and <see cref="VersionFile"/> (written by every build) its version. A copy of the folder
/// anywhere else finds a central folder that isn't its own: it is a local copy, and updates from there.
/// </summary>
public static class AppUpdate
{
    public const string CentralFile = "central.txt";
    public const string VersionFile = "version.txt";

    /// <summary>
    /// A hidden subfolder of the central folder with <see cref="InstallLogFile"/>, a line for every install and update
    /// made from there. Made on the server the first time someone installs, never part of a build, so copying a new
    /// build over the central folder leaves it alone, and never copied to the desktop.
    /// </summary>
    public const string InstallLogFolder = "Installs";
    public const string InstallLogFile = "installs.txt";

    /// <summary>The central folder named in the folder's central.txt; null if it has none (a build not handed out from a server).</summary>
    public static string? CentralFolder(string folder) =>
        ReadText(Path.Combine(folder, CentralFile)) is { Length: > 0 } central ? central : null;

    /// <summary>The version in the folder's version.txt; null if it has none or it can't be read (a server out of reach).</summary>
    public static Version? FolderVersion(string folder) =>
        Version.TryParse(ReadText(Path.Combine(folder, VersionFile)), out var version) ? version : null;

    static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Makes the folder the central one: its central.txt names it, as a network path if it's on a mapped drive.</summary>
    public static string MakeCentral(string folder)
    {
        string central = Path.TrimEndingDirectorySeparator(ToNetworkPath(Path.GetFullPath(folder)));
        File.WriteAllText(Path.Combine(folder, CentralFile), central);
        return central;
    }

    /// <summary>Whether two paths are the same folder, a mapped drive letter and its network path alike.</summary>
    public static bool SameFolder(string a, string b) =>
        string.Equals(Normal(a), Normal(b), StringComparison.OrdinalIgnoreCase);

    static string Normal(string folder) => Path.TrimEndingDirectorySeparator(ToNetworkPath(Path.GetFullPath(folder)));

    /// <summary>S:\Releases as \\server\share\Releases when S: is a mapped network drive; any other path as it is.</summary>
    public static string ToNetworkPath(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 2 || path[1] != ':') return path;
        var share = new StringBuilder(512);
        int length = share.Capacity;
        return WNetGetConnection(path[..2], share, ref length) == 0 ? share + path[2..] : path;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

    /// <summary>
    /// Copies the folder <paramref name="from"/> next to <paramref name="target"/>, as target.update, reporting bytes
    /// copied and the total. The slow copy from the server goes there first, so a dropped connection leaves the old
    /// copy as it was. Refuses a target that exists and isn't a copy of the app (no <paramref name="exeName"/> in it):
    /// <see cref="Replace"/> would delete it.
    /// </summary>
    public static string Stage(string from, string target, string exeName, IProgress<(long Done, long Total)> progress)
    {
        if (Directory.Exists(target) && !File.Exists(Path.Combine(target, exeName)))
            throw new IOException($"{target} is already there and isn't a copy of {exeName}: move it out of the way first.");
        string staging = Path.TrimEndingDirectorySeparator(target) + ".update";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); // left by an update that failed
        var files = new DirectoryInfo(from).GetFiles("*", SearchOption.AllDirectories)
            .Where(file => !InInstallLog(from, file.FullName)).ToArray();
        long total = files.Sum(file => file.Length), done = 0;
        foreach (var file in files)
        {
            string to = Path.Combine(staging, Path.GetRelativePath(from, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            file.CopyTo(to);
            progress.Report((done += file.Length, total));
        }
        return staging;
    }

    /// <summary>
    /// Puts the staged copy in the target's place. Throws IOException or UnauthorizedAccessException while the old copy
    /// is still running (Windows won't rename a folder with a program open in it), leaving both as they were.
    /// </summary>
    public static void Replace(string target, string staging)
    {
        target = Path.TrimEndingDirectorySeparator(target);
        string old = target + ".old";
        if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
        if (Directory.Exists(target)) Directory.Move(target, old);
        try { Directory.Move(staging, target); }
        catch when (Directory.Exists(old) && !Directory.Exists(target))
        {
            Directory.Move(old, target); // put the old copy back: the next attempt would delete it as left over
            throw;
        }
        try { Directory.Delete(old, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // a file still let go of: removed next update
    }

    static bool InInstallLog(string folder, string path) =>
        Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]
            .Equals(InstallLogFolder, StringComparison.OrdinalIgnoreCase);

    /// <summary>A line of the install log: when (local time), who, on which computer, which version, installed or updated.</summary>
    public static string InstallLogLine(DateTime when, string user, string computer, Version? version, bool update) =>
        string.Join('\t', when.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), user, computer,
            version?.ToString() ?? "?", update ? "updated" : "installed");

    /// <summary>
    /// Adds the line to the central folder's install log, making the hidden folder and the file if they aren't there.
    /// Never throws: a log that can't be written (no write access, server gone) mustn't stop an install. Retries for a
    /// moment while someone else installing at the same time has the file open. True if the line was written.
    /// </summary>
    public static bool AppendInstallLog(string centralFolder, string line)
    {
        try
        {
            var folder = new DirectoryInfo(Path.Combine(centralFolder, InstallLogFolder));
            if (!folder.Exists)
            {
                folder.Create();
                if (OperatingSystem.IsWindows()) folder.Attributes |= FileAttributes.Hidden;
            }
            string file = Path.Combine(folder.FullName, InstallLogFile);
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.AppendAllText(file, line + Environment.NewLine);
                    return true;
                }
                catch (IOException) when (attempt < 10) { Thread.Sleep(200); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
