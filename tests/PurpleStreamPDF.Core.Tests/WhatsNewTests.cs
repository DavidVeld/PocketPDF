namespace PurpleStreamPDF.Core.Tests;

public class WhatsNewTests
{
    const string Notes = """
        # What's new
        Some words about the file, left out.

        ## Next
        - Export to Word
          with tables and pictures
        * Snap to quadrants

        ## 0.1.200
        - Ctrl+wheel steps through pages
        """;

    [Fact]
    public void Reads_a_section_per_version_with_its_changes()
    {
        var sections = WhatsNew.Parse(Notes.Replace("\n", "\r\n"));

        Assert.Equal(["Next", "0.1.200"], sections.Select(section => section.Heading));
        Assert.Equal(["Export to Word with tables and pictures", "Snap to quadrants"], sections[0].Items);
        Assert.Equal(["Ctrl+wheel steps through pages"], sections[1].Items);
        Assert.Empty(WhatsNew.Parse(null));
    }

    [Fact]
    public void After_an_update_shows_only_the_lines_the_old_copy_did_not_have()
    {
        const string old = """
            ## Next
            - Ctrl+wheel steps  through pages
            - snap to quadrants
            """;

        var sections = WhatsNew.Since(old, Notes, new Version(0, 1, 240));

        // Next is named as the new version; lines seen before are left out, wherever they were and whatever their spacing or case.
        var section = Assert.Single(sections);
        Assert.Equal("0.1.240", section.Heading);
        Assert.Equal(["Export to Word with tables and pictures"], section.Items);
        Assert.Equal("Version 0.1.240", WhatsNew.Title(section.Heading));
    }

    [Fact]
    public void Every_version_skipped_is_covered()
    {
        var sections = WhatsNew.Since("## 0.1.150\n- Older change\n", Notes, new Version(0, 1, 240));

        Assert.Equal(["0.1.240", "0.1.200"], sections.Select(section => section.Heading));
    }

    [Fact]
    public void A_copy_from_before_the_notes_gets_only_the_newest_section_and_nothing_new_gets_nothing()
    {
        Assert.Equal(["0.1.240"], WhatsNew.Since(null, Notes, new Version(0, 1, 240)).Select(section => section.Heading));
        Assert.Empty(WhatsNew.Since(Notes, Notes, new Version(0, 1, 240)));
        Assert.Empty(WhatsNew.Since(Notes, null, null));
    }

    [Fact]
    public void Notes_written_for_the_updated_copy_read_back_the_same()
    {
        var sections = WhatsNew.Since(null, Notes, new Version(0, 1, 240));

        var read = WhatsNew.Parse(WhatsNew.Write(sections));

        Assert.Equal(sections.Select(section => (section.Heading, string.Join("|", section.Items))),
            read.Select(section => (section.Heading, string.Join("|", section.Items))));
        Assert.Equal("Next", WhatsNew.Latest(Notes, null, 1)[0].Heading); // no version known: left as written
    }

    [Fact]
    public void Reads_the_notes_next_to_the_program_and_the_app_ships_some()
    {
        string folder = Directory.CreateTempSubdirectory("WhatsNewTests").FullName;
        try
        {
            Assert.Null(WhatsNew.Read(folder));
            File.WriteAllText(Path.Combine(folder, WhatsNew.FileName), Notes);
            Assert.Equal(Notes, WhatsNew.Read(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }

        string shipped = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "PurpleStreamPDF", WhatsNew.FileName);
        var latest = WhatsNew.Parse(File.ReadAllText(shipped));
        Assert.NotEmpty(latest);
        Assert.All(latest, section => Assert.NotEmpty(section.Items));
    }
}
