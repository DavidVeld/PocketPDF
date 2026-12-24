namespace PurpleStreamPDF.Core.Tests;

public class SheetGridTests
{
    const double Mm = SheetGrid.PointsPerMm;

    // An A3 sheet on its side: 420 x 297 mm.
    static SheetGrid A3(GridSpacing? spacing = null, IReadOnlyList<Guide>? guides = null) => new(spacing ?? new GridSpacing(), 420 * Mm, 297 * Mm, guides);

    [Fact]
    public void The_defaults_are_10mm_major_and_1mm_minor_lines_10mm_in_from_the_edge()
    {
        var spacing = new GridSpacing();
        Assert.Equal((10, 1, 10), (spacing.MajorMm, spacing.MinorMm, spacing.BorderMm));
        Assert.True(spacing.HasMinor);
    }

    [Fact]
    public void Minor_lines_as_wide_apart_as_the_major_ones_or_none_are_left_out()
    {
        Assert.False(new GridSpacing(10, 10).HasMinor);
        Assert.False(new GridSpacing(5, 10).HasMinor);
        Assert.False(new GridSpacing(10, 0).HasMinor);
    }

    [Fact]
    public void The_grid_stops_at_the_border()
    {
        var area = A3().Area!.Value;
        Assert.Equal(10 * Mm, area.Left, 6);
        Assert.Equal(10 * Mm, area.Top, 6);
        Assert.Equal(410 * Mm, area.Right, 6);
        Assert.Equal(287 * Mm, area.Bottom, 6);
    }

    [Fact]
    public void A_border_wider_than_half_the_sheet_leaves_no_grid()
    {
        Assert.Null(A3(new GridSpacing(BorderMm: 150)).Area);
        Assert.NotNull(A3(new GridSpacing(BorderMm: 0)).Area);
    }

    [Fact]
    public void Lines_run_from_the_border_every_spacing_including_the_far_edge_when_on_the_step()
    {
        var lines = SheetGrid.Lines(10 * Mm, 410 * Mm, 10);
        Assert.Equal(41, lines.Count);
        Assert.Equal(10 * Mm, lines[0], 6);
        Assert.Equal(410 * Mm, lines[^1], 6);
        Assert.Equal(5, SheetGrid.Lines(0, 47 * Mm, 10).Count); // 0, 10, 20, 30, 40
        Assert.Empty(SheetGrid.Lines(0, 100, 0));
    }

    [Fact]
    public void Lines_too_close_together_on_screen_are_not_shown()
    {
        var grid = A3();
        Assert.Equal(1, grid.FinestShown(3)); // 1 mm is 8.5 screen units apart: shown
        Assert.Equal(10, grid.FinestShown(1)); // 1 mm is 2.8 apart: only the 10 mm lines
        Assert.Null(grid.FinestShown(0.1)); // even 10 mm is 2.8 apart
    }

    [Fact]
    public void A_point_near_a_crossing_snaps_onto_it()
    {
        var snap = A3().Snap(new ViewPoint(31 * Mm, 52 * Mm), radius: 5 * Mm, screenUnitsPerPoint: 1);
        Assert.Equal(SnapKind.Grid, snap!.Value.Kind);
        Assert.Equal(30 * Mm, snap.Value.Point.X, 6);
        Assert.Equal(50 * Mm, snap.Value.Point.Y, 6);
    }

    [Fact]
    public void A_point_near_only_one_line_snaps_onto_that_line_and_keeps_the_other_coordinate()
    {
        // Zoomed in, so 1 mm lines show and the reach is small.
        var snap = A3().Snap(new ViewPoint(30.2 * Mm, 50.5 * Mm), radius: 0.3 * Mm, screenUnitsPerPoint: 10);
        Assert.Equal(30 * Mm, snap!.Value.Point.X, 6);
        Assert.Equal(50.5 * Mm, snap.Value.Point.Y, 6);
    }

    [Fact]
    public void Nothing_in_reach_snaps_to_nothing()
    {
        Assert.Null(A3().Snap(new ViewPoint(30.5 * Mm, 50.5 * Mm), radius: 0.3 * Mm, screenUnitsPerPoint: 10));
    }

    [Fact]
    public void Outside_the_border_only_the_border_snaps()
    {
        var snap = A3().Snap(new ViewPoint(3 * Mm, 6 * Mm), radius: 5 * Mm, screenUnitsPerPoint: 10);
        Assert.Equal(new ViewPoint(3 * Mm, 10 * Mm).X, snap!.Value.Point.X, 6); // no grid line left of the border
        Assert.Equal(10 * Mm, snap.Value.Point.Y, 6);
    }

    [Fact]
    public void A_guide_wins_over_a_grid_line_as_near()
    {
        var grid = A3(guides: [new Guide(GuideAxis.Vertical, 31 * Mm)]); // the cursor half way between it and the 30 mm line
        var snap = grid.Snap(new ViewPoint(30.5 * Mm, 51 * Mm), radius: 1.5 * Mm, screenUnitsPerPoint: 1);
        Assert.Equal(31 * Mm, snap!.Value.Point.X, 6);
        Assert.Equal(50 * Mm, snap.Value.Point.Y, 6);
    }

    [Fact]
    public void Guides_snap_on_a_sheet_whose_border_leaves_no_grid()
    {
        var grid = A3(new GridSpacing(BorderMm: 500), [new Guide(GuideAxis.Horizontal, 100)]);
        var snap = grid.Snap(new ViewPoint(40, 103), radius: 5, screenUnitsPerPoint: 1);
        Assert.Equal(new ViewPoint(40, 100), snap!.Value.Point);
    }

    [Fact]
    public void Ruler_numbers_are_at_least_the_gap_apart_with_marks_between()
    {
        // 2.83 screen units per mm: numbers every 20 mm (56.7 apart), marks every 2 mm, a longer one at 10.
        var ticks = SheetGrid.RulerTicks(0, 100 * Mm, screenUnitsPerPoint: 1);
        Assert.Equal([0, 20, 40, 60, 80, 100], ticks.Where(tick => tick.Level == 0).Select(tick => tick.Mm));
        Assert.Contains(ticks, tick => tick.Mm == 10 && tick.Level == 1);
        Assert.Contains(ticks, tick => tick.Mm == 2 && tick.Level == 2);
        Assert.Equal(51, ticks.Count);
    }

    [Fact]
    public void Ruler_starts_at_the_first_mark_in_view()
    {
        var ticks = SheetGrid.RulerTicks(-15 * Mm, 15 * Mm, screenUnitsPerPoint: 10); // 28 per mm: numbers every 2 mm
        Assert.Equal(-15, ticks[0].Mm, 6);
        Assert.Contains(ticks, tick => tick.Mm == -14 && tick.Level == 0);
        Assert.Equal(15, ticks[^1].Mm, 6);
    }

    [Fact]
    public void A_dragged_guide_lands_on_the_nearest_ruler_mark()
    {
        Assert.Equal(124 * Mm, SheetGrid.RoundToRuler(124.7 * Mm, screenUnitsPerPoint: 1), 6); // marks every 2 mm
        Assert.Equal(125 * Mm, SheetGrid.RoundToRuler(124.7 * Mm, screenUnitsPerPoint: 3), 6); // every 1 mm
    }

    [Theory]
    [InlineData("5", 5.0)]
    [InlineData(" 2.5 mm", 2.5)]
    [InlineData("2,5", 2.5)]
    [InlineData("0", 0.0)]
    public void Typed_sizes_are_read_in_mm(string text, double mm) => Assert.Equal(mm, SheetGrid.ParseMm(text));

    [Theory]
    [InlineData("")]
    [InlineData("ten")]
    [InlineData("-1")]
    [InlineData("5000")]
    public void Typed_sizes_that_are_not_sizes_are_refused(string text) => Assert.Null(SheetGrid.ParseMm(text));

    [Theory]
    [InlineData(90)]
    [InlineData(-90)]
    [InlineData(180)]
    [InlineData(360)]
    public void A_guide_turns_with_the_drawing(int degrees)
    {
        var before = new PageGeometry(0, 0, 400, 300, 90);
        var after = before with { Rotation = PageGeometry.NormalizeRotation(90 + degrees) };
        // The guides through a point of the drawing still go through it.
        var point = before.ToPdf(new ViewPoint(40, 70));
        var turned = new[] { new Guide(GuideAxis.Vertical, 40), new Guide(GuideAxis.Horizontal, 70) }.Select(guide => guide.Turned(degrees, before.ViewWidth, before.ViewHeight)).ToList();
        Assert.Equal(after.ToView(point).X, Assert.Single(turned, guide => guide.Axis == GuideAxis.Vertical).At, 6);
        Assert.Equal(after.ToView(point).Y, Assert.Single(turned, guide => guide.Axis == GuideAxis.Horizontal).At, 6);
    }
}
