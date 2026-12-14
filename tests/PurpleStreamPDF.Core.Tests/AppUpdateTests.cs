namespace PurpleStreamPDF.Core.Tests;

public class AppUpdateTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("AppUpdateTests").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Folder(string name, string? version, params string[] files)
    {
        string folder = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(folder, "Symbols"));
        foreach (string file in files) File.WriteAllText(Path.Combine(folder, file), name);
        if (version != null) File.WriteAllText(Path.Combine(folder, AppUpdate.VersionFile), version + "\r\n");
        return folder;
    }

    [Fact]
    public void A_copy_of_the_central_folder_is_local_and_reads_its_version()
    {
        string central = Folder("central", "0.1.52", "App.exe");
        Assert.Null(AppUpdate.CentralFolder(central));

        string named = AppUpdate.MakeCentral(central + "\\");

        Assert.Equal(central, named);
        Assert.True(AppUpdate.SameFolder(AppUpdate.CentralFolder(central)!, central + "\\"));
        Assert.False(AppUpdate.SameFolder(central, Folder("local", null)));
        Assert.Equal(new Version(0, 1, 52), AppUpdate.FolderVersion(central));
        Assert.True(AppUpdate.FolderVersion(central) > new Version(0, 1, 9)); // compared as numbers, not text
        Assert.Null(AppUpdate.FolderVersion(Path.Combine(_root, "nowhere")));
    }

    [Fact]
    public void Updating_replaces_the_local_copy_with_the_central_one()
    {
        string central = Folder("central", "0.1.52", "App.exe", "New.dll");
        File.WriteAllText(Path.Combine(central, "Symbols", "UB.script"), "UB");
        string local = Folder("local", "0.1.50", "App.exe", "Gone.dll");
        var reports = new List<(long Done, long Total)>();

        string staging = AppUpdate.Stage(central, local, "App.exe", new SyncProgress(reports.Add));
        Assert.Equal(new Version(0, 1, 50), AppUpdate.FolderVersion(local)); // untouched until replaced
        AppUpdate.Replace(local, staging);

        Assert.Equal(new Version(0, 1, 52), AppUpdate.FolderVersion(local));
        Assert.Equal("UB", File.ReadAllText(Path.Combine(local, "Symbols", "UB.script")));
        Assert.False(File.Exists(Path.Combine(local, "Gone.dll")));
        Assert.False(Directory.Exists(staging));
        Assert.False(Directory.Exists(local + ".old"));
        Assert.Equal(reports[^1].Total, reports[^1].Done);
    }

    [Fact]
    public void A_folder_that_isnt_a_copy_of_the_app_is_never_replaced()
    {
        string central = Folder("central", "0.1.52", "App.exe");
        string someonesFiles = Folder("PurpleStreamPDF", null, "Notes.txt");

        Assert.Throws<IOException>(() => AppUpdate.Stage(central, someonesFiles, "App.exe", new SyncProgress(_ => { })));
        Assert.True(File.Exists(Path.Combine(someonesFiles, "Notes.txt")));
    }

    [Fact]
    public void A_running_copy_is_left_as_it_was()
    {
        string central = Folder("central", "0.1.52", "App.exe");
        string local = Folder("local", "0.1.50", "App.exe");
        string staging = AppUpdate.Stage(central, local, "App.exe", new SyncProgress(_ => { }));

        using (File.OpenRead(Path.Combine(local, "App.exe"))) // as a running program holds its exe
            Assert.ThrowsAny<Exception>(() => AppUpdate.Replace(local, staging));

        Assert.Equal(new Version(0, 1, 50), AppUpdate.FolderVersion(local));
        AppUpdate.Replace(local, staging); // once it's closed
        Assert.Equal(new Version(0, 1, 52), AppUpdate.FolderVersion(local));
    }

    [Fact]
    public void A_staged_copy_that_cant_be_moved_in_puts_the_old_one_back()
    {
        string central = Folder("central", "0.1.52", "App.exe");
        string local = Folder("local", "0.1.50", "App.exe");
        string staging = AppUpdate.Stage(central, local, "App.exe", new SyncProgress(_ => { }));

        using (File.OpenRead(Path.Combine(staging, "App.exe"))) // as a virus scanner looks at a new exe
            Assert.ThrowsAny<Exception>(() => AppUpdate.Replace(local, staging));

        Assert.Equal(new Version(0, 1, 50), AppUpdate.FolderVersion(local));
        AppUpdate.Replace(local, staging); // the retry still has a copy to fall back on
        Assert.Equal(new Version(0, 1, 52), AppUpdate.FolderVersion(local));
    }

    [Fact]
    public void Installs_are_logged_in_the_central_folder_and_the_log_stays_there()
    {
        string central = Folder("central", "0.1.52", "App.exe");
        string first = AppUpdate.InstallLogLine(new DateTime(2026, 12, 14, 9, 5, 0), "user1", "PC1", new Version(0, 1, 52), update: false);
        string second = AppUpdate.InstallLogLine(new DateTime(2026, 12, 15, 17, 30, 0), "user2", "PC2", null, update: true);

        Assert.True(AppUpdate.AppendInstallLog(central, first)); // makes the folder and the file
        Assert.True(AppUpdate.AppendInstallLog(central, second)); // adds to them

        string log = Path.Combine(central, AppUpdate.InstallLogFolder, AppUpdate.InstallLogFile);
        Assert.Equal(["2026-12-14 09:05\tuser1\tPC1\t0.1.52\tinstalled", "2026-12-15 17:30\tuser2\tPC2\t?\tupdated"], File.ReadAllLines(log));

        string local = Path.Combine(_root, "local");
        AppUpdate.Replace(local, AppUpdate.Stage(central, local, "App.exe", new SyncProgress(_ => { })));
        Assert.True(File.Exists(Path.Combine(local, "App.exe")));
        Assert.False(Directory.Exists(Path.Combine(local, AppUpdate.InstallLogFolder))); // nobody's desktop gets the log
    }

    [Fact]
    public void A_log_that_cant_be_written_doesnt_stop_an_install()
    {
        string notAFolder = Path.Combine(_root, "file.txt");
        File.WriteAllText(notAFolder, "");
        Assert.False(AppUpdate.AppendInstallLog(notAFolder, "line"));
    }

    /// <summary>Progress&lt;T&gt; reports on the thread pool; this one straight away, so the test sees every report.</summary>
    sealed class SyncProgress(Action<(long, long)> report) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) => report(value);
    }
}
