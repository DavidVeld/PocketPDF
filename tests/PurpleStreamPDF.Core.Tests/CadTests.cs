using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PurpleStreamPDF.Core.Tests;

public class CadTests
{
    static CadLineMarkup Line(params double[] xy) =>
        new() { Points = Enumerable.Range(0, xy.Length / 2).Select(i => new PdfPoint(xy[2 * i], xy[2 * i + 1])).ToList() };

    static bool Near(PdfPoint point, double x, double y) => Math.Abs(point.X - x) < 1e-6 && Math.Abs(point.Y - y) < 1e-6;

    [Fact]
    public void Offset_copies_a_polyline_parallel_with_mitred_corners_on_the_picked_side()
    {
        var corner = Line(0, 0, 100, 0, 100, 100);
        var inside = (CadLineMarkup)CadGeometry.Offset(corner, 10, new PdfPoint(50, 5))!;
        Assert.True(Near(inside.Points[0], 0, 10) && Near(inside.Points[1], 90, 10) && Near(inside.Points[2], 90, 100));

        var outside = (CadLineMarkup)CadGeometry.Offset(corner, 10, new PdfPoint(50, -5))!;
        Assert.True(Near(outside.Points[1], 110, -10));

        var circle = new CadCircleMarkup { Center = new(0, 0), Radius = 20 };
        Assert.Equal(30, ((CadCircleMarkup)CadGeometry.Offset(circle, 10, new PdfPoint(25, 0))!).Radius, 6);
        Assert.Equal(10, ((CadCircleMarkup)CadGeometry.Offset(circle, 10, new PdfPoint(5, 0))!).Radius, 6);
        Assert.Null(CadGeometry.Offset(circle, 30, new PdfPoint(5, 0)));
    }

    [Fact]
    public void Extend_lengthens_the_nearer_end_to_the_next_line_or_the_page_edge()
    {
        var page = new PdfRect(0, 0, 200, 100);
        var wall = Line(80, 0, 80, 100);
        var farWall = Line(150, 0, 150, 100);
        var line = Line(10, 50, 40, 50);
        var toWall = CadGeometry.Extend(line, [wall, farWall, line], new PdfPoint(38, 50), page)!;
        Assert.True(Near(toWall[0], 10, 50) && Near(toWall[1], 80, 50));
        line.Points = toWall; // now on the wall: extending again goes on to the next one
        Assert.True(Near(CadGeometry.Extend(line, [wall, farWall], new PdfPoint(79, 50), page)![1], 150, 50));
        Assert.True(Near(CadGeometry.Extend(line, [wall], new PdfPoint(12, 50), page)![0], 0, 50)); // the start end, nothing that way: the page edge
        Assert.Null(CadGeometry.Extend(new CadCircleMarkup { Center = new(100, 50), Radius = 10 }, [wall], new PdfPoint(110, 50), page));
    }

    [Fact]
    public void Crossings_are_where_a_line_runs_through_a_window_edge()
    {
        var crossings = CadGeometry.Crossings(Line(0, 50, 100, 50), new PdfRect(20, 40, 60, 60));
        Assert.Equal(2, crossings.Count);
        Assert.Contains(crossings, point => Near(point, 20, 50));
        Assert.Contains(crossings, point => Near(point, 60, 50));
        Assert.Empty(CadGeometry.Crossings(Line(30, 50, 40, 50), new PdfRect(20, 40, 60, 60))); // wholly inside
    }

    [Fact]
    public void Trim_cuts_out_the_piece_between_crossings_or_to_the_end()
    {
        var line = Line(0, 0, 100, 0);
        CadMarkup[] cutters = [line, Line(30, -10, 30, 10), Line(60, -10, 60, 10)];

        var middle = CadGeometry.Trim(line, cutters, new PdfPoint(45, 1))!;
        Assert.Equal(2, middle.Count);
        var (left, right) = ((CadLineMarkup)middle[0], (CadLineMarkup)middle[1]);
        Assert.True(Near(left.Points[0], 0, 0) && Near(left.Points[^1], 30, 0));
        Assert.True(Near(right.Points[0], 60, 0) && Near(right.Points[^1], 100, 0));

        var end = Assert.Single(CadGeometry.Trim(line, cutters, new PdfPoint(90, 0))!);
        Assert.True(Near(((CadLineMarkup)end).Points[^1], 60, 0));

        Assert.Empty(CadGeometry.Trim(line, [line], new PdfPoint(50, 0))!); // nothing crosses it: deleted

        // What a click there would cut away, shown before it.
        var away = CadGeometry.TrimmedAway(line, cutters, new PdfPoint(45, 1))!;
        Assert.True(Near(away[0], 30, 0) && Near(away[^1], 60, 0));
        Assert.True(Near(CadGeometry.TrimmedAway(line, cutters, new PdfPoint(90, 0))![^1], 100, 0));
        Assert.Equal(2, CadGeometry.TrimmedAway(line, [line], new PdfPoint(50, 0))!.Count); // the whole line
    }

    [Fact]
    public void A_corner_runs_both_lines_to_where_they_meet_keeping_the_picked_sides()
    {
        // A line stopping short of the corner and one running past it, as in a T: both end on (100, 0).
        var across = Line(0, 0, 40, 0);
        var up = Line(100, -50, 100, 80);
        var sharp = CadGeometry.Corner(across, new(10, 0), up, new(100, -20), 0, chamfer: false)!;
        Assert.True(Near(sharp.First[0], 0, 0) && Near(sharp.First[1], 100, 0));
        Assert.True(Near(sharp.Second[0], 100, -50) && Near(sharp.Second[1], 100, 0));
        Assert.Null(sharp.Joint);

        // Rounded with a radius of 10: the lines stop 10 short, and the arc runs between, 10 from (90, -10).
        var round = CadGeometry.Corner(across, new(10, 0), up, new(100, -20), 10, chamfer: false)!;
        Assert.True(Near(round.First[1], 90, 0) && Near(round.Second[1], 100, -10));
        var arc = round.Joint!.Points;
        Assert.True(Near(arc[0], 90, 0) && Near(arc[^1], 100, -10));
        Assert.All(arc, point => Assert.Equal(10, CadGeometry.Distance(point, new(90, -10)), 6));

        var bevel = CadGeometry.Corner(across, new(10, 0), up, new(100, -20), 10, chamfer: true)!;
        Assert.Equal(2, bevel.Joint!.Points.Count);
        Assert.True(Near(bevel.Joint.Points[0], 90, 0) && Near(bevel.Joint.Points[1], 100, -10));

        Assert.Null(CadGeometry.Corner(across, new(10, 0), Line(0, 10, 40, 10), new(10, 10), 0, chamfer: false)); // parallel
        Assert.Null(CadGeometry.Corner(across, new(10, 0), up, new(100, -20), 200, chamfer: false)); // too short for the radius
        Assert.Null(CadGeometry.Corner(Line(0, 0, 40, 0, 40, 40, 0, 40), new(40, 20), up, new(100, -20), 0, chamfer: false)); // a middle segment
    }

    [Fact]
    public void A_corner_inside_a_polyline_is_rounded_into_its_points_and_it_stays_one_polyline()
    {
        // An L: (0,0) → (100,0) → (100,100). Picking either segment first rounds the corner at (100, 0).
        var ell = Line(0, 0, 100, 0, 100, 100);
        var round = CadGeometry.Corner(ell, new(50, 0), ell, new(100, 50), 10, chamfer: false)!;
        Assert.Null(round.Joint);
        Assert.Same(round.First, round.Second);
        var points = round.First;
        Assert.True(Near(points[0], 0, 0) && Near(points[1], 90, 0) && Near(points[^2], 100, 10) && Near(points[^1], 100, 100));
        Assert.All(points.Skip(1).SkipLast(1), point => Assert.Equal(10, CadGeometry.Distance(point, new(90, 10)), 6));
        Assert.Equal(points, CadGeometry.Corner(ell, new(100, 50), ell, new(50, 0), 10, chamfer: false)!.First);

        var bevel = CadGeometry.Corner(ell, new(50, 0), ell, new(100, 50), 10, chamfer: true)!.First;
        Assert.Equal(4, bevel.Count);
        Assert.True(Near(bevel[1], 90, 0) && Near(bevel[2], 100, 10));

        // A rectangle's corner at its first point: the arc takes its place, the closing segment runs into the arc.
        var box = new CadLineMarkup { Points = [new(0, 0), new(100, 0), new(100, 50), new(0, 50)], Closed = true };
        var boxed = CadGeometry.Corner(box, new(50, 0), box, new(0, 25), 5, chamfer: true)!.First;
        Assert.Equal(5, boxed.Count);
        Assert.True(Near(boxed[0], 0, 5) && Near(boxed[1], 5, 0) && Near(boxed[^1], 0, 50));

        Assert.Equal(3, CadGeometry.Corner(ell, new(50, 0), ell, new(100, 50), 0, chamfer: false)!.First.Count); // 0: still sharp
        Assert.Null(CadGeometry.Corner(ell, new(50, 0), ell, new(100, 50), 200, chamfer: false)); // too short for the radius
        Assert.Null(CadGeometry.Corner(ell, new(50, 0), ell, new(60, 0), 10, chamfer: false)); // the same segment twice
        var zed = Line(0, 0, 100, 0, 100, 100, 200, 100);
        Assert.Null(CadGeometry.Corner(zed, new(50, 0), zed, new(150, 100), 10, chamfer: false)); // segments that don't meet
    }

    [Fact]
    public void Explode_breaks_a_polyline_into_one_line_per_segment_in_its_style()
    {
        var box = new CadLineMarkup
        {
            Points = [new(0, 0), new(100, 0), new(100, 50), new(0, 50)], Closed = true, Color = "#FF0000", LineWidth = 2,
            Style = AreaLineStyle.Dashed, Layer = "Walls", Author = "someone",
        };
        var lines = CadGeometry.Explode(box)!;
        Assert.Equal(4, lines.Count);
        Assert.All(lines, line =>
        {
            Assert.False(line.Closed);
            Assert.Equal(2, line.Points.Count);
            Assert.Equal(("#FF0000", 2.0, AreaLineStyle.Dashed, "Walls", "someone"), (line.Color, line.LineWidth, line.Style, line.Layer, line.Author));
        });
        Assert.True(Near(lines[3].Points[0], 0, 50) && Near(lines[3].Points[1], 0, 0)); // the closing segment too
        Assert.Equal(4, box.Points.Count); // the polyline itself is left alone

        Assert.Equal(2, CadGeometry.Explode(Line(0, 0, 10, 0, 10, 10))!.Count);
        Assert.Null(CadGeometry.Explode(Line(0, 0, 10, 0))); // one line: nothing to break up
    }

    [Fact]
    public void Trim_cuts_a_polyline_at_its_own_corners_and_where_it_crosses_itself()
    {
        // A rectangle nothing crosses: clicking its right side takes out just that side.
        var box = Line(0, 0, 100, 0, 100, 50, 0, 50);
        box.Closed = true;
        var rest = (CadLineMarkup)Assert.Single(CadGeometry.Trim(box, [box], new PdfPoint(101, 25))!);
        Assert.False(rest.Closed);
        Assert.Equal(4, rest.Points.Count);
        Assert.True(Near(rest.Points[0], 100, 50) && Near(rest.Points[^1], 100, 0));

        // A zigzag crossing itself at (50, 50): the click takes the piece from the corner at (100, 0) to that crossing.
        var zigzag = Line(0, 0, 100, 100, 100, 0, 0, 100);
        var pieces = CadGeometry.Trim(zigzag, [zigzag], new PdfPoint(75, 25))!.Cast<CadLineMarkup>().ToList();
        Assert.Equal(2, pieces.Count);
        Assert.True(Near(pieces[0].Points[0], 0, 0) && Near(pieces[0].Points[^1], 100, 0));
        Assert.True(Near(pieces[1].Points[0], 50, 50) && Near(pieces[1].Points[^1], 0, 100));
    }

    [Fact]
    public void A_trimmed_circle_leaves_the_arc_on_the_other_side()
    {
        var circle = new CadCircleMarkup { Center = new(0, 0), Radius = 10 };
        var arc = (CadLineMarkup)Assert.Single(CadGeometry.Trim(circle, [circle, Line(5, -20, 5, 20)], new PdfPoint(10, 0))!);
        Assert.False(arc.Closed);
        Assert.All(arc.Points, point => Assert.True(point.X <= 5 + 1e-6));
        Assert.Null(CadGeometry.Trim(circle, [circle, Line(10, -20, 10, 20)], new PdfPoint(-10, 0))); // touched once: can't trim a closed shape
    }

    [Fact]
    public void The_region_around_a_point_is_the_smallest_one_closed_by_lines_even_if_they_overshoot()
    {
        // A 100 x 100 square of four overshooting lines, split in two by a line at x = 40.
        CadMarkup[] edges =
        [
            Line(-10, 0, 110, 0), Line(-10, 100, 110, 100), Line(0, -10, 0, 110), Line(100, -10, 100, 110), Line(40, 0, 40, 100),
        ];
        var right = CadGeometry.RegionAround(edges, new PdfPoint(70, 50))!;
        Assert.Equal(60 * 100, Math.Abs(Area(right)), 3);
        Assert.Null(CadGeometry.RegionAround(edges, new PdfPoint(200, 50)));
    }

    [Fact]
    public void Shapes_inside_the_region_are_cut_out_of_it()
    {
        // Three circles round one centre, radii 100, 60 and 20, and a square inside the middle one.
        static CadCircleMarkup Circle(double radius) => new() { Center = new(0, 0), Radius = radius };
        CadMarkup[] edges = [Circle(100), Circle(60), Circle(20), Line(-50, -10, -30, -10, -30, 10, -50, 10, -50, -10)];
        static double Disc(double radius) => Math.Abs(Area(CadGeometry.PathOf(Circle(radius))!.Value.Points));

        var outerRing = CadGeometry.RegionAround(edges, new PdfPoint(80, 0))!;
        Assert.Equal(Disc(100) - Disc(60), Area(outerRing), 3); // only the ring: the middle circle and all inside it left out
        var middleRing = CadGeometry.RegionAround(edges, new PdfPoint(40, 0))!;
        Assert.Equal(Disc(60) - Disc(20) - 400, Area(middleRing), 3); // the small circle and the square cut out
        Assert.Equal(Disc(20), Area(CadGeometry.RegionAround(edges, new PdfPoint(5, 0))!), 3);
        Assert.Equal(2, CadGeometry.HatchLines(outerRing, 10, 90).Count(line => Math.Abs(line.A.X - 0) < 1e-9)); // x = 0 crosses the ring twice
    }

    [Fact]
    public void Hatch_lines_fill_the_region_and_stay_inside_it()
    {
        List<PdfPoint> square = [new(0, 0), new(100, 0), new(100, 100), new(0, 100)];
        var lines = CadGeometry.HatchLines(square, 10, 45);
        Assert.InRange(lines.Count, 13, 15); // the square's diagonal (141) over the spacing
        Assert.All(lines, line => Assert.True(line.A.X is >= -1e-6 and <= 100 + 1e-6 && line.B.Y is >= -1e-6 and <= 100 + 1e-6));

        var hatch = new CadHatchMarkup { Boundary = square, Spacing = 10 };
        int oneWay = CadGeometry.HatchStrokes(hatch).Count;
        hatch.Pattern = HatchPattern.Crosshatch;
        Assert.InRange(CadGeometry.HatchStrokes(hatch).Count, 2 * oneWay - 1, 2 * oneWay + 1); // the grid can fit one line more one way
        hatch.Pattern = HatchPattern.Solid;
        Assert.Empty(CadGeometry.HatchStrokes(hatch));
    }

    [Fact]
    public void Ansi_patterns_draw_their_line_families_dashed_as_the_standard_says()
    {
        List<PdfPoint> square = [new(0, 0), new(200, 0), new(200, 200), new(0, 200)];
        static string Strokes(List<(PdfPoint A, PdfPoint B)> lines) => string.Join(";", lines.Select(line => $"{line.A.X:0.###},{line.A.Y:0.###},{line.B.X:0.###},{line.B.Y:0.###}"));
        Assert.Equal(Strokes(CadGeometry.HatchStrokes(square, HatchPattern.Lines)), Strokes(CadGeometry.HatchStrokes(square, HatchPattern.Ansi31))); // ANSI31 is the plain hatch

        // ANSI32: lines in pairs 3.175 mm (9 pt) apart, a pair every 27 pt, all unbroken.
        var steel = CadGeometry.HatchStrokes(square, HatchPattern.Ansi32);
        var offsets = steel.Select(line => Math.Round((line.A.Y - line.A.X) / Math.Sqrt(2), 3)).Distinct().Order().ToList(); // distance across the 45° lines
        Assert.All(offsets, offset => Assert.Contains(((offset % 27) + 27) % 27, new[] { 0.0, 18, 27 })); // the second line 9 pt below the first
        Assert.Contains(offsets, offset => Math.Abs(((offset % 27) + 27) % 27 - 18) < 1e-3);

        // ANSI33: the second line of each pair is dashed 9 pt on, 4.5 off; the first unbroken.
        var bronze = CadGeometry.HatchStrokes(square, HatchPattern.Ansi33);
        double Length((PdfPoint A, PdfPoint B) line) => CadGeometry.Distance(line.A, line.B);
        var dashes = bronze.Where(line => Length(line) < 9 + 1e-6).ToList();
        Assert.True(dashes.Count > 50);
        Assert.True(dashes.Count(line => Math.Abs(Length(line) - 9) < 1e-6) > dashes.Count / 2); // whole dashes, but at the edges

        // Spacing scales a pattern, the angle turns it: twice the spacing gives half as many lines the other way.
        var turned = CadGeometry.HatchStrokes(square, HatchPattern.Ansi37, CadHatchMarkup.DefaultSpacing, 0);
        Assert.All(turned, line => Assert.True(Math.Abs(line.A.X - line.B.X) < 1e-6 || Math.Abs(line.A.Y - line.B.Y) < 1e-6)); // turned 45° back: square to the page
        Assert.InRange(CadGeometry.HatchStrokes(square, HatchPattern.Ansi37, CadHatchMarkup.DefaultSpacing * 2, 0).Count, turned.Count / 2 - 2, turned.Count / 2 + 2);
        Assert.All(CadGeometry.AnsiHatches.Keys, pattern => Assert.NotEmpty(CadGeometry.HatchStrokes(square, pattern)));
    }

    [Fact]
    public void Dash_dot_lines_are_centred_on_their_middle_so_gridlines_cross_on_their_dots()
    {
        double[] dashDot = [16, 3, 2, 3]; // the dot runs from 19 to 21 in the pattern
        foreach (double length in new[] { 100.0, 37, 24, 5 })
            Assert.Equal(20, (CloudMarkup.DashPhase(dashDot, length) + length / 2) % 24, 9); // the middle of the line is the middle of a dot
        Assert.Equal(20, CloudMarkup.DashPhase(dashDot, 0)); // halves drawn from the middle out start halfway through the dot
        Assert.Equal(4, (CloudMarkup.DashPhase([8, 4], 100) + 50) % 12, 9); // a dashed line: the middle of a dash
    }

    [Fact]
    public void Cad_entities_know_their_length_and_closed_ones_their_area()
    {
        Assert.Equal((50.0, (double?)null), CadGeometry.Size(Line(0, 0, 30, 40)));
        var box = Line(0, 0, 100, 0, 100, 50, 0, 50);
        Assert.Equal(250, CadGeometry.Size(box)!.Value.Length, 9); // open: three sides
        box.Closed = true;
        Assert.Equal((300.0, (double?)5000), CadGeometry.Size(box));
        Assert.Equal((300.0, (double?)5000), CadGeometry.Size(new CadHatchMarkup { Boundary = box.Points }));
        var (length, area) = CadGeometry.Size(new CadCircleMarkup { Center = new(5, 5), Radius = 10 })!.Value;
        Assert.Equal((20 * Math.PI, 100 * Math.PI), (length, area!.Value));
        Assert.Null(CadGeometry.Size(new CadDimensionMarkup { Start = new(0, 0), End = new(10, 0) }));
    }

    [Fact]
    public void Joined_lines_meet_in_clean_corners_and_close_when_they_go_all_round()
    {
        // A 100 x 50 box from four trimmed lines, picked in any order and direction: ends overshoot, fall short or meet.
        CadLineMarkup[] sides = [Line(-3, 0, 102, 0), Line(0, 50, 0, 2), Line(100, -2, 100, 48), Line(97, 50, 1, 50)];
        var box = CadGeometry.Join(sides, tolerance: 1)!;
        Assert.True(box.Closed);
        Assert.Equal(4, box.Points.Count);
        foreach (var (x, y) in new[] { (0.0, 0.0), (100.0, 0.0), (100.0, 50.0), (0.0, 50.0) })
            Assert.Contains(box.Points, point => Near(point, x, y));
        Assert.Equal(100 * 50, Math.Abs(Area(box.Points)), 6);

        var corner = CadGeometry.Join([Line(0, 0, 98, 0), Line(100, 3, 100, 60)], tolerance: 1)!; // an L stays open
        Assert.False(corner.Closed);
        Assert.Equal(3, corner.Points.Count);
        Assert.True(Near(corner.Points[1], 100, 0));

        Assert.Null(CadGeometry.Join([Line(0, 0, 10, 0)], tolerance: 1));
    }

    [Theory]
    [InlineData("600", 600)]
    [InlineData(" 60 cm", 600)]
    [InlineData("0,6m", 600)]
    [InlineData("1.25 M", 1250)]
    public void Typed_lengths_read_in_mm_unless_a_unit_is_given(string typed, double mm) =>
        Assert.Equal(mm, DrawingScale.ParseLengthMm(typed)!.Value, 9);

    [Theory]
    [InlineData("en-GB", "2,400", 2400)] // as FormatLength shows it
    [InlineData("en-GB", "1,250.5", 1250.5)]
    [InlineData("en-GB", "1,5", 1.5)]
    [InlineData("en-GB", "0,6m", 600)]
    [InlineData("de-DE", "2.400", 2400)]
    [InlineData("de-DE", "2,4", 2.4)]
    [InlineData("de-DE", "2,400", 2.4)]
    public void Thousands_read_the_way_lengths_are_shown(string culture, string typed, double mm)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
        try
        {
            Assert.Equal(mm, DrawingScale.ParseLengthMm(typed)!.Value, 9);
            if (mm == Math.Round(mm)) Assert.Equal(mm, DrawingScale.ParseLengthMm(DrawingScale.FormatLength(mm))!.Value, 9); // what is shown reads back
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("5 parsecs")]
    public void Anything_else_is_not_a_length(string typed) => Assert.Null(DrawingScale.ParseLengthMm(typed));

    [Fact]
    public void A_line_or_box_length_can_be_negative()
    {
        Assert.Equal(-600, DrawingScale.ParseSignedLengthMm("-600"));
        Assert.Equal(-100, DrawingScale.ParseSignedLengthMm(" -10cm"));
        Assert.Equal(600, DrawingScale.ParseSignedLengthMm("600"));
        Assert.Null(DrawingScale.ParseSignedLengthMm("-0"));
        Assert.Null(DrawingScale.ParseSignedLengthMm("--5"));
    }

    [Fact]
    public void Text_in_a_box_wraps_at_spaces_to_its_width()
    {
        Assert.Equal("one two\nthree\nfour", TextLayout.Wrap("one two three\nfour", 10, TextLayout.LineWidth("one two", 10) + 0.1));
        Assert.Equal("unbreakable", TextLayout.Wrap("unbreakable", 10, 5)); // too long for the box: keeps its own line
    }

    [Fact]
    public void Wrapped_text_unwraps_to_what_was_typed_so_a_resized_box_can_wrap_it_again()
    {
        const string typed = "a\none two three four five six seven eight\n\nnine ten"; // Enter after short lines: not where a wrap would be
        foreach (double width in new[] { 30, 60, 1000 })
        {
            string wrapped = TextLayout.Wrap(typed, 10, width);
            Assert.Equal(typed, TextLayout.Unwrap(wrapped, 10, width));
        }
    }

    [Fact]
    public void Cad_entities_load_back_the_same_and_sit_on_the_cad_layer()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> markups =
        [
            new CadLineMarkup { Points = [new(10, 10), new(60, 10), new(60, 50)], Closed = true, Color = "#000000", LineWidth = 0.5 },
            new CadCircleMarkup { Center = new(100, 60), Radius = 25 },
            new CadHatchMarkup { Boundary = [new(10, 10), new(60, 10), new(60, 50)], LineWidth = 0.25 },
            new CadHatchMarkup { Boundary = [new(70, 10), new(90, 10), new(90, 50)], Pattern = HatchPattern.Ansi33, Color = "#1E88E5" },
            new CadHatchMarkup { Boundary = [new(100, 10), new(120, 10), new(120, 50)], Pattern = HatchPattern.Solid, Color = "#43A047" },
            new CadDimensionMarkup { Start = new(10, 100), End = new(60, 130), Offset = -15, MmPerPoint = 20, Font = "Courier New" },
            new CadDimensionMarkup { Start = new(100, 100), End = new(160, 100), Offset = 10, MmPerPoint = 5, Ending = LineEnding.Arrow, TextSize = 11.5 },
        ];
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [1] = markups }, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath);
        static string Values(Markup markup) => System.Text.Json.JsonSerializer.Serialize(markup, markup.GetType());
        Assert.Equal(markups.OrderBy(Markup.StackingBand).Select(Values), reloaded.MarkupsByPage[1].Select(Values)); // hatches saved under the lines, as drawn
        Assert.Equal(7, MarkupFile.AnnotationsToHide(reloaded).Count); // the markup layer draws them, so the layer can be switched off

        using var document = PdfReader.Open(saved.FilePath, PdfDocumentOpenMode.Import);
        var layers = document.Internals.Catalog.Elements.GetDictionary("/OCProperties")!.Elements.GetArray("/OCGs")!;
        var layer = Assert.Single(layers.Elements.Select(item => ((PdfSharp.Pdf.Advanced.PdfReference)item).Value).OfType<PdfDictionary>());
        Assert.Equal("CAD", layer.Elements.GetString("/Name"));
        var annotations = document.Pages[1].Elements.GetArray("/Annots")!;
        Assert.All(annotations.Elements, item => Assert.Same(layer, ((PdfDictionary)((PdfSharp.Pdf.Advanced.PdfReference)item).Value).Elements.GetDictionary("/OC")));

        // Other viewers draw them from their appearance, with the layer on.
        var (pixels, _, _) = new PdfRenderer(File.ReadAllBytes(saved.FilePath)).Render(1, scale: 2);
        Assert.Contains(Enumerable.Range(0, pixels.Length / 4), i => pixels[i * 4 + 3] > 128);
    }

    [Fact]
    public void Closed_shapes_keep_their_fill_colour_and_type()
    {
        using var source = TestPdf.Create();
        using var saved = new TestPdf();
        List<Markup> markups =
        [
            new RectangleMarkup { Corner1 = new(10, 10), Corner2 = new(60, 50), FillColor = "#FFFF00" },
            new RectangleMarkup { Corner1 = new(70, 10), Corner2 = new(120, 50), FillColor = "#E53935", FillPattern = HatchPattern.Crosshatch },
            new CloudMarkup { Vertices = [new(10, 100), new(60, 140)], Shape = AreaShape.Box, Style = AreaLineStyle.Solid, FillColor = "#1E88E5", FillPattern = HatchPattern.Lines },
            new CadLineMarkup { Points = [new(130, 10), new(180, 10), new(180, 50)], Closed = true, FillColor = "#43A047", FillPattern = HatchPattern.Lines },
            new CadCircleMarkup { Center = new(100, 160), Radius = 25, FillColor = "#000000" },
            new CadCircleMarkup { Center = new(160, 160), Radius = 20 },
        ];
        MarkupFile.Save(MarkupFile.Load(source.FilePath), new Dictionary<int, List<Markup>> { [1] = markups }, saved.FilePath);

        var reloaded = MarkupFile.Load(saved.FilePath).MarkupsByPage[1];
        static string Fill(Markup markup) => markup is IFillable { FillColor: { } color } shape ? $"{color} {shape.FillPattern}" : "none";
        Assert.Equal(markups.Select(Fill), reloaded.Select(Fill));
    }

    static readonly PageGeometry Page = new(0, 0, 600, 600, 0);

    static CadDimensionMarkup Dimension(double x1, double y1, double x2, double y2) => new() { Start = new(x1, y1), End = new(x2, y2), MmPerPoint = 1 };

    [Fact]
    public void A_new_dimension_value_stretches_the_shape_it_measures_and_the_dimensions_on_it_follow()
    {
        var box = Line(0, 0, 100, 0, 100, 50, 0, 50);
        box.Closed = true;
        var width = Dimension(0, 0, 100, 0);
        var toTheSide = Dimension(100, 50, 130, 50); // nothing at its far end: it follows the box's corner
        Assert.True(Dimensioning.Resize(width, 150, [box, width, toTheSide], Page));
        Assert.True(Near(box.Points[0], 0, 0) && Near(box.Points[1], 150, 0) && Near(box.Points[2], 150, 50) && Near(box.Points[3], 0, 50));
        Assert.True(Near(width.End, 150, 0) && Near(width.Start, 0, 0));
        Assert.Equal(150, width.LengthMm, 6);
        Assert.True(Near(toTheSide.Start, 150, 50) && Near(toTheSide.End, 130, 50));
    }

    [Fact]
    public void A_new_dimension_value_moves_a_shape_only_its_far_end_sits_on()
    {
        var box = Line(0, 0, 100, 0, 100, 50);
        var post = Line(200, 0, 200, 50);
        var gap = Dimension(100, 0, 200, 0);
        Assert.True(Dimensioning.Resize(gap, 120, [box, post, gap], Page));
        Assert.True(Near(post.Points[0], 220, 0) && Near(post.Points[1], 220, 50));
        Assert.True(Near(box.Points[1], 100, 0));

        var loose = Dimension(300, 300, 400, 300); // a shape only at the start: that one moves back instead
        var stub = Line(300, 300, 300, 350);
        Assert.True(Dimensioning.Resize(loose, 80, [stub, loose], Page));
        Assert.True(Near(stub.Points[0], 320, 300) && Near(loose.Start, 320, 300) && Near(loose.End, 400, 300));

        Assert.False(Dimensioning.Resize(Dimension(500, 500, 550, 500), 80, [box, post], Page)); // nothing at either end
    }

    [Fact]
    public void A_new_radius_or_diameter_grows_the_circle_about_its_centre()
    {
        var circle = new CadCircleMarkup { Center = new(0, 0), Radius = 20 };
        var radius = Dimension(0, 0, 20, 0);
        var diameter = Dimension(0, -20, 0, 20);
        Assert.True(Dimensioning.Resize(radius, 30, [circle, radius, diameter], Page));
        Assert.Equal(30, circle.Radius, 6);
        Assert.True(Near(radius.End, 30, 0) && Near(diameter.Start, 0, -30) && Near(diameter.End, 0, 30));
        Assert.Contains(new ViewPoint(30, 600), Dimensioning.SnapQuadrants(circle, Page)); // its quarter points snap
    }

    static double Area(List<PdfPoint> points) =>
        points.Select((point, i) => point.X * points[(i + 1) % points.Count].Y - points[(i + 1) % points.Count].X * point.Y).Sum() / 2;

    [Theory]
    [InlineData(100, 3, 0)] // nearly flat: 0°
    [InlineData(100, 55, 30)]
    [InlineData(100, 95, 45)]
    [InlineData(55, 100, 60)]
    [InlineData(3, 100, 90)]
    [InlineData(-100, -95, -135)]
    public void Shift_turns_a_line_to_the_nearest_30_or_45_degrees_and_keeps_its_length(double x, double y, double degrees)
    {
        var end = CadGeometry.RoundedAngle(new ViewPoint(10, 20), new ViewPoint(10 + x, 20 + y));
        double radians = degrees * Math.PI / 180, length = Math.Sqrt(x * x + y * y);
        Assert.Equal(10 + length * Math.Cos(radians), end.X, 6);
        Assert.Equal(20 + length * Math.Sin(radians), end.Y, 6);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(20, 1)]
    [InlineData(25, 10)]
    [InlineData(100, 10)]
    public void Shift_rounds_sizes_to_whole_mm_up_to_1_to_20_and_to_tens_beyond(double ratio, double stepMm) =>
        Assert.Equal(stepMm, DrawingScale.RoundingStepMm(DrawingScale.FromRatio(ratio)));

    [Fact]
    public void Shift_rounds_a_rectangles_width_and_height_on_either_side_of_its_corner()
    {
        var corner = CadGeometry.RoundedCorner(new ViewPoint(10, 20), new ViewPoint(10 + 23.6, 20 - 14.4), 10);
        Assert.Equal(new ViewPoint(30, 10), corner);
    }
}
