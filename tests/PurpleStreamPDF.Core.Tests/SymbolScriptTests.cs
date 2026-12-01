using System.Globalization;

namespace PurpleStreamPDF.Core.Tests;

public class SymbolScriptTests
{
    [Fact]
    public void The_UB_script_draws_every_size_the_same_as_the_built_in_I_section()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("nl-NL"); // a decimal comma must not change how 7.6 reads
        try
        {
            var symbols = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", "UB (script)", "UB.script"));
            Assert.Equal(78, symbols.Count);
            var (name, drawing) = symbols.Single(symbol => symbol.Name == "UB 305x165x40");
            var expected = Assert.Single(SteelSections.ISection(303.4, 165.0, 6.0, 10.2, 8.9).Polylines);
            var outline = Assert.Single(drawing.Polylines);
            Assert.True(outline.Closed);
            Assert.Equal(expected.Points.Count, outline.Points.Count);
            Assert.All(expected.Points.Zip(outline.Points), pair =>
            {
                Assert.Equal(pair.First.X, pair.Second.X, 9);
                Assert.Equal(pair.First.Y, pair.Second.Y, 9);
            });
            // Every size matches its stored drawing in Steel\UB.
            Assert.All(symbols, symbol =>
            {
                var stored = Assert.Single(DxfReader.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel", "UB", symbol.Name + ".dxf")).Polylines).Points;
                Assert.All(stored.Zip(Assert.Single(symbol.Drawing.Polylines).Points), pair => Assert.True(Math.Abs(pair.First.X - pair.Second.X) < 1e-5 && Math.Abs(pair.First.Y - pair.Second.Y) < 1e-5, symbol.Name));
            });
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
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
}
