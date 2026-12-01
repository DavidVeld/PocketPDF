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
            Assert.All(expected.Polylines.Zip(drawing.Polylines), pair =>
            {
                Assert.True(pair.Second.Closed);
                Assert.Equal(pair.First.Points.Count, pair.Second.Points.Count);
                Assert.All(pair.First.Points.Zip(pair.Second.Points), point =>
                {
                    Assert.Equal(point.First.X, point.Second.X, 9);
                    Assert.Equal(point.First.Y, point.Second.Y, 9);
                });
            });
            Assert.Equal(expected.Circles, drawing.Circles);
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
