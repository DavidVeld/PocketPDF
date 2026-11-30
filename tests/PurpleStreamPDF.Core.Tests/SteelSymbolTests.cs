namespace PurpleStreamPDF.Core.Tests;

public class SteelSymbolTests
{
    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Symbols", "Steel");

    /// <summary>Overall size of everything in the drawing: polylines and circles.</summary>
    static (double Width, double Depth) Size(DxfDrawing drawing)
    {
        var xs = drawing.Polylines.SelectMany(p => p.Points.Select(point => point.X))
            .Concat(drawing.Circles.SelectMany(c => new[] { c.Center.X - c.Radius, c.Center.X + c.Radius })).ToList();
        var ys = drawing.Polylines.SelectMany(p => p.Points.Select(point => point.Y))
            .Concat(drawing.Circles.SelectMany(c => new[] { c.Center.Y - c.Radius, c.Center.Y + c.Radius })).ToList();
        return (xs.Max() - xs.Min(), ys.Max() - ys.Min());
    }

    [Theory]
    [InlineData("UB 305x165x40", 165.0, 303.4)]
    [InlineData("UB 406x178x60", 177.9, 406.4)]
    [InlineData("UC 203x203x46", 203.6, 203.2)]
    [InlineData("UC 254x254x73", 254.6, 254.1)]
    [InlineData("SHS 100x100x5", 100, 100)]
    [InlineData("SHS 150x150x8", 150, 150)]
    [InlineData("CHS 114.3x5", 114.3, 114.3)]
    [InlineData("CHS 168.3x8", 168.3, 168.3)]
    public void Shipped_steel_symbols_read_back_at_their_section_size(string name, double width, double depth)
    {
        var drawing = DxfReader.Read(Path.Combine(Folder, name + ".dxf"));
        var size = Size(drawing);
        Assert.Equal(width, size.Width, 1);
        Assert.Equal(depth, size.Depth, 1);
        Assert.Empty(drawing.Skipped);
        Assert.All(drawing.Polylines, polyline => Assert.True(polyline.Closed));
    }

    [Fact]
    public void An_I_section_is_one_closed_outline_with_its_web_and_root_radii()
    {
        var section = SteelSections.ISection(303.4, 165.0, 6.0, 10.2, 8.9);
        var outline = Assert.Single(section.Polylines).Points;
        // The web's faces are 3 mm either side of the middle, between the root radii.
        Assert.Contains(outline, point => Math.Abs(point.X - 3) < 1e-9 && Math.Abs(point.Y) < 151.7 - 10.2 - 8.9 + 1e-9);
        Assert.Contains(outline, point => Math.Abs(point.X + 3) < 1e-9);
        // A root radius: every arc point lies 8.9 from its centre, at the web's side and the flange's inside face.
        var center = new DxfPoint(3 + 8.9, -151.7 + 10.2 + 8.9);
        var arc = outline.Where(point => point.X > 3 && point.X < 3 + 8.9 && point.Y < 0 && point.Y > -151.7 + 10.2).ToList();
        Assert.NotEmpty(arc);
        Assert.All(arc, point => Assert.Equal(8.9, Math.Sqrt(Math.Pow(point.X - center.X, 2) + Math.Pow(point.Y - center.Y, 2)), 6));
    }

    [Fact]
    public void Hollow_sections_have_an_outer_and_an_inner_face()
    {
        var shs = SteelSections.Shs(100, 5);
        Assert.Equal(2, shs.Polylines.Count);
        Assert.Equal(90, Size(new DxfDrawing { Polylines = { shs.Polylines[1] } }).Width, 6);
        var chs = SteelSections.Chs(114.3, 5);
        Assert.Equal([57.15, 52.15], chs.Circles.Select(circle => Math.Round(circle.Radius, 6)));
    }
}
