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
    [InlineData("move 0 0\nrepeat 2\nline i 0", "line 2: repeat needs an end, with no repeat inside")]
    [InlineData("move 0 0\nend", "line 2: end without a repeat")]
    [InlineData("move 0 0\nrepeat 1000000\nline i 0\nend", "line 2: repeat 1000000 is more than 10000 times")]
    public void A_mistake_names_its_line(string script, string message) =>
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => SymbolScript.Run(script, "S")).Message);

    [Theory]
    [InlineData("Breakline", 0, 0)]
    [InlineData("Elevation", 1, 2)] // the pointer; its ref and drawing
    [InlineData("Section", 2, 2)] // the pointer and the tail
    [InlineData("Gridline", 0, 1)] // its grid ref
    public void The_shipped_annotation_symbols_are_paper_sized_and_placed_as_drawn(string file, int fills, int texts)
    {
        var (name, drawing) = Assert.Single(SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", file + ".script")));
        Assert.Equal(file, name);
        Assert.True(drawing.Paper);
        Assert.Equal(fills, drawing.Polylines.Count(polyline => polyline.Filled && polyline.Closed));
        Assert.Equal(texts, drawing.Texts.Count);
        Assert.Same(drawing, DxfPlacement.AsSymbol(drawing)); // no centre lines or hatch added
    }

    [Fact]
    public void A_gridline_is_dash_dot_and_a_sections_cut_line_dashed()
    {
        static AreaLineStyle[] Styles(string file) =>
            [.. Assert.Single(SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", file + ".script"))).Drawing.Polylines.Select(polyline => polyline.Style)];
        Assert.Equal([AreaLineStyle.DashDot], Styles("Gridline"));
        Assert.Equal([AreaLineStyle.Solid, AreaLineStyle.Solid, AreaLineStyle.Dashed, AreaLineStyle.Solid], Styles("Section")); // split, pointer, cut line, tail
    }

    [Theory]
    [InlineData("Round target")]
    [InlineData("Square target")]
    public void A_target_is_drawn_its_size_across_at_the_sheets_scale(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Symbols", file + ".script");
        var (_, drawing) = Assert.Single(SymbolScript.Read(path, 250));
        Assert.False(drawing.Paper);
        Assert.Equal("size", drawing.LengthName);
        Assert.Same(drawing, DxfPlacement.AsSymbol(drawing));
        Assert.Equal(2, drawing.Polylines.Count(polyline => polyline.Filled));
        var corners = drawing.Polylines.Where(polyline => !polyline.Filled && polyline.Closed).SelectMany(polyline => polyline.Points)
            .Concat(drawing.Circles.Select(circle => new DxfPoint(circle.Radius, 0))).ToList();
        Assert.Equal(125, corners.Max(point => point.X), 6); // 250 across
    }

    [Fact]
    public void Dashed_dash_dot_and_text_lines()
    {
        var drawing = Assert.Single(SymbolScript.Run("dashdot\nmove 0 0\nline 1 0\nmove 0 1\nline 1 1\ndashed\nmove 0 2\nline 1 2\ntext 3 4 5\ntext 0 0 2 1100", "S")).Drawing;
        Assert.Equal([AreaLineStyle.DashDot, AreaLineStyle.Solid, AreaLineStyle.Dashed], drawing.Polylines.Select(polyline => polyline.Style));
        Assert.Equal([new DxfTextSlot(new(3, 4), 5), new DxfTextSlot(new(0, 0), 2, "1100")], drawing.Texts); // the last starts as 1100
    }

    [Fact]
    public void Every_shipped_fixing_is_placed_with_thin_lines()
    {
        var scripts = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Symbols", "Fixings"), "*.script", SearchOption.AllDirectories);
        Assert.NotEmpty(scripts);
        Assert.All(scripts.SelectMany(script => SymbolScript.Read(script)), symbol => Assert.True(DxfPlacement.AsSymbol(symbol.Drawing).LineWidth <= 0.5, symbol.Name));
    }

    [Fact]
    public void Timber_sections_are_a_rectangle_with_a_diagonal_cross_placed_as_drawn()
    {
        var symbols = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Timber", "Timber", "Timber.script"));
        var drawing = symbols.Single(symbol => symbol.Name == "Timber 47x200").Drawing;
        Assert.False(drawing.Paper); // real mm, at the sheet's scale
        Assert.Same(drawing, DxfPlacement.AsSymbol(drawing)); // its cross is its hatch: no steel hatch or centre lines
        var outline = drawing.Polylines[0];
        Assert.True(outline.Closed);
        Assert.Equal((-23.5, 23.5, -100, 100), (outline.Points.Min(p => p.X), outline.Points.Max(p => p.X), outline.Points.Min(p => p.Y), outline.Points.Max(p => p.Y)));
        Assert.Equal([new(-23.5, -100), new(23.5, 100)], drawing.Polylines[1].Points);
        Assert.Equal([new(23.5, -100), new(-23.5, 100)], drawing.Polylines[2].Points);
    }

    [Theory]
    [InlineData("Knot")]
    [InlineData("Grain 1")]
    [InlineData("Grain 2")]
    [InlineData("Grain 3")]
    [InlineData("Grain 4")]
    [InlineData("Grain 5")]
    public void Timber_grain_marks_are_paper_sized_and_placed_as_drawn(string file)
    {
        var (name, drawing) = Assert.Single(SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Timber", "Grain", file + ".script")));
        Assert.Equal(file, name);
        Assert.True(drawing.Paper);
        Assert.Same(drawing, DxfPlacement.AsSymbol(drawing));
        Assert.All(drawing.Polylines.SelectMany(polyline => polyline.Points), point => Assert.True(Math.Abs(point.X) <= 6 && Math.Abs(point.Y) <= 6)); // a mark about 10 mm across, centred
    }

    [Fact]
    public void A_length_line_gives_L_its_default_unless_a_length_is_given()
    {
        const string script = "length 2*a\nsize A a=5\nmove 0 0\nline 0 L";
        var drawn = Assert.Single(SymbolScript.Run(script, "S")).Drawing;
        Assert.Equal((10, 10.0), (drawn.Polylines[0].Points[1].Y, drawn.Length));
        var given = Assert.Single(SymbolScript.Run(script, "S", 30)).Drawing;
        Assert.Equal((30, 30.0), (given.Polylines[0].Points[1].Y, given.Length));
        Assert.Null(Assert.Single(SymbolScript.Run("move 0 0\nline 1 0", "S")).Drawing.Length);
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(160.0, 160)]
    public void A_bolts_length_from_the_side_is_the_gap_between_its_washers_placed_as_drawn(double? length, double expected)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Symbols", "Fixings", "Bolt side", "Bolt side.script");
        var bolts = SymbolScript.Read(path, length);
        Assert.Equal(["M8", "M10", "M12", "M16", "M20", "M24", "M27", "M30", "M33", "M36", "M39"], bolts.Select(bolt => bolt.Name["Bolt side ".Length..]));
        var m16 = bolts.Single(bolt => bolt.Name == "Bolt side M16").Drawing;
        var points = m16.Polylines.SelectMany(polyline => polyline.Points).ToList();
        Assert.Equal(3 + 10, points.Max(p => p.Y), 9); // washer 3 and head 10 above the joint's face at 0
        Assert.Equal(-expected, points.Where(p => Math.Abs(p.X) == 15 && p.Y < 0).Max(p => p.Y), 9); // the nut's washer (30 across), L below the head's at 0
        Assert.Equal(-expected - 3 - 14.8 - 3 * 2, points.Min(p => p.Y), 9); // the end: washer 3, nut 14.8 and three threads of pitch 2 past it
        Assert.Equal(15, points.Max(p => p.X), 9); // the washers, 30 across, are the widest part
        Assert.Equal(expected, m16.Length);
        Assert.Same(m16, DxfPlacement.AsSymbol(m16));
    }

    [Fact]
    public void A_bolt_from_the_top_gets_centre_lines_but_no_hatch()
    {
        var m20 = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Fixings", "Bolt top", "Bolt top.script")).Single(bolt => bolt.Name == "Bolt top M20").Drawing;
        Assert.Equal([13.5, 18.5], m20.Circles.Select(circle => circle.Radius).Order()); // the chamfer circle 0.9s (27), the washer 37
        Assert.Equal(15, m20.Polylines[0].Points.Max(p => p.Y), 9); // 30 across flats
        var placed = DxfPlacement.AsSymbol(m20);
        Assert.Empty(placed.Hatches);
        Assert.Equal(2, placed.Polylines.Count(polyline => polyline.CentreLine));
    }

    [Fact]
    public void A_repeat_draws_its_lines_once_a_pass_with_i_counting_up()
    {
        var drawing = Assert.Single(SymbolScript.Run("size A n=3.7\nmove 0 0\nrepeat n\nline i+1 1\nend\nline 9 9", "S")).Drawing;
        Assert.Equal([new(0, 0), new(1, 1), new(2, 1), new(3, 1), new(9, 9)], Assert.Single(drawing.Polylines).Points); // 3.7 passes: 3
        Assert.Equal([new(0, 0), new(5, 5)], Assert.Single(Assert.Single(SymbolScript.Run("move 0 0\nrepeat -2\nline 1 1\nend\nline 5 5", "S")).Drawing.Polylines).Points); // under 1: none
    }

    [Theory]
    [InlineData("Screw", "Screw ø5", 0, null, 60)]
    [InlineData("Screw", "Screw ø5", 0, 90.0, 90)]
    [InlineData("Coach screw", "Coach screw ø10", 2, null, 100)] // under its 2 mm washer
    [InlineData("Coach screw", "Coach screw ø10", 2, 140.0, 140)]
    public void A_screw_from_the_side_is_threaded_to_a_point_its_length_under_the_head(string file, string name, double washer, double? length, double expected)
    {
        var screw = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Fixings", file, file + ".script"), length).Single(symbol => symbol.Name == name).Drawing;
        var sides = screw.Polylines.Where(polyline => !polyline.Closed && polyline.Points.Count > 2).ToList(); // not the head's face lines
        Assert.Equal(2, sides.Count);
        Assert.All(sides, side => Assert.Equal(new DxfPoint(0, washer - expected), side.Points[^1])); // both sides meet at the point
        Assert.All(sides, side => Assert.True(side.Points.Count > 10, $"{side.Points.Count} points: no thread")); // the zigzag thread
        Assert.Same(screw, DxfPlacement.AsSymbol(screw));
    }

    [Theory]
    [InlineData(null, 100)]
    [InlineData(125.0, 125)]
    public void A_shear_stud_stands_its_height_on_its_base_placed_as_drawn(double? length, double expected)
    {
        var studs = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Fixings", "Shear stud", "Shear stud.script"), length);
        Assert.Equal(["Shear stud ø16", "Shear stud ø19", "Shear stud ø22", "Shear stud ø25"], studs.Select(stud => stud.Name));
        var stud = studs.Single(stud => stud.Name == "Shear stud ø19").Drawing;
        var points = stud.Polylines.SelectMany(polyline => polyline.Points).ToList();
        Assert.Equal((0, expected), (points.Min(p => p.Y), points.Max(p => p.Y))); // from the flange to the top of the head
        Assert.Equal((-9.5, 9.5), (stud.Polylines[0].Points.Min(p => p.X), stud.Polylines[0].Points.Max(p => p.X))); // the shank, 19 across
        Assert.Equal(16, points.Max(p => p.X)); // the head, 32 across
        Assert.Same(stud, DxfPlacement.AsSymbol(stud));
    }

    [Theory]
    [InlineData(null, 125)]
    [InlineData(170.0, 170)]
    public void A_resin_anchor_is_set_its_embedment_into_the_concrete_with_its_nut_on_the_surface(double? length, double expected)
    {
        var anchors = SymbolScript.Read(Path.Combine(AppContext.BaseDirectory, "Symbols", "Fixings", "Resin anchor", "Resin anchor.script"), length);
        Assert.Equal(["M8", "M10", "M12", "M16", "M20", "M24", "M30"], anchors.Select(anchor => anchor.Name["Resin anchor ".Length..]));
        var m16 = anchors.Single(anchor => anchor.Name == "Resin anchor M16").Drawing;
        var points = m16.Polylines.SelectMany(polyline => polyline.Points).ToList();
        Assert.Equal(new DxfPoint(0, -expected), points.MinBy(p => p.Y)); // the chisel point, L under the surface
        Assert.Equal(3 + 14.8 + 8, points.Max(p => p.Y), 9); // washer, nut, and the rod's end 0.5d above it
        Assert.True(m16.Polylines.Count > 100, "no thread ticks"); // a tick a 2 mm pitch each side
        Assert.Same(m16, DxfPlacement.AsSymbol(m16));
    }

    [Theory]
    [InlineData(null, null, 600, 300)]
    [InlineData(900.0, 450.0, 900, 450)]
    public void An_opaque_break_line_is_its_line_over_a_white_mask_its_depth_deep(double? length, double? depth, double l, double d)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Symbols", "Masks", "Opaque break line", "Opaque break line.script");
        var (name, drawing) = Assert.Single(SymbolScript.Read(path, length, depth));
        Assert.Equal("Opaque break line", name);
        Assert.Equal((l, d), (drawing.Length, drawing.Depth));
        Assert.False(drawing.Paper);
        Assert.Same(drawing, DxfPlacement.AsSymbol(drawing));
        var (mask, line) = (drawing.Polylines[0], drawing.Polylines[1]);
        Assert.True(mask.Mask && mask.Closed);
        Assert.Equal((-l / 2 + l / 20, l / 2 - l / 20, -d), (mask.Points.Min(p => p.X), mask.Points.Max(p => p.X), mask.Points.Min(p => p.Y)));
        Assert.Equal((-l / 2, l / 2), (line.Points[0].X, line.Points[^1].X)); // past the mask at both ends

        // Placed: the white mask first, so the black line is drawn over it.
        var placed = DxfPlacement.ToMarkups(drawing, new PageGeometry(0, 0, 842, 595, 0), new(400, 300), 20 / (72 / 25.4), 0, "#000000", 1).Cast<CadLineMarkup>().ToList();
        Assert.Equal([("#FFFFFF", "#FFFFFF"), ("#000000", null)], placed.Select(markup => (markup.Color, markup.FillColor)));
    }

    [Fact]
    public void A_depth_line_gives_D_its_default_unless_a_depth_is_given()
    {
        const string script = "depth 5\nmove 0 0\nline 0 -D";
        Assert.Equal(-5, Assert.Single(SymbolScript.Run(script, "S")).Drawing.Polylines[0].Points[1].Y);
        var given = Assert.Single(SymbolScript.Run(script, "S", depth: 8)).Drawing;
        Assert.Equal((-8, 8.0, (double?)null), (given.Polylines[0].Points[1].Y, given.Depth, given.Length));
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
