namespace PurpleStreamPDF.Core.Tests;

public class CompanyColoursTests
{
    [Fact]
    public void The_default_file_lists_the_material_key_and_skips_its_notes()
    {
        var colours = CompanyColours.Parse(CompanyColours.DefaultText);
        Assert.Equal(15, colours.Count);
        Assert.Equal(("#E1D5E7", "Existing structure"), colours[0]);
        Assert.Equal(("#00994C", "Steel reused"), colours[^1]);
    }

    [Fact]
    public void A_colour_line_is_read_however_it_is_written_and_others_are_skipped()
    {
        var colours = CompanyColours.Parse("Heading\r\n  #ff5722   Steel  \r\n#12345 too short\r\n#ABCDEF\r\n#ABCDEFAB not a colour\r\n");
        Assert.Equal([("#FF5722", "Steel"), ("#ABCDEF", "#ABCDEF")], colours);
    }
}
