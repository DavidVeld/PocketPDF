using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Media;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

/// <summary>Mirror: in a line drawn by two points. MirrorPick: in a line of the drawing or a markup, clicked.</summary>
public enum TransformCommand { Move, Copy, Rotate, Mirror, MirrorPick }

/// <summary>
/// Move, Copy and Rotate: precision commands on the selected markups, with snapped points. Move and Copy take a base point,
/// then where it goes; Rotate takes the centre, a reference point, then where the reference turns to. A value typed in the
/// status bar replaces the last click: a distance towards the cursor, or an angle the way the cursor turns. Mirror takes two
/// points of the mirror line, or one click on a line already there.
/// </summary>
public sealed partial class MarkupCanvas
{
    TransformCommand? _transform;
    List<Markup> _transformed = [];
    double? _typedTransform;

    /// <summary>The command picking points now, or null.</summary>
    public TransformCommand? Transforming => _transform;

    /// <summary>What the command asks for next, for the status bar.</summary>
    public event Action<string>? TransformPrompt;

    /// <summary>The command has ended, done or cancelled, with a note for the status bar (what a rotation left out) or null.</summary>
    public event Action<string?>? TransformEnded;

    string? _transformNote;

    /// <summary>
    /// A distance (Move, Copy; real mm) or angle (Rotate; degrees) typed in the status bar. The preview and the last click use
    /// it, in the cursor's direction. Null follows the cursor.
    /// </summary>
    public double? TypedTransform
    {
        get => _typedTransform;
        set
        {
            _typedTransform = value;
            if (_transform != null) RedrawOverlay();
        }
    }

    /// <summary>Starts the command on the selected markups. False if nothing is selected.</summary>
    public bool StartTransform(TransformCommand command)
    {
        if (_selection.Count == 0 || _page == null) return false;
        var markups = _selection.ToList();
        StartPicking(command switch { TransformCommand.Rotate => 3, TransformCommand.MirrorPick => 1, _ => 2 }, PickPreview.Line, FinishTransform);
        (_transform, _transformed, _typedTransform) = (command, markups, null); // after StartPicking, which drops whatever was being drawn
        TransformPrompt?.Invoke(Prompt());
        return true;
    }

    /// <summary>Ends the command, done or not (from <see cref="CancelPicking"/>).</summary>
    void EndTransform()
    {
        if (_transform == null) return;
        (_transform, _transformed, _typedTransform) = (null, [], null);
        var note = _transformNote;
        _transformNote = null;
        TransformEnded?.Invoke(note);
    }

    string Prompt()
    {
        int picked = _picks?.Count ?? 0;
        return (_transform, picked) switch
        {
            (TransformCommand.Rotate, 0) => "Rotate: click the centre to turn about",
            (TransformCommand.Rotate, 1) => "Rotate: click a reference point (its direction is the start angle)",
            (TransformCommand.Rotate, _) => "Rotate: click where the reference turns to, or type an angle and press Enter. Ctrl: 5° steps. Shift: keep the original (copy)",
            (TransformCommand.MirrorPick, _) => "Mirror: click a line to mirror in, of the drawing or a markup. Ctrl: move instead of copy",
            (TransformCommand.Mirror, 0) => "Mirror: click the first point of the mirror line",
            (TransformCommand.Mirror, _) => "Mirror: click the second point of the mirror line. Shift: 0, 20, 30, 45, 60, 70, 90°. Ctrl: move instead of copy",
            (var command, 0) => $"{command}: click the base point",
            (TransformCommand.Copy, _) => "Copy: click where the base point goes, or type a distance and press Enter (towards the cursor). Shift: 0, 20, 30, 45, 60, 70, 90°. Ctrl: move instead",
            _ => "Move: click where the base point goes, or type a distance and press Enter (towards the cursor). Shift: 0, 20, 30, 45, 60, 70, 90°. Ctrl: copy",
        };
    }

    /// <summary>Whether the command copies now: Copy and Mirror unless Ctrl is held, Move with Ctrl, Rotate with Shift.</summary>
    bool TransformCopies
    {
        get
        {
            var modifiers = Keyboard.Modifiers;
            return _transform switch
            {
                TransformCommand.Copy or TransformCommand.Mirror or TransformCommand.MirrorPick => !modifiers.HasFlag(ModifierKeys.Control),
                TransformCommand.Move => modifiers.HasFlag(ModifierKeys.Control),
                _ => modifiers.HasFlag(ModifierKeys.Shift),
            };
        }
    }

    /// <summary>
    /// Where the cursor snaps while the command picks: to the drawing and the markups as usual (Ctrl and Shift choose copy
    /// and angle steps here, so they don't turn snapping off), or with Shift on the destination of a move, onto the angle steps.
    /// </summary>
    ViewPoint SnappedForTransform(ViewPoint point, ViewPoint? from)
    {
        _snapMarker = null;
        if (_transform == TransformCommand.MirrorPick) return point; // a line is picked, not a point
        if (_transform != TransformCommand.Rotate && _picks is { Count: 1 } && from is { } start && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            return MarkupTransform.SteppedDirection(start, point);
        return SnapEnabled ? SnappedToLineWork(point, from) : point;
    }

    /// <summary>
    /// The change the command makes with these picks and the last point (the cursor or the click): the map for the
    /// markups, the distance (real mm) or angle it comes to, and a mirror's line. Null until enough is picked.
    /// </summary>
    (Func<PdfPoint, PdfPoint> Map, double Amount, (ViewPoint A, ViewPoint B)? Axis)? TransformTo(List<ViewPoint> picks, ViewPoint last)
    {
        if (_page == null) return null;
        if (_transform is TransformCommand.Mirror or TransformCommand.MirrorPick)
        {
            var axis = _transform == TransformCommand.MirrorPick ? AxisAt(last)
                : picks.Count == 1 && CloudGeometry.Distance(picks[0], last) > 1e-6 ? (picks[0], last) : null;
            return axis is var (a, b) ? (MarkupTransform.Reflection(_page, a, b), 0, axis) : null;
        }
        if (_transform == TransformCommand.Rotate)
        {
            if (picks.Count < 2) return null;
            double degrees = MarkupTransform.TurnDegrees(picks[0], picks[1], last);
            if (_typedTransform is { } typed) degrees = MarkupTransform.TypedTurn(typed, degrees);
            else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) degrees = MarkupTransform.Rounded(degrees, 5);
            return (MarkupTransform.Rotation(_page, picks[0], degrees), degrees, null);
        }
        if (picks.Count < 1) return null;
        var to = NextCadLinePoint(picks[0], last, _typedTransform); // the typed distance towards the cursor
        return (MarkupTransform.Translation(_page, picks[0], to), CloudGeometry.Distance(picks[0], to) * MmPerPoint, null);
    }

    /// <summary>The line to mirror in under the cursor: a markup's straight edge, or else the drawing's line (a dashed gridline whole).</summary>
    (ViewPoint A, ViewPoint B)? AxisAt(ViewPoint position)
    {
        var onMarkups = VisibleMarkups.Where(markup => markup is not (CadCircleMarkup or CloudMarkup { Shape: AreaShape.Circle }))
            .SelectMany(markup => Dimensioning.SnapSegments(markup, _page!))
            .Where(segment => CloudGeometry.Distance(segment.A, segment.B) > 1e-6)
            .Select(segment => (Segment: segment, Distance: CloudGeometry.Distance(position, CloudGeometry.NearestPointOnEdges([segment.A, segment.B], position).Point)))
            .Where(found => found.Distance <= SnapRadius)
            .OrderBy(found => found.Distance).Select(found => ((ViewPoint A, ViewPoint B)?)found.Segment).FirstOrDefault();
        return onMarkups ?? _snaps?.LineThrough(position, SnapRadius);
    }

    /// <summary>The markups the command changes: all selected, except the ones that can't turn that far or mirror in that line.</summary>
    List<Markup> TransformedMarkups(double amount, (ViewPoint A, ViewPoint B)? axis) =>
        axis is var (a, b) ? _transformed.Where(markup => MarkupTransform.Mirrors(markup, a, b)).ToList()
        : _transform == TransformCommand.Rotate ? _transformed.Where(markup => MarkupTransform.Turns(markup, amount)).ToList() : _transformed;

    /// <summary>The last click (or Enter, see <see cref="ApplyTypedTransform"/>): moves or copies the markups, as one undo step, and selects the result.</summary>
    void FinishTransform(List<ViewPoint> picks)
    {
        if (TransformTo(picks.SkipLast(1).ToList(), picks[^1]) is not { } change)
        {
            if (_transform != TransformCommand.MirrorPick) return;
            (_picks, _onPicked) = ([], FinishTransform); // a click off any line: still picking
            TransformPrompt?.Invoke("Mirror: no line there. Click a line of the drawing or a markup");
            return;
        }
        var (map, amount, axis) = change;
        var markups = TransformedMarkups(amount, axis);
        bool copies = TransformCopies;
        int leftOut = _transformed.Count - markups.Count;
        if (markups.Count == 0)
        {
            NoticeLeftOut(leftOut);
            return;
        }
        List<Markup> result;
        if (copies)
        {
            result = markups.Select(markup => markup.CopyMapped(map)).ToList();
            _markups.AddRange(result);
        }
        else
        {
            foreach (var markup in markups) markup.Map(map);
            result = markups;
        }
        if (axis is var (a, b)) foreach (var markup in result) MarkupTransform.AfterMirror(markup, _page!, a, b);
        else if (_transform == TransformCommand.Rotate) foreach (var markup in result) MarkupTransform.AfterTurn(markup, _page!, amount);
        MarkupsChanged?.Invoke();
        Select(copies ? result : _transformed); // moved or turned: the whole selection stays, with what couldn't turn
        NoticeLeftOut(leftOut);
    }

    /// <summary>Notes which selected markups a rotation left as they were, for when the command ends.</summary>
    void NoticeLeftOut(int count)
    {
        if (count == 0) return;
        _transformNote = _transform is TransformCommand.Mirror or TransformCommand.MirrorPick
            ? $"{count} not mirrored: rectangles and box or round clouds mirror only in lines at steps of 45°, placed sheets not at all"
            : $"{count} not turned: rectangles and box or round clouds turn only in steps of 90°, placed sheets not at all";
    }

    /// <summary>
    /// Enter in the status bar: finishes the command with the typed distance or angle, towards the cursor, as a click there
    /// would. False if the points before it aren't picked yet.
    /// </summary>
    public bool ApplyTypedTransform(double value)
    {
        if (_transform is not { } command || _picks is not { } picks || picks.Count < (command == TransformCommand.Rotate ? 2 : 1)) return false;
        _typedTransform = value;
        var onPicked = _onPicked;
        _onPicked = null;
        onPicked?.Invoke([.. picks, _mousePosition]);
        if (_picks == picks) CancelPicking();
        Redraw();
        return true;
    }

    /// <summary>The markups where they'd go, faded, the line from the base point (or the centre's two arms), and the amount in the status bar.</summary>
    void DrawTransformPreview(List<ViewPoint> picks)
    {
        var thin = 1.5 / _screenUnitsPerPoint;
        DoubleCollection dashes = [4, 4];
        foreach (var point in picks) Children.Add(CreateSnapMarker(new SnapPoint(point, SnapKind.Intersection)));
        void Arm(ViewPoint from, ViewPoint to) =>
            Children.Add(new Line { X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = Brushes.DodgerBlue, StrokeThickness = thin, StrokeDashArray = dashes });
        if (_transform == TransformCommand.Rotate && picks.Count == 1)
        {
            Arm(picks[0], _mousePosition);
            return;
        }
        if (TransformTo(picks, _mousePosition) is not { } change) return;
        var (map, amount, axis) = change;
        if (axis is var (a, b)) Arm(a, b);
        else if (_transform == TransformCommand.Rotate)
        {
            Arm(picks[0], picks[1]);
            var reference = picks[1].X == picks[0].X && picks[1].Y == picks[0].Y ? new ViewPoint(picks[0].X + 1, picks[0].Y) : picks[1];
            var turned = _page!.ToView(map(_page.ToPdf(reference))); // the reference arm where it turns to: on the typed or rounded angle
            double armLength = Math.Max(CloudGeometry.Distance(picks[0], _mousePosition), CloudGeometry.Distance(picks[0], reference));
            double scale = armLength / Math.Max(CloudGeometry.Distance(picks[0], turned), 1e-9);
            Arm(picks[0], new ViewPoint(picks[0].X + (turned.X - picks[0].X) * scale, picks[0].Y + (turned.Y - picks[0].Y) * scale));
        }
        else Arm(picks[0], _page!.ToView(map(_page.ToPdf(picks[0]))));
        foreach (var markup in TransformedMarkups(amount, axis))
        {
            var ghost = markup.CopyMapped(map, keepAuthor: true);
            if (axis is var (from, to)) MarkupTransform.AfterMirror(ghost, _page!, from, to);
            else if (_transform == TransformCommand.Rotate) MarkupTransform.AfterTurn(ghost, _page!, amount);
            foreach (var shape in CreateShapes(ghost))
            {
                shape.Opacity = 0.6;
                Children.Add(shape);
            }
        }
        if (axis == null) CadSizeChanged?.Invoke(Math.Abs(amount), 0); // the distance or angle so far, where the user can type over it
    }
}
