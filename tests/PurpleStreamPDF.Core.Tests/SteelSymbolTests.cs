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

    /// <summary>A family's shipped sizes, drawn by its script (Steel\UB\UB.script).</summary>
    static List<(string Name, DxfDrawing Drawing)> Family(string family) => SymbolScript.Read(Path.Combine(Folder, family, family + ".script"));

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
        var drawing = Family(name.Split(' ')[0]).Single(symbol => symbol.Name == name).Drawing;
        var size = Size(drawing);
        Assert.Equal(width, size.Width, 1);
        Assert.Equal(depth, size.Depth, 1);
        Assert.All(drawing.Polylines, polyline => Assert.True(polyline.Closed));
    }

    [Theory]
    [InlineData("UB", 107, 1, 1.1)] // 127x76x13 up to 1016x305x584, the 16 UKB among them; 914x305x576 is 993 deep
    [InlineData("UC", 46, 1, 1.7)] // 152x152x23 up to 356x406x1299, which is 600 deep; the 5 UKC among them
    [InlineData("SHS", 151, 2, 1.0)] // 40x40x3 up to 400x400x20: outer and inner faces, exactly the size named
    [InlineData("CHS", 158, 2, 1.0)] // 21.3x2.6 up to 508x16: outer and inner circles, diameter x wall
    [InlineData("RHS", 265, 2, 1.0)] // 50x30x3 up to 500x300x20
    [InlineData("PFC", 16, 1, 1.0)] // 100x50x10 up to 430x100x64
    [InlineData("EA", 32, 1, 1.0)] // 90x90x7 up to 200x200x24: legs x thickness
    [InlineData("UKA", 9, 1, 1.0)]
    [InlineData("HEA", 24, 1, 1.0)] // HEA 100 (96 deep) up to HEA 1000: named by depth only
    [InlineData("HEB", 24, 1, 1.0)]
    [InlineData("HEM", 24, 1, 1.2)] // HEM 100 is 120 deep
    [InlineData("IPE", 18, 1, 1.0)] // IPE 80 up to IPE 600
    public void The_full_UK_range_ships_each_as_closed_outlines_of_about_its_nominal_size(string family, int count, int outlines, double deepest)
    {
        var symbols = Family(family);
        Assert.Equal(count, symbols.Count);
        Assert.All(symbols, symbol =>
        {
            var (name, drawing) = symbol;
            Assert.Equal(outlines, drawing.Polylines.Count + drawing.Circles.Count);
            Assert.All(drawing.Polylines, polyline => Assert.True(polyline.Closed));
            // "UB 457x191x67": the real depth and width against the nominal ones; heavy sections run deeper than their serial size.
            var nominal = name.Split(' ')[1].Split('x')
                .Select(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var size = Size(drawing);
            Assert.InRange(size.Depth / nominal[0], 0.9, deepest);
            if (nominal.Length == 1) return; // "HEA 100", "IPE 80": no width in the name
            double width = family == "CHS" ? nominal[0] : nominal[1]; // a CHS is named by its diameter and wall
            Assert.InRange(size.Width / width, 0.9, family == "UC" ? 1.2 : 1.1); // UC 356x406x1299 is 476 wide
        });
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
    public void A_channel_has_its_web_on_the_left_and_its_toes_open_to_the_right()
    {
        var outline = Assert.Single(SteelSections.Channel(430, 100, 11, 19, 15).Polylines).Points;
        Assert.Equal(-50, outline.Min(point => point.X), 9); // the back of the web
        Assert.Contains(outline, point => Math.Abs(point.X - (-50 + 11)) < 1e-9 && Math.Abs(point.Y) < 215 - 19 - 15 + 1e-9); // its inside face
        Assert.Contains(outline, point => point is { X: 50, Y: 215 - 19 }); // the top flange's toe
        Assert.DoesNotContain(outline, point => point.X > 0 && Math.Abs(point.Y) < 215 - 19 - 1e-9); // nothing between the toes
    }

    [Fact]
    public void An_angle_has_its_heel_bottom_left_and_its_legs_as_long_and_thick_as_named()
    {
        var angle = SteelSections.Angle(150, 75, 10, 12, 6);
        Assert.Equal((75, 150), Size(angle));
        var outline = Assert.Single(angle.Polylines).Points;
        Assert.Equal(new DxfPoint(-37.5, -75), outline[0]); // the heel
        Assert.DoesNotContain(outline, point => point.X > -37.5 + 10 + 12 + 1e-9 && point.Y > -75 + 10 + 12 + 1e-9); // nothing between the legs beyond the root radius
        Assert.Contains(outline, point => point is { X: 37.5, Y: -75 + 10 - 6 }); // the horizontal leg's toe, before its radius
        Assert.Contains(outline, point => Math.Abs(point.X - (-37.5 + 10)) < 1e-9 && Math.Abs(point.Y - (75 - 6)) < 1e-9); // the vertical one's
    }

    [Fact]
    public void A_rectangular_hollow_section_is_as_deep_and_wide_as_named()
    {
        var rhs = SteelSections.Rhs(200, 100, 5);
        Assert.Equal((100, 200), Size(rhs));
        Assert.Equal((90, 190), Size(new DxfDrawing { Polylines = { rhs.Polylines[1] } }));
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

    [Fact]
    public void A_symbol_comes_with_centre_lines_through_its_middle_and_its_section_hatched()
    {
        var symbol = DxfPlacement.AsSymbol(SteelSections.ISection(303.4, 165.0, 6.0, 10.2, 8.9));
        Assert.Equal(3, symbol.Polylines.Count); // the outline and two centre lines
        Assert.Contains(symbol.Polylines, line => line.Points is [{ Y: 0 } a, { Y: 0 } b] && a.X < -82.5 && b.X > 82.5);
        Assert.Contains(symbol.Polylines, line => line.Points is [{ X: 0 } a, { X: 0 } b] && a.Y < -151.7 && b.Y > 151.7);
        Assert.Single(Assert.Single(symbol.Hatches)); // the outline, no holes

        Assert.Equal(2, Assert.Single(DxfPlacement.AsSymbol(SteelSections.Shs(100, 5)).Hatches).Count); // outer face, inner face as a hole
        Assert.Equal(2, Assert.Single(DxfPlacement.AsSymbol(SteelSections.Chs(114.3, 5)).Hatches).Count);
    }

    [Fact]
    public void A_placed_symbols_centre_lines_are_thin_whatever_weight_is_picked()
    {
        var page = new PageGeometry(0, 0, 595, 842, 0);
        var lines = DxfPlacement.ToMarkups(DxfPlacement.AsSymbol(SteelSections.Shs(100, 5)), page, new(300, 400), 1, 0, "#000000", 2)
            .OfType<CadLineMarkup>().ToList();
        Assert.Equal([2, 2, 0.25, 0.25], lines.Select(line => line.LineWidth)); // outer and inner faces, then the two centre lines
        Assert.Equal([AreaLineStyle.Solid, AreaLineStyle.Solid, AreaLineStyle.DashDot, AreaLineStyle.DashDot], lines.Select(line => line.Style)); // centre lines as gridlines
        Assert.All(lines, line => Assert.Equal(1, line.DashMmPerPoint)); // dashes sized for the scale placed at
    }

    [Fact]
    public void A_hollow_section_is_hatched_in_its_wall_only()
    {
        var page = new PageGeometry(0, 0, 595, 842, 0);
        var placed = DxfPlacement.ToMarkups(DxfPlacement.AsSymbol(SteelSections.Shs(100, 5)), page, new(300, 400), 1, 0, "#000000", 1);
        var strokes = CadGeometry.HatchStrokes(Assert.Single(placed.OfType<CadHatchMarkup>()));
        Assert.NotEmpty(strokes);
        // The hollow is 90 mm across at 1 mm a point (its corners rounded): no hatch line runs through it.
        Assert.All(strokes, stroke => Assert.False(Math.Abs((stroke.A.X + stroke.B.X) / 2 - 300) < 40 && Math.Abs((stroke.A.Y + stroke.B.Y) / 2 - 400) < 40));
    }
}
