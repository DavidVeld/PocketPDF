using System.Globalization;

namespace PurpleStreamPDF.Core.Tests;

public class SymbolScriptTests
{
    public static TheoryData<string, string, DxfDrawing> Shapes => new()
    {
        { "UB", "UB 305x165x40", SteelSections.ISection(303.4, 165.0, 6.0, 10.2, 8.9) },
        { "PFC", "PFC 100x50x10", SteelSections.Channel(100, 50, 5, 8.5, 9) },
        { "EA", "EA 90x90x7", SteelSections.Angle(90, 90, 7, 11, 5.5) },
        { "RHS", "RHS 50x30x3", SteelSections.Rhs(50, 30, 3) },
        { "CHS", "CHS 21.3x2.6", SteelSections.Chs(21.3, 2.6) },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void Each_kind_of_steel_script_draws_the_same_as_the_built_in_shape(string family, string name, DxfDrawing expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("nl-NL"); // a decimal comma must not change how 7.6 reads
        try
        {
            var drawing = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", family, family + ".script"))
                .Single(symbol => symbol.Name == name).Drawing;
            Assert.Equal(expected.Polylines.Count, drawing.Polylines.Count);
            // The built-in shapes are centred on their extents; angles and channels are set out from their centroid instead.
            var (dx, dy) = expected.Polylines.Count == 0 ? (0, 0)
                : (drawing.Polylines[0].Points.Min(p => p.X) - expected.Polylines[0].Points.Min(p => p.X), drawing.Polylines[0].Points.Min(p => p.Y) - expected.Polylines[0].Points.Min(p => p.Y));
            Assert.All(expected.Polylines.Zip(drawing.Polylines), pair =>
            {
                Assert.True(pair.Second.Closed);
                Assert.Equal(pair.First.Points.Count, pair.Second.Points.Count);
                Assert.All(pair.First.Points.Zip(pair.Second.Points), point =>
                {
                    Assert.Equal(point.First.X + dx, point.Second.X, 9);
                    Assert.Equal(point.First.Y + dy, point.Second.Y, 9);
                });
            });
            Assert.Equal(expected.Circles, drawing.Circles);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData("EA", "EA 90x90x7", 24.5, 24.5)] // published c 2.45 cm
    [InlineData("EA", "EA 200x100x15", 71.6, 22.2)] // cy 7.16 cm, cz 2.22 cm
    [InlineData("UKA", "UKA 200x150x18", 63.3, 38.5)] // cy 6.33 cm, cz 3.85 cm
    [InlineData("PFC", "PFC 430x100x64", 215, 26.2)] // c 2.62 cm from the back of the web, half way up
    public void Angles_and_channels_are_set_out_from_their_centroid(string family, string name, double up, double across)
    {
        var symbols = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", family, family + ".script"));
        Assert.All(symbols, symbol =>
        {
            var (x, y) = DxfPlacement.Centroid([symbol.Drawing.Polylines[0].Points]);
            Assert.True(Math.Abs(x) <= 0.051 && Math.Abs(y) <= 0.051, $"{symbol.Name}: centroid at {x:F3},{y:F3}"); // c rounded to the 0.1 mm of the tables
        });
        var outline = symbols.Single(symbol => symbol.Name == name).Drawing.Polylines[0].Points;
        Assert.Equal(-across, outline.Min(p => p.X), 6); // the heel or the back of the web
        Assert.Equal(-up, outline.Min(p => p.Y), 6);
    }

    [Fact]
    public void A_size_can_name_its_own_family()
    {
        var symbols = SymbolScript.Run("size 127x76x13 h=127\nsize UKB 610x178x82 h=598.6\nmove 0 0\nline 0 h", "UB");
        Assert.Equal(["UB 127x76x13", "UKB 610x178x82"], symbols.Select(symbol => symbol.Name));
        Assert.Equal(598.6, symbols[1].Drawing.Polylines[0].Points[1].Y);

        // The shipped UB range: the sizes marked + in the tables are the UKB among them, in serial order.
        var ub = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", "UB", "UB.script")).Select(symbol => symbol.Name).ToList();
        Assert.Equal(16, ub.Count(name => name.StartsWith("UKB ")));
        Assert.Equal(["UB 406x140x46", "UKB 406x140x53", "UB 406x178x54"], ub.SkipWhile(name => name != "UB 406x140x46").Take(3));
        var uc = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", "UC", "UC.script")).Select(symbol => symbol.Name).ToList();
        Assert.Equal(["UKC 152x152x44", "UKC 152x152x51", "UKC 203x203x100", "UKC 203x203x113", "UKC 203x203x127"], uc.Where(name => name.StartsWith("UKC ")));
    }

    [Fact]
    public void Without_sizes_a_script_draws_one_symbol_with_whole_number_sums_worked_out_exactly()
    {
        var (name, drawing) = Assert.Single(SymbolScript.Run("move 0 0\nline 1/2 0\nclose\ncircle 0 0 3", "Mark"));
        Assert.Equal("Mark", name);
        Assert.Equal(0.5, Assert.Single(drawing.Polylines).Points[1].X);
        Assert.Equal(3, Assert.Single(drawing.Circles).Radius);
    }

    [Theory]
    [InlineData("size A b=2\nline x 0", "line 2: x has no value")]
    [InlineData("size A b=2\nline b", "line 2: line takes 2 numbers")]
    [InlineData("size A b=2\n\nfly b b", "line 3: fly isn't a command")]
    [InlineData("size A b=2\nline b* 0", "line 2: can't work out b*")]
    public void A_mistake_names_its_line(string script, string message) =>
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => SymbolScript.Run(script, "S")).Message);

    [Theory]
    [InlineData("Breakline", 0)]
    [InlineData("Section", 1)]
    [InlineData("Round target", 2)]
    [InlineData("Square target", 2)]
    [InlineData("Gridline", 0)]
    public void The_shipped_annotation_symbols_are_paper_sized_and_placed_as_drawn(string file, int fills)
    {
        var (name, drawing) = Assert.Single(SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", file + ".script")));
        Assert.Equal(file, name);
        Assert.True(drawing.Paper);
        Assert.Equal(fills, drawing.Polylines.Count(polyline => polyline.Filled && polyline.Closed));
        Assert.Same(drawing, DxfPlacement.AsSymbol(drawing)); // no centre lines or hatch added
    }

    [Fact]
    public void A_filled_line_is_placed_filled_in_the_line_colour()
    {
        var (_, drawing) = Assert.Single(SymbolScript.Run("move 0 0\nline 1 0\nline 0 1\nfill\nmove 0 0\nline 0 -1", "S"));
        var lines = DxfPlacement.ToMarkups(drawing, new PageGeometry(0, 0, 842, 595, 0), new(100, 100), 1, 0, "#FF0000", 1).Cast<CadLineMarkup>().ToList();
        Assert.Equal(["#FF0000", null], lines.Select(line => line.FillColor));
        Assert.True(lines[0].Closed);
    }
}
