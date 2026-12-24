using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

public enum MarkupTool
{
    Select, Text, Callout, Tag, Cloud, Pen, Highlight, Line, Rectangle, Mask, SelectText, Measure,
    CadLine, CadPolyline, CadRectangle, CadCircle, CadOffset, CadTrim, CadFillet, CadHatch, CadDimension,
}

/// <summary>Where the arrange commands move the selected markups in the stack.</summary>
public enum Stacking { Up, Down, ToFront, ToBack }

/// <summary>
/// Transparent drawing layer over one page. Canvas units are view points (top-left origin, 1 unit = 1 pt),
/// so it zooms together with the page. The markup list is the truth; the canvas is redrawn from it.
/// Shapes come from the same Core geometry the PDF writer uses, so the screen matches the saved file.
/// </summary>
public sealed partial class MarkupCanvas : Canvas
{
    /// <summary>Size of the grips on the selected markup, in screen units, whatever the zoom.</summary>
    const double GripSize = 8;

    /// <summary>
    /// A grip on the selected markup: a cloud's vertex (or its tag, after the vertices), a callout's arrow tip (0) or label (1),
    /// a line's ends or a rectangle's corners (0 and 1), a text box's bottom right corner (0).
    /// </summary>
    sealed record Grip(Markup Markup, int Index);

    /// <summary>Blur of the glow round selected markups, in screen units: it shows about 5 pixels either side at any zoom.</summary>
    const double SelectionGlowScreenSize = 12;
    /// <summary>One shared glow, so a zoom change resizes it on every selected shape at once.</summary>
    readonly DropShadowEffect _selectionGlow = new() { Color = Colors.DodgerBlue, ShadowDepth = 0, BlurRadius = SelectionGlowScreenSize, Opacity = 1 };
    /// <summary>How much a selected markup's glow and outline grow while the mouse is over it, as it can be dragged.</summary>
    const double HoverGrowth = 1.75;
    readonly DropShadowEffect _hoverGlow = new() { Color = Colors.DodgerBlue, ShadowDepth = 0, BlurRadius = SelectionGlowScreenSize * HoverGrowth, Opacity = 1 };
    Markup? _hoveredSelection; // the selected markup under the mouse
    static readonly FontFamily LabelFont = new(TextLayout.ScreenFontFamily);

    PageGeometry? _page;
    List<Markup> _markups = [];
    MarkupTool _tool;

    // Drawing in progress.
    readonly List<ViewPoint> _cloudVertices = [];
    ViewPoint? _firstPoint; // a line's start, or a rectangle's, box's or circle's first corner
    CloudMarkup? _areaAwaitingTag; // a finished area whose tag hasn't been placed yet
    Markup? _markupBeingTyped; // a callout or tag whose text is being typed; shown meanwhile, added once the text is in
    ViewPoint? _rawMousePosition; // where the mouse really is, before snapping
    List<ViewPoint>? _freehandStroke; // points of the pen or highlighter stroke while the mouse button is held
    ViewPoint _mousePosition;
    ViewPoint? _dragPreviousPosition;
    Grip? _draggedGrip; // while dragging a grip instead of the whole markup
    (ViewPoint Centre, double From)? _turnStart; // while dragging a rotate grip: the box's middle it turns about, and how far it was turned
    Markup? _leaderEditing; // the selected text or callout whose leader was clicked: its break point and tip show
    int _leaderIndex; // which of _leaderEditing's leaders, as LeadersOf lists them
    CloudMarkup? _tagDragged; // a callout grabbed by its text: the drag moves the text (and break point), not the area
    bool _dragMovedMarkup;
    ViewPoint _dragStart;
    (double X, double Y) _dragOffset; // how far the drag has moved the markups so far, in view space
    ViewPoint _dragFrom; // the point a drag carries to a snap: the dragged grip, or the selection's snap point nearest where it was picked up
    bool _dragCopies; // Ctrl: the first move drops copies, and the copies are dragged
    Markup? _deselectIfClicked; // Shift on a selected markup: a click takes it out of the selection, a drag moves the selection
    TextBox? _textEditor;
    ViewRect? _textFrame; // the box dragged for wrapping text, shown while it is typed
    Action<string>? _onTextCommitted; // what Enter does with the typed text; null after Esc
    Markup? _editingMarkup; // the markup whose text is being retyped; hidden meanwhile
    readonly List<Markup> _selection = [];
    ViewPoint? _windowStart; // where a selection window was started, while dragging it
    bool _windowToggles; // Shift was held: the window adds what it touches to the selection, or takes it out if already in
    PageText? _pageText;
    (int Start, int End)? _textSelection; // character indexes; Start is where the drag began
    bool _isSelectingText;
    SnapIndex? _snaps;
    SnapPoint? _snapMarker; // what the cursor snaps to right now, shown as a small symbol
    (ViewPoint From, ViewPoint To)[] _kneeGuides = []; // dashed lines from a leader's start or tip to the break point squared off with it
    readonly List<ViewPoint> _measurePoints = [];
    readonly List<MeasureMarkup> _measures = []; // the Measure tool's results: shown until Esc or another tool, never saved (CAD dimensions stay)
    // Picking points for the window: calibrating, and clipping or lining up a placed sheet.
    List<ViewPoint>? _picks;
    int _pickCount;
    PickPreview _pickPreview;
    Action<List<ViewPoint>>? _onPicked;
    SnapIndex? _pickSnaps; // snap to these instead of the drawing and markups (a placed sheet's own lines)
    DxfDrawing? _placing; // line work following the cursor until a click places it (Import DXF), while picking
    int _placingTurns; // its quarter turns anticlockwise: R or Space adds one
    string? _placingColor; // all of it in this colour (a palette symbol); null for the current colours
    double _screenUnitsPerPoint = 1;
    readonly List<ViewPoint> _cadPoints = []; // a CAD line's start, a polyline's points so far, or a circle's centre
    CadMarkup? _offsetSource; // the entity the Offset tool copies, once picked
    bool _showCadLayer = true;
    IReadOnlySet<string> _hiddenLayers = new HashSet<string>();
    bool _cadHairlines;

    public MarkupCanvas()
    {
        Background = Brushes.Transparent; // needed to receive clicks on empty areas
    }

    /// <summary>Raised whenever a markup is added, moved, restyled or deleted.</summary>
    public event Action? MarkupsChanged;

    /// <summary>Raised when a different markup (or none) is selected.</summary>
    public event Action? SelectionChanged;

    /// <summary>Right-click ▸ Properties on a markup.</summary>
    public event Action? PropertiesRequested;

    /// <summary>Right-click ▸ Save to tool palette… on a markup.</summary>
    public event Action? SaveToPaletteRequested;

    /// <summary>Which markups the right-click menu offers to save to the tool palette; null (the palette switched off) offers none.</summary>
    public Func<Markup, bool>? CanSaveToPalette { get; set; }

    /// <summary>The selected markups on this page, in drawing order.</summary>
    public IReadOnlyList<Markup> Selection => _selection;

    /// <summary>The selected markup when exactly one is selected: it shows grips and can be edited. Null otherwise.</summary>
    public Markup? SelectedMarkup => _selection.Count == 1 ? _selection[0] : null;

    /// <summary>True when every markup shown on the page is selected (and there is at least one).</summary>
    public bool IsAllSelected => _selection.Count > 0 && _selection.Count == VisibleMarkups.Count();

    /// <summary>The page's markups, less the CAD entities while the CAD layer is switched off, and those on layers that are off.</summary>
    IEnumerable<Markup> VisibleMarkups => _markups.Where(IsShown);

    bool IsShown(Markup markup) => (_showCadLayer || markup is not CadMarkup)
        && !(PdfLayers.LayerOf(markup) is { } layer && _hiddenLayers.Contains(layer));

    /// <summary>The names of the document's layers that are off: their markups are not shown, and can't be selected.</summary>
    public IReadOnlySet<string> HiddenLayers
    {
        get => _hiddenLayers;
        set
        {
            _hiddenLayers = value;
            Select(_selection.Where(IsShown));
            Redraw();
        }
    }

    /// <summary>The layer new CAD entities go on (the active one, as <see cref="PdfLayers.ForNewCad"/> picks it); null for the CAD layer.</summary>
    public string? NewCadLayer { get; set; }

    /// <summary>Puts the selected markups on the layer of that name, as one change. On a layer that is off, they go.</summary>
    public void PutSelectionOnLayer(string layer)
    {
        ChangeSelected(markup =>
        {
            // A CAD entity on no layer is on the CAD layer already: kept that way, it reads back the same from the file.
            string? value = markup is CadMarkup && layer == PdfLayers.CadLayerName ? null : layer;
            return markup.Layer != value && Do(() => markup.Layer = value);
        });
        Select(_selection.Where(IsShown));
    }

    /// <summary>The CAD lines and circles that trim, offset and hatch work with (not hatches or dimensions).</summary>
    IEnumerable<CadMarkup> CadEdges => VisibleMarkups.OfType<CadMarkup>().Where(markup => markup is not (CadHatchMarkup or CadDimensionMarkup));

    /// <summary>Whether the CAD entities are shown (and can be selected). The file keeps them either way.</summary>
    public bool ShowCadLayer
    {
        get => _showCadLayer;
        set
        {
            _showCadLayer = value;
            if (!value) Select(_selection.Where(IsShown));
            Redraw();
        }
    }

    /// <summary>View > Line weights off: CAD lines and circles drawn one screen unit wide, as the page's own drawing is. The file keeps their weights.</summary>
    public bool CadHairlines
    {
        get => _cadHairlines;
        set
        {
            _cadHairlines = value;
            Redraw();
        }
    }

    double CadStroke(CadMarkup markup) => _cadHairlines ? 1 / _screenUnitsPerPoint : markup.LineWidth;

    public static bool IsCadTool(MarkupTool tool) =>
        tool is MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle or MarkupTool.CadCircle or MarkupTool.CadOffset or MarkupTool.CadTrim or MarkupTool.CadFillet or MarkupTool.CadHatch or MarkupTool.CadDimension;

    /// <summary>How far the Offset tool copies, in real mm, as typed in the status bar.</summary>
    public double OffsetDistanceMm { get; set; } = 200;

    /// <summary>The Fillet tool's radius, or with <see cref="FilletChamfer"/> how far back along each line the corner is cut, in real mm. 0: a sharp corner.</summary>
    public double FilletDistanceMm { get; set; }

    /// <summary>Whether the Fillet tool cuts the corner off straight (a chamfer) rather than rounding it.</summary>
    public bool FilletChamfer { get; set; }

    /// <summary>
    /// The size of the CAD shape being drawn, up to the cursor, in real mm: a line's length (and 0), a rectangle's width
    /// and length, or a circle's radius (and 0). The window shows it where the user can type over it.
    /// </summary>
    public event Action<double, double>? CadSizeChanged;

    double? _typedFirstMm, _typedSecondMm;

    /// <summary>
    /// A size typed in the status bar, in real mm: a CAD line's length, or a rectangle's width. The preview and the next
    /// click use it, towards the cursor. Null follows the cursor.
    /// </summary>
    public double? TypedFirstMm
    {
        get => _typedFirstMm;
        set
        {
            _typedFirstMm = value;
            if (_cadPoints.Count > 0) Redraw();
        }
    }

    /// <summary>A CAD rectangle's height typed in the status bar, in real mm, as <see cref="TypedFirstMm"/>.</summary>
    public double? TypedSecondMm
    {
        get => _typedSecondMm;
        set
        {
            _typedSecondMm = value;
            if (_cadPoints.Count > 0) Redraw();
        }
    }

    /// <summary>Shift or Ctrl went down or up: the point under the cursor snaps differently, though the mouse didn't move.</summary>
    public void RefreshCursor()
    {
        ShowSelectionCursor();
        if (_page == null || _rawMousePosition is not { } raw || (_cadPoints.Count == 0 && _picks == null)) return;
        _mousePosition = UsesSnapping ? Snapped(raw, LastDrawnPoint) : raw;
        Redraw();
    }

    /// <summary>Selects these markups (of this page) instead of the current selection.</summary>
    public void Select(IEnumerable<Markup> markups)
    {
        var selected = markups.Distinct().ToList();
        if (selected.SequenceEqual(_selection)) return;
        _selection.Clear();
        _selection.AddRange(selected);
        _leaderEditing = null;
        SelectionChanged?.Invoke();
        Redraw();
        ShowSelectionCursor();
    }

    /// <summary>
    /// Select tool: over a selected markup the move cross, as it can be dragged, and its outline grows; with Shift held, + over
    /// a markup a click adds to the selection, - over one it takes out.
    /// </summary>
    void ShowSelectionCursor()
    {
        if (Tool != MarkupTool.Select || _matchSource != null) return; // matching keeps its own cursor
        var markup = SelectedSheet == null ? TagNear(Mouse.DirectlyOver, ToViewPoint(Mouse.GetPosition(this))) as Markup : null;
        Cursor = markup == null ? null
            : Keyboard.Modifiers == ModifierKeys.Shift ? _selection.Contains(markup) ? RemoveFromSelectionCursor : AddToSelectionCursor
            : _selection.Contains(markup) ? Cursors.SizeAll
            : null;
        ShowHoveredSelection(markup != null && _selection.Contains(markup) && _dragPreviousPosition == null ? markup : null);
    }

    void ShowHoveredSelection(Markup? hovered)
    {
        if (hovered == _hoveredSelection) return;
        var redrawn = new[] { _hoveredSelection, hovered }.OfType<Markup>().Where(_markups.Contains).ToList();
        _hoveredSelection = hovered;
        if (redrawn.Count > 0) RedrawMarkups(redrawn);
    }

    public void SelectAll() => Select(VisibleMarkups);

    Markup? _matchSource; // while matching properties: the markup whose style a click puts on another

    /// <summary>
    /// Match properties: the selected markup's style goes onto each markup clicked next (line to line, fill to fill, text
    /// to text; see <see cref="StyleMatch"/>), each an undo step. A click on empty paper, Esc or another tool ends it.
    /// </summary>
    public void StartMatchProperties()
    {
        if (SelectedMarkup is not { } source || !StyleMatch.CanMatch(source))
        {
            MeasureReadout?.Invoke("Match properties: select one markup first (Select tool), the one whose style to copy");
            return;
        }
        _matchSource = source;
        Cursor = Cursors.Pen;
        MeasureReadout?.Invoke("Match properties: click the markups to give them this one's style. Click empty paper or press Esc to end");
    }

    void EndMatchProperties()
    {
        if (_matchSource == null) return;
        _matchSource = null;
        Cursor = null;
        MeasureReadout?.Invoke("");
    }

    /// <summary>Where the mouse is on the page, or null when it isn't over it.</summary>
    public ViewPoint? MousePosition => IsMouseOver ? _rawMousePosition : null;

    public string CurrentColor { get; set; } = "#E53935";
    public double CurrentLineWidth { get; set; } = 1;
    public double CurrentFontSize { get; set; } = 12;
    /// <summary>How new lines, callouts and tags end: arrow, dot or nothing.</summary>
    public LineEnding CurrentEnding { get; set; } = LineEnding.Arrow;
    /// <summary>How new lines start, at their first click (their tail).</summary>
    public LineEnding CurrentStartEnding { get; set; } = LineEnding.None;
    /// <summary>The shape new clouds, callouts and tags mark: two corners of a box or circle, or a free polygon.</summary>
    public AreaShape CurrentShape { get; set; } = AreaShape.Box;
    /// <summary>A new circle shape is kept round (a circle), not an oval.</summary>
    public bool CurrentShapeRound { get; set; }
    public AreaLineStyle CurrentLineStyle { get; set; } = AreaLineStyle.Cloud;
    /// <summary>Fill of new rectangles and masks, or null for none.</summary>
    public string? CurrentFill { get; set; }
    /// <summary>How solid new fills and hatches are, 0 to 1. A mask is always solid: it hides what is under it.</summary>
    public double CurrentFillOpacity { get; set; } = 1;
    /// <summary>Font of new text, callouts, tags and measurements, or null for the default.</summary>
    public string? CurrentFont { get; set; }
    public TextAlign CurrentTextAlign { get; set; }
    public TextVerticalAlign CurrentTextVerticalAlign { get; set; }
    /// <summary>The meaning given to new markups by the tool template in use; null for a plain tool.</summary>
    public string? CurrentSubject { get; set; }

    /// <summary>Markups whose font can change: text, callouts, tags (also a cloud's), measurements and dimensions.</summary>
    public static bool TakesFont(Markup markup) => markup is TextMarkup or MeasureMarkup or CadDimensionMarkup or CloudMarkup { TextPosition: not null };

    /// <summary>Cloud and callout mark an area; the callout then asks where its text goes. A tag points at a spot instead.</summary>
    bool IsAreaTool => Tool is MarkupTool.Cloud or MarkupTool.Callout;

    /// <summary>Screen units per canvas unit at the current zoom. Keeps the grips the same size on screen.</summary>
    public double ScreenUnitsPerPoint
    {
        get => _screenUnitsPerPoint;
        set
        {
            _screenUnitsPerPoint = value;
            _selectionGlow.BlurRadius = SelectionGlowScreenSize / value; // the blur is in canvas units, so it would grow with the zoom
            _hoverGlow.BlurRadius = SelectionGlowScreenSize * HoverGrowth / value;
            if (_cadHairlines || _selection.Count > 0) Redraw(); // the hairlines and selection outlines keep their width on screen too
            else RedrawOverlay(); // grips, snap symbols and sizes keep their size on screen
        }
    }

    public MarkupTool Tool
    {
        get => _tool;
        set
        {
            CancelDrawing();
            _measures.Clear();
            _tool = value;
            Select([]);
            ClearTextSelection();
            Cursor = value switch
            {
                MarkupTool.SelectText => Cursors.IBeam,
                MarkupTool.CadTrim or MarkupTool.CadOffset or MarkupTool.CadFillet => PickboxCursor,
                MarkupTool.Pen => PenCursor,
                MarkupTool.Highlight => HighlightCursor,
                MarkupTool.Measure => MeasureCursor,
                MarkupTool.Cloud => CloudCursor,
                MarkupTool.Tag => TagCursor,
                _ => null,
            };
            Redraw();
        }
    }

    public void ShowPage(PageGeometry page, List<Markup> markups)
    {
        CancelDrawing();
        _measures.Clear();
        _page = page;
        _markups = markups;
        Select([]);
        _pageText = null; // the window hands over the new page's text and line work when they're read
        _snaps = null;
        ClearTextSelection();
        Width = page.ViewWidth;
        Height = page.ViewHeight;
        Redraw();
        PageShown?.Invoke();
    }

    /// <summary>After <see cref="ShowPage"/>: another page, or the same one turned.</summary>
    public event Action? PageShown;

    /// <summary>The current page's text, for the Text-select tool. Null until it has been read.</summary>
    public PageText? PageText
    {
        get => _pageText;
        set
        {
            _pageText = value;
            ClearTextSelection();
            Redraw();
        }
    }

    /// <summary>Shows text found by Search as selected, as if dragged over with the Text-select tool (so Ctrl+C copies it there).</summary>
    public void ShowFoundText(PageText text, int start, int end)
    {
        _pageText = text;
        _textSelection = (start, end);
        Redraw();
    }

    /// <summary>The selected page text, or null if none is selected.</summary>
    public string? SelectedText =>
        _pageText != null && _textSelection is (int start, int end) ? _pageText.TextOf(start, end) : null;

    /// <summary>Finishes any text being typed, so it is part of the markups (for example before saving).</summary>
    public void FinishTextEditing() => CommitTextEditor();

    // Each style applies on its own, so changing the line weight never recolours a markup in a colour the picker doesn't list.

    /// <summary>Sets the colour for new markups, and for the selected ones.</summary>
    public void ApplyColor(string color)
    {
        CurrentColor = color;
        ChangeSelected(markup => markup is not CadHatchMarkup && markup.Color != color && Do(() => markup.Color = color)); // a hatch is in the fill colour
    }

    /// <summary>Sets the font for new text and measurements, and for the selected ones. The default font is stored as null.</summary>
    public void ApplyFont(string font)
    {
        string? stored = font == TextLayout.ScreenFontFamily ? null : font;
        CurrentFont = stored;
        ChangeSelected(markup => TakesFont(markup) && markup.Font != stored && Do(() => markup.Font = stored));
    }

    /// <summary>Sets the fill for new rectangles, masks and hatches, and for the selected closed shapes and hatches.</summary>
    public void ApplyFill(string? fill)
    {
        CurrentFill = fill;
        ChangeSelected(markup => markup switch
        {
            CadHatchMarkup hatch => fill != null && hatch.Color != fill && Do(() => hatch.Color = fill), // "No fill" leaves a hatch as it is
            IFillable { CanFill: true } shape => shape.FillColor != fill && Do(() =>
            {
                if (shape.FillColor == null) (shape.FillPattern, shape.FillScale) = (CurrentHatchPattern, CurrentHatchScale); // filling an empty shape takes the fill type picked too
                shape.FillColor = fill;
            }),
            _ => false,
        });
    }

    /// <summary>Sets how solid new fills and hatches are (0 to 1), and the selected ones'. Masks stay solid.</summary>
    public void ApplyFillOpacity(double opacity)
    {
        CurrentFillOpacity = opacity;
        ChangeSelected(markup => markup switch
        {
            CadHatchMarkup hatch => hatch.FillOpacity != opacity && Do(() => hatch.FillOpacity = opacity),
            IFillable { FillColor: not null } shape when !Redaction.IsMask(markup) => shape.FillOpacity != opacity && Do(() => shape.FillOpacity = opacity),
            _ => false,
        });
    }

    /// <summary>Sets how the lines of new text line up, and of the selected text.</summary>
    public void ApplyTextAlign(TextAlign align)
    {
        CurrentTextAlign = align;
        ChangeSelected(markup => markup switch
        {
            TextMarkup text => text.Align != align && Do(() => text.Align = align),
            CloudMarkup { TextPosition: not null } callout => callout.Align != align && Do(() => callout.Align = align),
            _ => false,
        });
    }

    /// <summary>Sets where new text sits up and down in its box, and changes the selected text and callouts.</summary>
    public void ApplyTextVerticalAlign(TextVerticalAlign align)
    {
        CurrentTextVerticalAlign = align;
        ChangeSelected(markup => markup switch
        {
            TextMarkup text => text.VerticalAlign != align && Do(() => text.VerticalAlign = align),
            CloudMarkup { TextPosition: not null } callout => callout.VerticalAlign != align && Do(() => callout.VerticalAlign = align),
            _ => false,
        });
    }

    /// <summary>
    /// Moves the selected markups one step up or down the stack, past the next markup, or right to the front or back.
    /// They keep their band (<see cref="Markup.StackingBand"/>): a cloud never goes under a placed sheet. One undo step.
    /// </summary>
    public void Restack(Stacking move)
    {
        if (_selection.Count == 0) return;
        var picked = _selection.ToHashSet();
        var order = _markups.OrderBy(Markup.StackingBand).ToList(); // as drawn
        switch (move)
        {
            case Stacking.ToFront or Stacking.ToBack:
                var moved = order.Where(picked.Contains).ToList();
                order.RemoveAll(picked.Contains);
                order.InsertRange(move == Stacking.ToFront ? order.Count : 0, moved);
                break;
            case Stacking.Up: // from the top down, so a run of selected markups moves up together
                for (int i = order.Count - 2; i >= 0; i--)
                    if (picked.Contains(order[i]) && !picked.Contains(order[i + 1])) (order[i], order[i + 1]) = (order[i + 1], order[i]);
                break;
            case Stacking.Down:
                for (int i = 1; i < order.Count; i++)
                    if (picked.Contains(order[i]) && !picked.Contains(order[i - 1])) (order[i], order[i - 1]) = (order[i - 1], order[i]);
                break;
        }
        order = order.OrderBy(Markup.StackingBand).ToList();
        if (order.SequenceEqual(_markups)) return;
        _markups.Clear(); // the same list: the document holds it
        _markups.AddRange(order);
        MarkupsChanged?.Invoke();
        Redraw();
    }

    /// <summary>Lines the selected markups up on each other, or spreads them with equal gaps, as one undo step.</summary>
    public void Align(Alignment how)
    {
        if (_page == null) return;
        var markups = _selection.ToList();
        var steps = MarkupTransform.AlignSteps(markups.Select(markup => MarkupTransform.Extent(markup, _page)).ToList(), how);
        bool moved = false;
        for (int i = 0; i < markups.Count; i++)
        {
            var (x, y) = steps[i];
            if (Math.Abs(x) < 1e-9 && Math.Abs(y) < 1e-9) continue;
            MoveLabel(markups[i], MarkupTransform.Translation(_page, new(0, 0), new(x, y)));
            moved = true;
        }
        if (!moved) return;
        MarkupsChanged?.Invoke();
        Redraw();
    }

    /// <summary>
    /// Moves a markup. Text with a leader moves its box and break point, so the leader's end stays on what it points at;
    /// a straight leader stays straight.
    /// </summary>
    static void MoveLabel(Markup markup, Func<PdfPoint, PdfPoint> map)
    {
        if (markup is TextMarkup { Leaders.Count: > 0 } text)
            (text.TextPosition, text.Leaders) = (map(text.TextPosition), KneesMoved(text.Leaders, map));
        else markup.Map(map);
    }

    /// <summary>Moves a callout's text and its leaders' break points, leaving the area and the leaders' ends where they are.</summary>
    static void MoveTag(CloudMarkup cloud, Func<PdfPoint, PdfPoint> map) =>
        (cloud.TextPosition, cloud.Knee, cloud.Leaders) = (cloud.TextPosition is { } at ? map(at) : null, cloud.Knee is { } knee ? map(knee) : null, KneesMoved(cloud.Leaders, map));

    static List<TextLeader> KneesMoved(List<TextLeader> leaders, Func<PdfPoint, PdfPoint> map) =>
        [.. leaders.Select(leader => leader with { Knee = leader.Knee is { } knee ? map(knee) : null })];

    /// <summary>
    /// Gives the selected text boxes the widest one's width, keeping their left edges, so with their left edges in line the
    /// leaders from their right sides start in line too.
    /// </summary>
    public void AlignTextWidths()
    {
        var boxes = _selection.Select(markup => (Markup: markup, Box: LabelBox(markup))).Where(label => label.Box != null).ToList();
        if (boxes.Count < 2) return;
        double width = boxes.Max(label => label.Box!.Value.Width);
        ChangeSelected(markup => LabelBox(markup) is { } box && Math.Abs(box.Width - width) > 1e-6 && Do(() => KeepKneeSquared(markup, () =>
        {
            if (markup is TextMarkup text) (text.BoxWidth, text.BoxHeight) = (width, box.Height); // the PDF keeps a box's width only with its height
            else ((CloudMarkup)markup).TagWidth = width;
        })));
    }

    /// <summary>
    /// Gives a text or callout another straight leader from one of its box points, a little way out from the box, with its
    /// grips showing so its end can be dragged to what it points at.
    /// </summary>
    void AddLeader(Markup labelled, int boxPoint)
    {
        var box = LabelBox(labelled)!.Value;
        double turn = LabelGeometry.Rotation(labelled);
        var (from, centre) = (LabelGeometry.BoxPoints(box, turn)[boxPoint], LabelGeometry.Centre(box, turn));
        double outX = Math.Sign(Math.Round(from.X - centre.X, 6)), outY = Math.Sign(Math.Round(from.Y - centre.Y, 6));
        double reach = 40 / _screenUnitsPerPoint / Math.Max(1, Math.Sqrt(outX * outX + outY * outY));
        StartLeader(labelled, boxPoint, _page!.ToPdf(new ViewPoint(from.X + outX * reach, from.Y + outY * reach)));
        MarkupsChanged?.Invoke();
        Redraw();
    }

    /// <summary>The line end a new leader takes: the one picked, or an arrow if that is none, as a leader points at something.</summary>
    LineEnding LeaderEnding => CurrentEnding == LineEnding.None ? LineEnding.Arrow : CurrentEnding;

    /// <summary>Adds a straight leader from a box point to <paramref name="tip"/> and edits it. Text's first one takes the line end picked.</summary>
    void StartLeader(Markup labelled, int boxPoint, PdfPoint tip)
    {
        var leadered = (ILeadered)labelled;
        if (labelled is TextMarkup { Leaders.Count: 0 } text)
        {
            text.Ending = LeaderEnding;
            if (!text.HasBorder) text.LineWidth = LabelGeometry.LeaderWidth; // a box's border keeps its weight, and the leader shares it
        }
        leadered.Leaders = [.. leadered.Leaders, new TextLeader(tip, null, boxPoint)];
        (_leaderEditing, _leaderIndex) = (labelled, FirstOwnLeader(labelled) + leadered.Leaders.Count - 1);
    }

    /// <summary>Where a markup's own <see cref="ILeadered.Leaders"/> start in <see cref="LeadersOf"/>: a callout's first leader, to its area, is not one of them.</summary>
    static int FirstOwnLeader(Markup markup) => markup is CloudMarkup ? 1 : 0;

    /// <summary>Whether the leader being edited is a callout's leader to its area.</summary>
    bool EditingAreaLeader(Markup markup) => markup is CloudMarkup && _leaderEditing == markup && _leaderIndex == 0;

    /// <summary>The leader of a text or callout being edited (its leader clicked), or null; also null for a callout's leader to its area.</summary>
    TextLeader? EditedLeader(Markup markup) =>
        _leaderEditing == markup && markup is ILeadered labelled && _leaderIndex - FirstOwnLeader(markup) is var index && index >= 0 && index < labelled.Leaders.Count
            ? labelled.Leaders[index] : null;

    /// <summary>The leader being edited as drawn, a callout's leader to its area too; null if none.</summary>
    ViewPoint[]? EditedLeaderLine(Markup markup) => _leaderEditing == markup && LeadersOf(markup) is var all && _leaderIndex < all.Count ? all[_leaderIndex] : null;

    /// <summary>Changes the leader being edited.</summary>
    void ChangeEditedLeader(Markup markup, Func<TextLeader, TextLeader> change)
    {
        var labelled = (ILeadered)markup;
        int edited = _leaderIndex - FirstOwnLeader(markup);
        labelled.Leaders = [.. labelled.Leaders.Select((leader, index) => index == edited ? change(leader) : leader)];
    }

    /// <summary>Takes the leaders off the selected text, leaving their text boxes; a callout keeps its leader to its area.</summary>
    public void RemoveLeaders() =>
        ChangeSelected(markup => markup is ILeadered { Leaders.Count: > 0 } labelled && Do(() => labelled.Leaders = []));

    /// <summary>Takes one leader (as <see cref="LeadersOf"/> counts them) off a text or callout.</summary>
    void RemoveLeader(Markup markup, int index)
    {
        var labelled = (ILeadered)markup;
        int own = index - FirstOwnLeader(markup);
        labelled.Leaders = [.. labelled.Leaders.Where((_, i) => i != own)];
        _leaderEditing = null;
        MarkupsChanged?.Invoke();
        Redraw();
    }

    /// <summary>Sets the line weight for new markups, and for the selected ones.</summary>
    public void ApplyLineWidth(double lineWidth)
    {
        CurrentLineWidth = lineWidth;
        ChangeSelected(markup => markup.LineWidth != lineWidth && Do(() => markup.LineWidth = lineWidth));
    }

    /// <summary>Sets the font size for new text and callouts, and for the selected ones.</summary>
    public void ApplyFontSize(double fontSize)
    {
        CurrentFontSize = fontSize;
        ChangeSelected(markup => markup switch
        {
            TextMarkup text => text.FontSize != fontSize && Do(() => KeepKneeSquared(text, () => text.FontSize = fontSize)),
            CloudMarkup { TextPosition: not null } cloud => cloud.FontSize != fontSize && Do(() => KeepKneeSquared(cloud, () => cloud.FontSize = fontSize)),
            _ => false,
        });
    }

    /// <summary>Sets how new lines start, and changes the selected ones.</summary>
    public void ApplyStartEnding(LineEnding ending)
    {
        CurrentStartEnding = ending;
        ChangeSelected(markup => markup is LineMarkup line && line.StartEnding != ending && Do(() => line.StartEnding = ending));
    }

    /// <summary>Sets how new leaders and lines end (a line at its second click), and changes the selected ones.</summary>
    public void ApplyEnding(LineEnding ending)
    {
        CurrentEnding = ending;
        ChangeSelected(markup => markup switch
        {
            TextMarkup { Leaders.Count: > 0 } text => text.Ending != ending && Do(() => text.Ending = ending),
            LineMarkup line => line.Ending != ending && Do(() => line.Ending = ending),
            CloudMarkup { TextPosition: not null } cloud => cloud.Ending != ending && Do(() => cloud.Ending = ending),
            CadDimensionMarkup dimension => dimension.Ending != ending && Do(() => dimension.Ending = ending),
            _ => false,
        });
    }

    public HatchPattern CurrentHatchPattern { get; set; }

    /// <summary>How far apart the lines of new hatches are, as a multiple of the pattern's own spacing.</summary>
    public double CurrentHatchScale { get; set; } = 1;

    /// <summary>Sets the scale of new hatches' and fills' patterns, and of the selected hatches and closed shapes.</summary>
    public void ApplyHatchScale(double scale)
    {
        CurrentHatchScale = scale;
        double spacing = CadHatchMarkup.DefaultSpacing * scale;
        ChangeSelected(markup => markup switch
        {
            CadHatchMarkup hatch => Math.Abs(hatch.Spacing - spacing) > 1e-9 && Do(() => hatch.Spacing = spacing),
            IFillable { CanFill: true } shape => Math.Abs(shape.FillScale - scale) > 1e-9 && Do(() => shape.FillScale = scale),
            _ => false,
        });
    }

    /// <summary>Sets the pattern of new hatches and filled rectangles, and of the selected hatches and closed shapes.</summary>
    public void ApplyHatchPattern(HatchPattern pattern)
    {
        CurrentHatchPattern = pattern;
        ChangeSelected(markup => markup switch
        {
            CadHatchMarkup hatch => hatch.Pattern != pattern && Do(() => hatch.Pattern = pattern),
            IFillable { CanFill: true } shape => shape.FillPattern != pattern && Do(() => shape.FillPattern = pattern),
            _ => false,
        });
    }

    /// <summary>Sets the shape of new areas. An area half drawn in the old shape starts again.</summary>
    public void ApplyShape(AreaShape shape, bool round = false)
    {
        CurrentShape = shape;
        CurrentShapeRound = round;
        _firstPoint = null;
        _cloudVertices.Clear();
        Redraw();
    }

    /// <summary>Sets the outline of new areas and lines, and of the selected ones. Lines take only solid, dashed and dash-dot.</summary>
    public void ApplyLineStyle(AreaLineStyle style)
    {
        CurrentLineStyle = style;
        bool forLines = IsLineStyle(style);
        if (_selection.Count > 0) ChangeSelected(markup => markup switch
        {
            CloudMarkup area => area.Style != style && Do(() => area.Style = style),
            TextMarkup text => text.SetOutline(style), // its border: none until one is picked
            LineMarkup line when forLines => line.Style != style && Do(() => line.Style = style),
            CadLineMarkup line when forLines => line.Style != style && Do(() => line.Style = style),
            _ => false,
        });
        else if (_areaAwaitingTag is { } pending) pending.Style = style;
        Redraw();
    }

    static bool IsLineStyle(AreaLineStyle style) => style is AreaLineStyle.Solid or AreaLineStyle.Dashed or AreaLineStyle.DashDot;

    /// <summary>The page's scale for sizing new lines' dashes; null on a page without one (1:1), for dashes as on paper.</summary>
    double? DashScale => MmPerPoint == DrawingScale.PaperMmPerPoint ? null : MmPerPoint;

    /// <summary>
    /// Brings this page to its current scale, in one undo step: every dashed line's dashes sized for it, and every dimension
    /// showing its length at it. False if nothing changed.
    /// </summary>
    public bool RefreshToScale()
    {
        var scale = DashScale;
        bool changed = false;
        foreach (var markup in _markups)
            changed |= markup switch
            {
                // Solid lines would change nothing that shows, only their modified time.
                LineMarkup { Style: not AreaLineStyle.Solid } line => line.DashMmPerPoint != scale && Do(() => line.DashMmPerPoint = scale),
                CadLineMarkup { Style: not AreaLineStyle.Solid } line => line.DashMmPerPoint != scale && Do(() => line.DashMmPerPoint = scale),
                CadDimensionMarkup dimension => Math.Abs(dimension.MmPerPoint / MmPerPoint - 1) > 1e-4 && Do(() => dimension.MmPerPoint = MmPerPoint), // saved scales come back rounded
                _ => false,
            };
        if (!changed) return false;
        MarkupsChanged?.Invoke();
        Redraw();
        return true;
    }

    /// <summary>Markups whose text F2 or a double-click edits; a dimension's is its length.</summary>
    static bool HasText(Markup? markup) => markup is TextMarkup or CadDimensionMarkup or CloudMarkup { TextPosition: not null };

    /// <summary>Runs <paramref name="change"/> on each selected markup; it returns whether it changed that one. All of them are one undo step.</summary>
    void ChangeSelected(Func<Markup, bool> change)
    {
        bool changed = false;
        foreach (var markup in _selection) changed |= change(markup);
        if (!changed) return;
        MarkupsChanged?.Invoke();
        Redraw();
    }

    static bool Do(Action action)
    {
        action();
        return true;
    }

    /// <summary>Handles Escape, Delete and F2, and Ctrl+A and Ctrl+C for page text. Returns true if the key was used.</summary>
    public bool HandleKey(Key key)
    {
        if (key == Key.Escape && _matchSource != null)
        {
            EndMatchProperties();
            return true;
        }
        if (_lengthPicks != null)
        {
            if (key == Key.Escape) EndLengthPick(null);
            return key == Key.Escape; // other keys: as usual
        }
        if (Tool == MarkupTool.SelectText && Keyboard.Modifiers == ModifierKeys.Control && _pageText is { IsEmpty: false } text)
        {
            if (key == Key.A)
            {
                _textSelection = (0, text.Characters.Count - 1);
                Redraw();
                return true;
            }
            if (key == Key.C && SelectedText is { Length: > 0 })
            {
                CopySelectedText();
                return true;
            }
        }
        if (key == Key.F2 && HasText(SelectedMarkup))
        {
            EditText(SelectedMarkup!);
            return true;
        }
        if (key == Key.Enter && _measurePoints.Count >= 2)
        {
            FinishMeasure(closed: false);
            Redraw();
            return true;
        }
        if (key == Key.Enter && _filletSecond != null)
        {
            ApplyFillet();
            return true;
        }
        if (key == Key.Enter && _cadPoints.Count > 0)
        {
            FinishCadLine(closed: Chains); // Enter closes a polyline
            return true;
        }
        if (key == Key.Space && Chains && _cadPoints.Count > 0)
        {
            FinishCadLine(closed: true);
            return true;
        }
        if (key == Key.Escape && EscapeEndsPolyline)
        {
            FinishCadLine(); // at the last point clicked, open and unfilled
            return true;
        }
        if (key == Key.Escape && IsDrawing)
        {
            CancelDrawing();
            Redraw();
            return true;
        }
        if (key == Key.Escape && _selection.Count > 0)
        {
            Select([]);
            return true;
        }
        if (key == Key.Delete && _selection.Count > 0)
        {
            _markups.RemoveAll(_selection.Contains);
            Select([]);
            MarkupsChanged?.Invoke();
            Redraw();
            return true;
        }
        return false;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_page == null) return;
        e.Handled = true;
        if (_textEditor != null)
        {
            CommitTextEditor(); // first click outside the editor only finishes the text
            return;
        }

        var clickPosition = ToViewPoint(e.GetPosition(this));
        if (_matchSource is { } matchSource)
        {
            if (TagNear(e.OriginalSource, clickPosition) is not Markup target) EndMatchProperties();
            else if (StyleMatch.Apply(matchSource, target))
            {
                MarkupsChanged?.Invoke();
                Redraw();
            }
            return;
        }
        if (_lengthPicks is { } lengthPicks)
        {
            lengthPicks.Add(Snapped(clickPosition, lengthPicks.Count > 0 ? lengthPicks[0] : null));
            if (lengthPicks.Count == 2) EndLengthPick(CloudGeometry.Distance(lengthPicks[0], lengthPicks[1]) * MmPerPoint);
            else RedrawOverlay();
            return;
        }
        var snapped = UsesSnapping ? Snapped(clickPosition, LastDrawnPoint) : clickPosition;
        if (_cadPoints.Count > 0 && (_typedFirstMm ?? _typedSecondMm) != null)
        {
            // The typed size, in the direction of the click.
            if (Tool is MarkupTool.CadLine or MarkupTool.CadPolyline) snapped = NextCadLinePoint(_cadPoints[^1], snapped, _typedFirstMm);
            else if (Tool == MarkupTool.CadRectangle) snapped = OppositeCorner(_cadPoints[0], snapped);
            (_typedFirstMm, _typedSecondMm) = (null, null);
        }
        if (_picks is { } picks)
        {
            picks.Add(snapped);
            if (picks.Count == _pickCount)
            {
                var onPicked = _onPicked;
                _onPicked = null;
                Redraw(); // what was picked stays on the sheet while the window asks about it
                onPicked?.Invoke(picks);
                if (_picks == picks) CancelPicking(); // unless the window went on to pick more
                Redraw();
                return;
            }
            if (_transform != null) TransformPrompt?.Invoke(Prompt());
            Redraw();
            return;
        }
        switch (Tool)
        {
            case MarkupTool.Select:
                SelectOrEdit(TagNear(e.OriginalSource, clickPosition), clickPosition, e.ClickCount);
                break;

            case MarkupTool.CadLine when _cadPoints.Count > 0 && !CadChain: // two points make the line; a polyline takes more
                if (CloudGeometry.Distance(_cadPoints[0], snapped) >= 0.5) AddMarkup(new CadLineMarkup { Points = [_page.ToPdf(_cadPoints[0]), _page.ToPdf(snapped)] });
                _cadPoints.Clear();
                break;

            case MarkupTool.CadRectangle when _cadPoints.Count > 0:
                AddCadRectangle(_cadPoints[0], snapped);
                _cadPoints.Clear();
                break;

            case MarkupTool.CadLine or MarkupTool.CadPolyline when Chains && e.ClickCount == 2:
                FinishCadLine(); // the first click of the double-click already added the last point
                break;

            case MarkupTool.CadLine or MarkupTool.CadPolyline when Chains && _cadPoints.Count >= 3 && CloudGeometry.Distance(snapped, _cadPoints[0]) <= SnapRadius:
                FinishCadLine(closed: true); // back on the first point: closed
                break;

            case MarkupTool.CadCircle when _cadPoints.Count > 0:
                AddCadCircle(CloudGeometry.Distance(_cadPoints[0], snapped)); // the second click sets the radius
                break;

            case MarkupTool.CadDimension when _cadPoints.Count == 2:
                AddMarkup(NewDimension(_cadPoints[0], _cadPoints[1], snapped));
                MeasureReadout?.Invoke("Dimension added. Double-click it with the Select tool to type a new length: the shape it ends on changes with it");
                _cadPoints.Clear();
                break;

            case MarkupTool.CadDimension when _cadPoints.Count == 1 && CloudGeometry.Distance(_cadPoints[0], snapped) < 0.5:
                break; // the same point twice measures nothing

            case MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle or MarkupTool.CadCircle or MarkupTool.CadDimension:
                _cadPoints.Add(snapped);
                break;

            case MarkupTool.CadOffset when _offsetSource is { } source:
                _offsetSource = null;
                if (CadGeometry.Offset(source, OffsetDistanceMm / MmPerPoint, _page.ToPdf(clickPosition)) is { } copy) AddCad(copy);
                MeasureReadout?.Invoke("Offset: click the line or circle to copy");
                break;

            case MarkupTool.CadOffset:
                _offsetSource = CadEdgeAt(clickPosition) ?? PdfLineAt(clickPosition);
                MeasureReadout?.Invoke(_offsetSource == null ? "Offset: click a line or circle" : "Offset: click the side to copy it to");
                break;

            case MarkupTool.CadTrim when CadEdgeAt(clickPosition) == null: // empty space: a window, trimming (or extending) every line its edge crosses
                _windowStart = clickPosition;
                _windowToggles = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                CaptureMouse();
                break;

            case MarkupTool.CadTrim when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                Extend(clickPosition);
                break;

            case MarkupTool.CadTrim:
                Trim(clickPosition);
                break;

            case MarkupTool.CadFillet:
                PickFilletLine(clickPosition);
                break;

            case MarkupTool.CadHatch:
                if (CadGeometry.RegionAround(CadEdges, _page.ToPdf(clickPosition)) is { } boundary) AddMarkup(new CadHatchMarkup { Boundary = boundary, Pattern = CurrentHatchPattern, Spacing = CadHatchMarkup.DefaultSpacing * CurrentHatchScale });
                else MeasureReadout?.Invoke("Hatch: no closed region here. Close it off with CAD lines first");
                break;

            case MarkupTool.Text:
                _firstPoint = clickPosition; // a click places the text, a drag draws a box for it to wrap in: decided on release
                CaptureMouse();
                break;

            case MarkupTool.Line or MarkupTool.Rectangle or MarkupTool.Mask or MarkupTool.Tag when _firstPoint == null:
                _firstPoint = snapped;
                break;

            case MarkupTool.Line or MarkupTool.Rectangle or MarkupTool.Mask:
                var (first, second) = (_page.ToPdf(_firstPoint!.Value), _page.ToPdf(snapped));
                _firstPoint = null;
                if (CloudGeometry.Distance(_page.ToView(first), snapped) < 0.5) break; // a click on the same spot draws nothing
                AddMarkup(Tool == MarkupTool.Line
                    ? new LineMarkup { Start = first, End = second, StartEnding = CurrentStartEnding, Ending = CurrentEnding }
                    : new RectangleMarkup
                    {
                        Corner1 = first, Corner2 = second, FillColor = CurrentFill, HasOutline = Tool == MarkupTool.Rectangle,
                        FillPattern = Tool == MarkupTool.Mask ? HatchPattern.Solid : CurrentHatchPattern, // a hatched mask hides nothing
                    });
                break;

            case MarkupTool.Tag:
                var tag = new TextMarkup
                {
                    TextPosition = _page.ToPdf(clickPosition), FontSize = CurrentFontSize,
                    Ending = LeaderEnding, Color = CurrentColor, LineWidth = LabelGeometry.LeaderWidth, Font = CurrentFont,
                };
                var tagTip = _firstPoint!.Value;
                // From the box's point nearest what it points at.
                void AimTag() => tag.Leaders = [new TextLeader(_page.ToPdf(tagTip), null, LabelGeometry.NearestBoxPoint(LabelGeometry.Frame(tag, _page), tagTip))];
                AimTag();
                _firstPoint = null;
                OpenTextEditor(clickPosition, tag.FontSize, tag.Color, tag.Font, "", text =>
                {
                    if (text.Length == 0) return; // a leader without text: nothing to keep
                    tag.Text = text;
                    AimTag();
                    AddMarkup(tag);
                }, preview: tag);
                break;

            case var _ when _areaAwaitingTag is { } area:
                _areaAwaitingTag = null;
                area.TextPosition = _page.ToPdf(clickPosition);
                area.FontSize = CurrentFontSize;
                area.Ending = LeaderEnding;
                area.Font = CurrentFont;
                area.Align = CurrentTextAlign;
                area.VerticalAlign = CurrentTextVerticalAlign;
                OpenTextEditor(clickPosition, area.FontSize, CurrentColor, area.Font, "", text =>
                {
                    if (text.Length == 0 && area.Style == AreaLineStyle.None) return; // nothing would show
                    if (text.Length == 0) area.TextPosition = null; // no text: keep the area without a tag
                    area.Text = text;
                    AddMarkup(area);
                }, preview: area);
                break;

            case var _ when IsAreaTool && CurrentShape != AreaShape.Polygon && _firstPoint is { } corner:
                _firstPoint = null;
                // Two clicks on one spot: a point for the callout to point at, but nothing to cloud.
                if (Tool != MarkupTool.Cloud || CloudGeometry.Distance(corner, snapped) >= 0.5) FinishArea(AreaCorners(corner, snapped));
                break;

            case var _ when IsAreaTool && CurrentShape != AreaShape.Polygon:
                _firstPoint = snapped;
                break;

            case var _ when IsAreaTool && e.ClickCount == 2:
                if (_cloudVertices.Count >= 3) FinishArea([.. _cloudVertices]); // the first click of the double-click already added the last vertex
                _cloudVertices.Clear();
                break;

            case var _ when IsAreaTool:
                _cloudVertices.Add(snapped);
                break;

            case MarkupTool.Highlight or MarkupTool.Pen:
                _freehandStroke = [clickPosition];
                CaptureMouse();
                break;

            case MarkupTool.SelectText:
                StartTextSelection(clickPosition, e.ClickCount);
                break;

            case MarkupTool.Measure when e.ClickCount == 2:
                FinishMeasure(closed: false); // the first click of the double-click already added the last point
                break;

            case MarkupTool.Measure when _measurePoints.Count >= 3 && CloudGeometry.Distance(snapped, _measurePoints[0]) <= SnapRadius:
                FinishMeasure(closed: true); // back on the first point: an area
                break;

            case MarkupTool.Measure:
                _measurePoints.Add(snapped);
                break;
        }
        Redraw();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_page == null) return;
        var rawPosition = ToViewPoint(e.GetPosition(this));
        // Redrawing the shapes under the cursor makes WPF raise a move without moving: without this, that loops and the clicks lag.
        if (rawPosition == _rawMousePosition) return;
        _rawMousePosition = rawPosition;
        _mousePosition = rawPosition;
        ShowSelectionCursor();
        var previousMarker = _snapMarker;
        if (_lengthPicks is { } lengthPicks)
        {
            _mousePosition = Snapped(_mousePosition, lengthPicks.Count > 0 ? lengthPicks[0] : null);
            RedrawOverlay(); // the command under it waits: nothing else follows the mouse
            return;
        }
        if (UsesSnapping && _dragPreviousPosition == null) _mousePosition = Snapped(_mousePosition, LastDrawnPoint);
        else _snapMarker = null;
        bool markerMoved = _snapMarker != previousMarker;
        if (Tool == MarkupTool.CadTrim) ShowTrimPreview();
        if (Tool == MarkupTool.CadFillet && _filletSecond == null) ShowCornerPreview();
        if (Tool == MarkupTool.Measure && _measurePoints.Count > 0) ShowMeasureReadout();
        if (_cadPoints.Count > 0)
        {
            var (from, to) = (_cadPoints[^1], _mousePosition);
            CadSizeChanged?.Invoke(
                (Tool == MarkupTool.CadRectangle ? Math.Abs(to.X - from.X) : CloudGeometry.Distance(from, to)) * MmPerPoint,
                Tool == MarkupTool.CadRectangle ? Math.Abs(to.Y - from.Y) * MmPerPoint : 0);
        }

        if (_isSelectingText && _pageText != null && _textSelection is (int start, int end))
        {
            int under = _pageText.CharacterAt(_mousePosition); // nearest character, however far: dragging past a line end keeps selecting
            if (under >= 0 && under != end)
            {
                _textSelection = (start, under);
                RedrawOverlay();
            }
        }
        else if (_freehandStroke != null)
        {
            // Skip tiny moves: they add points without changing the shape.
            if (CloudGeometry.Distance(_freehandStroke[^1], _mousePosition) >= 1)
            {
                _freehandStroke.Add(_mousePosition);
                RedrawOverlay();
            }
        }
        // Capturing the mouse raises a move to the same spot: that's a click, not a drag.
        else if (_windowStart != null)
        {
            RedrawOverlay(); // the selection window follows the mouse
        }
        else if (_dragPreviousPosition != null && _selection.Count > 0)
        {
            double dx = _mousePosition.X - _dragStart.X, dy = _mousePosition.Y - _dragStart.Y;
            bool straight = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (straight) // straight across or up, whichever is further
            {
                if (Math.Abs(dx) >= Math.Abs(dy)) dy = 0;
                else dx = 0;
            }
            if (_draggedGrip is { } dragged) (dx, dy) = (straight || !SnapsWhenDragged(dragged) ? null : PointSnappedDrag(dx, dy)) ?? (dx, dy);
            else if (_selection.Any(markup => LabelBox(markup) == null)) (dx, dy) = (straight ? null : PointSnappedDrag(dx, dy)) ?? (dx, dy);
            else (dx, dy) = (straight ? null : CentreSnappedDrag(dx, dy)) ?? AlignedDrag(dx, dy, freeX: !straight || dx != 0, freeY: !straight || dy != 0);
            if ((dx, dy) != _dragOffset) // capturing the mouse raises a move to the same spot: that's no drag
            {
                if (_dragCopies && !_dragMovedMarkup)
                {
                    var copies = _selection.Select(markup => markup.CopyMapped(point => point)).ToList();
                    _markups.AddRange(copies);
                    Select(copies);
                }
                var from = _page.ToPdf(new ViewPoint(_dragStart.X + _dragOffset.X, _dragStart.Y + _dragOffset.Y));
                var to = _page.ToPdf(new ViewPoint(_dragStart.X + dx, _dragStart.Y + dy));
                if (_draggedGrip is { } grip) MoveGrip(grip, to.X - from.X, to.Y - from.Y);
                else foreach (var markup in _selection) // copies move whole; dragged text leaves its leader on what it points at
                    if (_dragCopies) markup.MoveBy(to.X - from.X, to.Y - from.Y);
                    else if (markup == _tagDragged) MoveTag(_tagDragged, point => new(point.X + to.X - from.X, point.Y + to.Y - from.Y));
                    else MoveLabel(markup, point => new(point.X + to.X - from.X, point.Y + to.Y - from.Y));
                _dragOffset = (dx, dy);
                _dragMovedMarkup = true;
                _deselectIfClicked = null;
                RedrawMarkups(_selection);
            }
        }
        else if (IsDrawing || markerMoved)
        {
            RedrawOverlay(); // rubber-band line follows the mouse
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (Tool == MarkupTool.Text && _firstPoint is { } textStart && _page != null)
        {
            _firstPoint = null;
            var box = ViewRect.Around([textStart, ToViewPoint(e.GetPosition(this))]);
            double? wrapWidth = box.Width * _screenUnitsPerPoint >= 8 ? box.Width : null; // dragged: a text box
            var topLeft = wrapWidth != null ? new ViewPoint(box.Left, box.Top) : textStart;
            var textPosition = _page.ToPdf(topLeft);
            double textFontSize = CurrentFontSize;
            ReleaseMouseCapture(); // before the editor takes the focus
            if (wrapWidth != null) _textFrame = box;
            // shortcut: the box wraps the text as line breaks, so lines wrapped before stay broken where they were when edited; store the text unwrapped to reflow it.
            var label = new TextMarkup
            {
                TextPosition = textPosition, FontSize = textFontSize, Color = CurrentColor, LineWidth = CurrentLineWidth, Font = CurrentFont, Align = CurrentTextAlign, VerticalAlign = CurrentTextVerticalAlign,
                BoxWidth = wrapWidth, BoxHeight = wrapWidth != null ? box.Height : null,
            };
            OpenTextEditor(topLeft, textFontSize, label.Color, label.Font, "", AddIfNotEmpty(text =>
            {
                label.Text = wrapWidth is { } width ? TextLayout.Wrap(text, textFontSize, width, label.Font) : text;
                return label;
            }), wrapWidth, preview: label);
            Redraw();
            return;
        }
        if (_freehandStroke is { } stroke && _page != null)
        {
            if (stroke.Count == 1) stroke.Add(stroke[0]); // a click without moving leaves a dot
            var points = stroke.Select(_page.ToPdf).ToList();
            AddMarkup(Tool == MarkupTool.Pen ? new PenMarkup { Points = points } : new HighlightMarkup { Points = points });
            _freehandStroke = null;
            Redraw();
        }
        if (_windowStart is { } windowStart)
        {
            _windowStart = null;
            var windowEnd = ToViewPoint(e.GetPosition(this));
            var window = ViewRect.Around([windowStart, windowEnd]);
            if (Math.Max(window.Width, window.Height) * _screenUnitsPerPoint < 3) { } // a click on empty space
            else if (Tool == MarkupTool.CadTrim) TrimInWindow(window, extend: _windowToggles || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            else SelectInWindow(window, _windowToggles, crossing: windowEnd.X < windowStart.X);
            Redraw();
        }
        if (_dragPreviousPosition != null) (_kneeGuides, _snapMarker) = ([], null); // a drag's snap shows only while it is dragged
        if (_dragMovedMarkup)
        {
            MarkupsChanged?.Invoke(); // once per drag, so a drag is one undo step
            Redraw(); // the dragged markups back in their drawing order
        }
        if (_deselectIfClicked is { } clickedOff) Select(_selection.Where(selected => selected != clickedOff));
        _deselectIfClicked = null;
        _dragMovedMarkup = false;
        _dragPreviousPosition = null;
        _draggedGrip = null;
        _turnStart = null;
        _isSelectingText = false;
        ReleaseMouseCapture();
    }

    /// <summary>
    /// Windows took the mouse mid-gesture (Alt+Tab, a pop-up): end the drag, stroke or window as a release would, or it
    /// carries on with no button held. A real release clears all this before letting go, so then nothing is left to do.
    /// </summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_dragPreviousPosition != null || _freehandStroke != null || _windowStart != null || _isSelectingText)
            OnMouseLeftButtonUp(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left));
    }

    // ---- Selecting and editing ----------------------------------------------------------------

    /// <summary>
    /// A click with the Select tool on a grip, a markup or empty space (<paramref name="clicked"/> null).
    /// Shift+click adds a markup to the selection or takes it out; a drag from empty space selects with a window.
    /// </summary>
    void SelectOrEdit(object? clicked, ViewPoint clickPosition, int clickCount)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control, shift = Keyboard.Modifiers == ModifierKeys.Shift;
        _tagDragged = null;
        if (clicked is Grip grip)
        {
            if (ctrl && grip.Markup is CloudMarkup { Shape: AreaShape.Polygon, Vertices.Count: > 3 } cloudToTrim && grip.Index < cloudToTrim.Vertices.Count)
            {
                cloudToTrim.Vertices.RemoveAt(grip.Index);
                MarkupsChanged?.Invoke();
            }
            else if (ctrl && LabelGrip(grip) == BreakGrip && Straighten(grip.Markup)) MarkupsChanged?.Invoke();
            else StartDrag(clickPosition, grip);
            return;
        }

        if (SelectedSheet is { } editing) // editing a placed sheet: a drag anywhere on it moves it; Accept (or Esc) ends the edit
        {
            var area = editing.Visible(_page!);
            if (clicked == editing || clickPosition.X >= area.Left && clickPosition.X <= area.Right && clickPosition.Y >= area.Top && clickPosition.Y <= area.Bottom)
                StartDrag(clickPosition, grip: null);
            return;
        }

        var markup = clicked as Markup;
        if (ctrl && markup is CloudMarkup { Shape: AreaShape.Polygon } cloud && markup == SelectedMarkup && !OnTag(cloud, clickPosition)) // on its tag: Ctrl drags a copy
        {
            var (edgeIndex, pointOnEdge) = CloudGeometry.NearestPointOnEdges(cloud.Vertices.Select(_page!.ToView).ToList(), clickPosition);
            cloud.Vertices.Insert(edgeIndex + 1, _page.ToPdf(pointOnEdge));
            StartDrag(clickPosition, new Grip(cloud, edgeIndex + 1));
            _dragMovedMarkup = true; // a new vertex is a change even if it isn't dragged
            return;
        }
        if (shift && markup != null)
        {
            // A click adds the markup to the selection or takes it out; a drag moves the selection straight across or up.
            if (_selection.Contains(markup)) _deselectIfClicked = markup;
            else Select(_markups.Where(m => m == markup || _selection.Contains(m)));
            StartDrag(clickPosition, grip: null);
            return;
        }
        if (clickCount == 2 && HasText(markup))
        {
            EditText(markup!);
            return;
        }
        if (markup == null)
        {
            if (!shift) Select([]);
            _windowStart = clickPosition;
            _windowToggles = shift;
            CaptureMouse();
            return;
        }
        if (!_selection.Contains(markup)) Select([markup]); // a click on one of several selected keeps them all, to drag together
        // Its box points show, and for text the clicked leader's grips.
        (_leaderEditing, _leaderIndex) = _selection.Count == 1 && LeaderAt(markup, clickPosition) is { } clickedLeader ? (markup, clickedLeader) : (null, 0);
        _tagDragged = markup is CloudMarkup tagged && OnTag(tagged, clickPosition) ? tagged : null;
        RedrawOverlay();
        StartDrag(clickPosition, grip: null, copies: Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); // Ctrl (+Shift): drag a copy
    }

    /// <summary>
    /// Selects the markups in the window: dragged right to left (<paramref name="crossing"/>), every one it touches, inside
    /// it or crossing its edge; dragged left to right, only those wholly inside it. With <paramref name="toggle"/> (Shift),
    /// those swap: selected ones drop out, the others are added, and the rest of the selection stays.
    /// </summary>
    void SelectInWindow(ViewRect window, bool toggle, bool crossing)
    {
        var area = new Rect(window.Left, window.Top, window.Width, window.Height);
        var touched = new HashSet<Markup>();
        VisualTreeHelper.HitTest(this, null, result =>
        {
            if (TagOf(result.VisualHit) is Markup markup) touched.Add(markup);
            return HitTestResultBehavior.Continue;
        }, new GeometryHitTestParameters(new RectangleGeometry(area)));
        if (!crossing) // every shape drawn for the markup within the window
            foreach (var shape in Children.OfType<FrameworkElement>())
                if (shape.Tag is Markup markup && !IsSelectionOutline(shape) && touched.Contains(markup) // not a selection outline, which sticks out
                    && !area.Contains(shape.TransformToAncestor(this).TransformBounds(VisualTreeHelper.GetDescendantBounds(shape))))
                    touched.Remove(markup);
        Select(_markups.Where(markup => toggle ? touched.Contains(markup) != _selection.Contains(markup) : touched.Contains(markup)));
    }

    /// <summary>A text's or callout's leaders as drawn; none for other markups.</summary>
    List<ViewPoint[]> LeadersOf(Markup markup) => markup switch
    {
        TextMarkup text => LabelGeometry.Leaders(text, _page!),
        CloudMarkup { TextPosition: not null } cloud => LabelGeometry.CloudLeaders(cloud, _page!, cloud.Outline(_page!)),
        _ => [],
    };

    /// <summary>A callout's leader to its area as drawn.</summary>
    ViewPoint[] LeaderOf(CloudMarkup cloud) => LeadersOf(cloud)[0];

    /// <summary>Whether a click is on a callout's text, give or take a couple of pixels.</summary>
    bool OnTag(CloudMarkup cloud, ViewPoint click)
    {
        if (cloud.TextPosition == null) return false;
        var tag = LabelGeometry.TagBox(cloud, _page!);
        var level = LabelGeometry.Turned(click, tag, -cloud.TagRotation); // the click as if the tag were level
        var box = tag.Inflate(2 / _screenUnitsPerPoint);
        return level.X >= box.Left && level.X <= box.Right && level.Y >= box.Top && level.Y <= box.Bottom;
    }

    /// <summary>Which of the markup's leaders a click is on, give or take a few pixels; null if none.</summary>
    int? LeaderAt(Markup markup, ViewPoint click)
    {
        double reach = 5 / _screenUnitsPerPoint + markup.LineWidth;
        var leaders = LeadersOf(markup);
        for (int i = 0; i < leaders.Count; i++)
            if (leaders[i].Zip(leaders[i].Skip(1)).Any(stretch => CloudGeometry.Distance(click, CloudGeometry.NearestPointOnEdges([stretch.First, stretch.Second], click).Point) <= reach))
                return i;
        return null;
    }

    /// <summary>Shift held while dragging keeps the move straight across or up; <paramref name="copies"/> drags copies instead.</summary>
    void StartDrag(ViewPoint position, Grip? grip, bool copies = false)
    {
        _dragPreviousPosition = position;
        _dragStart = position;
        _dragOffset = (0, 0);
        _dragCopies = copies && grip == null;
        _draggedGrip = grip;
        _dragFrom = grip != null ? GripPoints(grip.Markup).Where(found => found.Index == grip.Index).Select(found => found.Point).DefaultIfEmpty(position).First() : DragBasePoint(position);
        ShowHoveredSelection(null);
        _dragMovedMarkup = false;
        CaptureMouse();
    }

    void MoveGrip(Grip grip, double deltaX, double deltaY)
    {
        switch (grip.Markup)
        {
            case PlacedSheetMarkup sheet: // a corner grip scales it about the opposite corner, keeping its shape
            {
                var visible = sheet.Visible(_page!);
                var (topLeft, bottomRight) = (_page!.ToPdf(new ViewPoint(visible.Left, visible.Top)), _page.ToPdf(new ViewPoint(visible.Right, visible.Bottom)));
                var (moved, anchor) = grip.Index == 0 ? (topLeft, bottomRight) : (bottomRight, topLeft);
                double x = moved.X - anchor.X, y = moved.Y - anchor.Y;
                double scale = Math.Max(0.02, ((x + deltaX) * x + (y + deltaY) * y) / (x * x + y * y)); // along the diagonal; never flipped
                sheet.Map(point => new(anchor.X + (point.X - anchor.X) * scale, anchor.Y + (point.Y - anchor.Y) * scale));
                break;
            }
            case var labelled when LabelGrip(grip) == RotateGrip:
                TurnLabel(labelled);
                break;
            case var labelled when LabelGrip(grip) is BreakGrip or TipGrip:
                MoveLabelGrip(grip, labelled, deltaX, deltaY);
                break;
            case var labelled when LabelGrip(grip) >= 0: // another box point or size moves the leader's start: a break point squared off with it comes along
                KeepKneeSquared(labelled, () => MoveLabelGrip(grip, labelled, deltaX, deltaY));
                break;
            case CloudMarkup cloud:
                cloud.Vertices[grip.Index] = new(cloud.Vertices[grip.Index].X + deltaX, cloud.Vertices[grip.Index].Y + deltaY);
                break;
            case LineMarkup line when grip.Index == 0:
                line.Start = new(line.Start.X + deltaX, line.Start.Y + deltaY);
                break;
            case LineMarkup line:
                line.End = new(line.End.X + deltaX, line.End.Y + deltaY);
                break;
            case RectangleMarkup rectangle when grip.Index == 0:
                rectangle.Corner1 = new(rectangle.Corner1.X + deltaX, rectangle.Corner1.Y + deltaY);
                break;
            case RectangleMarkup rectangle:
                rectangle.Corner2 = new(rectangle.Corner2.X + deltaX, rectangle.Corner2.Y + deltaY);
                break;
            case MeasureMarkup measure:
                measure.Points[grip.Index] = new(measure.Points[grip.Index].X + deltaX, measure.Points[grip.Index].Y + deltaY);
                break;
            case CadLineMarkup line:
                line.Points[grip.Index] = new(line.Points[grip.Index].X + deltaX, line.Points[grip.Index].Y + deltaY);
                break;
            case CadCircleMarkup circle when grip.Index == 0:
                circle.Center = new(circle.Center.X + deltaX, circle.Center.Y + deltaY);
                break;
            case CadCircleMarkup circle: // the grip on its edge sets the radius
                circle.Radius = CadGeometry.Distance(circle.Center, new(circle.Center.X + circle.Radius + deltaX, circle.Center.Y + deltaY));
                break;
            case CadDimensionMarkup dimension when grip.Index == 0:
                dimension.Start = new(dimension.Start.X + deltaX, dimension.Start.Y + deltaY);
                break;
            case CadDimensionMarkup dimension when grip.Index == 1:
                dimension.End = new(dimension.End.X + deltaX, dimension.End.Y + deltaY);
                break;
            case CadDimensionMarkup dimension: // the grip on the dimension line: the line goes through it
                var middle = dimension.LineMiddle();
                dimension.Offset = dimension.OffsetTo(new(middle.X + deltaX, middle.Y + deltaY));
                break;
        }
    }

    // A text's grips past its eight box points (0-7, clockwise from the top left): its leader's break point and tip, its box's resize grip and its rotate grip.
    const int BreakGrip = 8, TipGrip = 9, ResizeGrip = 10, RotateGrip = 11;

    /// <summary>
    /// The rotate grip dragged: the text's or callout's box turns about its middle to follow the mouse, its leaders' ends
    /// staying where they point. Shift turns it in steps of 15°; Ctrl, at the start of the drag, turns a copy.
    /// </summary>
    void TurnLabel(Markup labelled)
    {
        var box = LabelBox(labelled)!.Value;
        if (_turnStart is not var (centre, from)) // the drag's first move
        {
            from = LabelGeometry.Rotation(labelled);
            centre = LabelGeometry.Centre(box, from);
            _turnStart = (centre, from);
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                labelled = labelled.CopyMapped(point => point);
                _markups.Add(labelled);
                Select([labelled]);
                _draggedGrip = _draggedGrip! with { Markup = labelled };
            }
        }
        double turn = from + MarkupTransform.TurnDegrees(centre, _dragStart, _mousePosition);
        turn = MarkupTransform.Rounded(turn, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 15 : 0.01);
        var middle = LabelGeometry.Centre(box, turn); // where the middle would go, turned about the box's corner: the corner moves to keep it put
        var topLeft = _page!.ToPdf(new ViewPoint(box.Left + centre.X - middle.X, box.Top + centre.Y - middle.Y));
        switch (labelled)
        {
            case TextMarkup text:
                (text.Rotation, text.TextPosition) = (turn, topLeft);
                break;
            case CloudMarkup cloud:
                (cloud.TagRotation, cloud.TextPosition) = (turn, topLeft);
                break;
        }
    }

    /// <summary>
    /// Where a dragged break point lands: under the mouse, or, near level with or plumb over the leader's start or tip, squared
    /// off with it (shown by dashed guides and an X). Ctrl, or Snap off, leaves it under the mouse.
    /// </summary>
    PdfPoint DraggedKnee(ViewPoint[] leader)
    {
        var (start, tip) = (leader[0], leader[^1]);
        var knee = SnapEnabled && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? LabelGeometry.SquaredKnee(_mousePosition, start, tip, SnapRadius) : _mousePosition;
        _kneeGuides = [.. new[] { start, tip }.Where(end => end.X == knee.X || end.Y == knee.Y).Select(end => (end, knee))];
        _snapMarker = _kneeGuides.Length > 0 ? new SnapPoint(knee, SnapKind.Intersection) : null;
        return _page!.ToPdf(knee);
    }

    /// <summary>
    /// A drag of text pulled the last bit so an edge or middle of a dragged text's box lines up with one of another text's
    /// (or a callout's), within snap reach, shown by dashed guides; Ctrl, or Snap off, leaves it under the mouse.
    /// </summary>
    (double X, double Y) AlignedDrag(double dx, double dy, bool freeX, bool freeY)
    {
        _kneeGuides = [];
        if (!SnapEnabled || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return (dx, dy);
        var moved = _selection.SelectMany(LabelPoints).Select(point => new ViewPoint(point.X + dx - _dragOffset.X, point.Y + dy - _dragOffset.Y)).ToList();
        var others = VisibleMarkups.Except(_selection).SelectMany(LabelPoints).ToList();
        (double Shift, ViewPoint Other, ViewPoint Moved)? Nearest(Func<ViewPoint, double> axis)
        {
            var pairs = moved.SelectMany(point => others.Select(other => (Shift: axis(other) - axis(point), Other: other, Moved: point)))
                .Where(pair => Math.Abs(pair.Shift) <= SnapRadius).ToList();
            return pairs.Count > 0 ? pairs.MinBy(pair => Math.Abs(pair.Shift)) : null;
        }
        var across = freeX ? Nearest(point => point.X) : null;
        var up = freeY ? Nearest(point => point.Y) : null;
        double shiftX = across?.Shift ?? 0, shiftY = up?.Shift ?? 0;
        _kneeGuides = [.. new[] { across, up }.OfType<(double Shift, ViewPoint Other, ViewPoint Moved)>()
            .Select(pair => (pair.Other, new ViewPoint(pair.Moved.X + shiftX, pair.Moved.Y + shiftY)))];
        _snapMarker = _kneeGuides.Length > 0 ? new SnapPoint(_kneeGuides[0].To, SnapKind.Intersection) : null;
        return (dx + shiftX, dy + shiftY);
    }

    /// <summary>
    /// The point a drag of the selection carries to a snap: the selection's own end point, centre, quadrant or midpoint
    /// nearest where it was picked up, within snap reach, else the point picked up.
    /// </summary>
    ViewPoint DragBasePoint(ViewPoint position)
    {
        if (_page == null || _selection.Count == 0) return position;
        var own = new SnapIndex(_selection.SelectMany(markup => Dimensioning.SnapSegments(markup, _page)),
            _selection.Select(markup => Dimensioning.SnapCenter(markup, _page)).OfType<ViewPoint>(),
            _selection.SelectMany(markup => Dimensioning.SnapQuadrants(markup, _page)));
        return own.Snap(position, SnapRadius, kinds: DragBaseKinds)?.Point ?? position;
    }

    static readonly HashSet<SnapKind> DragBaseKinds = [SnapKind.Endpoint, SnapKind.Intersection, SnapKind.Center, SnapKind.Quadrant, SnapKind.Midpoint];

    /// <summary>Whether a dragged grip snaps as it goes: a point of the shape, not a text box's grips (their leaders snap their own way) or a placed sheet's corner.</summary>
    static bool SnapsWhenDragged(Grip grip) => LabelGrip(grip) < 0 && grip.Markup is not PlacedSheetMarkup;

    /// <summary>
    /// A drag of a grip or of whole markups pulled so the point it carries (see <see cref="_dragFrom"/>) lands on a snap of the
    /// drawing or of a markup not dragged, within reach, its symbol shown; null when none is near, or with Snap off, or
    /// Ctrl held (except while dragging a copy, which Ctrl started).
    /// </summary>
    (double X, double Y)? PointSnappedDrag(double dx, double dy)
    {
        if (!SnapEnabled || (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && !_dragCopies)) return null;
        var moved = new ViewPoint(_dragFrom.X + dx, _dragFrom.Y + dy);
        var snapped = SnappedToLineWork(moved, null, [.. VisibleMarkups.Except(_selection)]);
        if (_snapMarker == null) return null;
        _kneeGuides = [];
        return (snapped.X - _dragFrom.X, snapped.Y - _dragFrom.Y);
    }

    /// <summary>A text's or callout's text box; null for other markups.</summary>
    ViewRect? LabelBox(Markup markup) => markup switch
    {
        TextMarkup text => LabelGeometry.Frame(text, _page!),
        CloudMarkup { TextPosition: not null } cloud => LabelGeometry.TagBox(cloud, _page!),
        _ => null,
    };

    /// <summary>The eight points of a text's or callout's text box; none for other markups.</summary>
    IEnumerable<ViewPoint> LabelPoints(Markup markup) => LabelBox(markup) is { } box ? LabelGeometry.BoxPoints(box, LabelGeometry.Rotation(markup)) : [];

    /// <summary>
    /// A drag of text pulled so the middle of a dragged text's or callout's box lands on a snap of the drawing or of a markup
    /// not dragged, within reach, its symbol shown; null when none is near, or with Ctrl, or Snap off.
    /// </summary>
    (double X, double Y)? CentreSnappedDrag(double dx, double dy)
    {
        if (!SnapEnabled || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return null;
        List<Markup>? others = null;
        foreach (var markup in _selection)
        {
            if (LabelBox(markup) is not { } box) continue;
            var centre = LabelGeometry.Centre(box, LabelGeometry.Rotation(markup));
            var moved = new ViewPoint(centre.X + dx - _dragOffset.X, centre.Y + dy - _dragOffset.Y);
            var snapped = SnappedToLineWork(moved, null, others ??= [.. VisibleMarkups.Except(_selection)]);
            if (_snapMarker != null)
            {
                _kneeGuides = [];
                return (dx + snapped.X - moved.X, dy + snapped.Y - moved.Y);
            }
        }
        return null;
    }

    /// <summary>
    /// Runs a change that may move where a leader starts (another box point, a resized box, a new font size): a break point
    /// level with or plumb over the start before stays so, coming along up and down or across with it.
    /// </summary>
    void KeepKneeSquared(Markup markup, Action change)
    {
        var befores = LeadersOf(markup);
        change();
        var afters = LeadersOf(markup);
        if (befores.Count != afters.Count) return;
        const double same = 0.01;
        PdfPoint? Squared(ViewPoint[] before, ViewPoint[] after) => before.Length == 3 && after.Length == 3
            ? _page!.ToPdf(new ViewPoint(Math.Abs(before[1].X - before[0].X) < same ? after[0].X : after[1].X,
                Math.Abs(before[1].Y - before[0].Y) < same ? after[0].Y : after[1].Y))
            : null;
        int first = FirstOwnLeader(markup);
        if (markup is ILeadered labelled && befores.Count == first + labelled.Leaders.Count)
            labelled.Leaders = [.. labelled.Leaders.Select((leader, i) => Squared(befores[first + i], afters[first + i]) is { } knee ? leader with { Knee = knee } : leader)];
        if (markup is CloudMarkup cloud && befores.Count > 0 && Squared(befores[0], afters[0]) is { } areaKnee) cloud.Knee = areaKnee;
    }

    /// <summary>Which of a text box's grips (see <see cref="LabelGrips"/>) a grip is, a text's or a callout's; -1 for others, such as a callout's area corners.</summary>
    static int LabelGrip(Grip grip) => grip.Markup switch
    {
        TextMarkup => grip.Index,
        CloudMarkup { TextPosition: not null } cloud when grip.Index >= cloud.Vertices.Count => grip.Index - cloud.Vertices.Count,
        _ => -1,
    };

    /// <summary>Ctrl+click on the edited leader's break point: the leader is straight again. False if it was straight.</summary>
    bool Straighten(Markup markup)
    {
        if (EditingAreaLeader(markup) && markup is CloudMarkup { Knee: not null } cloud) cloud.Knee = null;
        else if (EditedLeader(markup) is { Knee: not null }) ChangeEditedLeader(markup, leader => leader with { Knee = null });
        else return false;
        return true;
    }

    /// <summary>
    /// A text's or callout's box grip. A box point starts a leader there: dragged out while no leader is being edited it draws
    /// another leader to wherever it is dropped, and while one is it moves that leader's start to the box point nearest the
    /// mouse. The break point bends the edited leader and the tip moves its end; a callout's leader to its area ends on the
    /// area, nearest where its end is dragged. The resize grip resizes the box, and the text wraps to its new width.
    /// </summary>
    void MoveLabelGrip(Grip grip, Markup labelled, double deltaX, double deltaY)
    {
        var frame = LabelBox(labelled)!.Value;
        double turn = LabelGeometry.Rotation(labelled);
        var edited = EditedLeader(labelled);
        var areaLeader = EditingAreaLeader(labelled) ? (CloudMarkup)labelled : null;
        int index = LabelGrip(grip);
        switch (index)
        {
            case < BreakGrip when areaLeader != null:
                areaLeader.LeaderStart = LabelGeometry.NearestBoxPoint(frame, _mousePosition, turn);
                break;
            case < BreakGrip when edited == null:
                var from = _page!.ToPdf(LabelGeometry.BoxPoints(frame, turn)[index]);
                StartLeader(labelled, index, new PdfPoint(from.X + deltaX, from.Y + deltaY));
                _draggedGrip = grip with { Index = grip.Index - index + TipGrip }; // the rest of the drag moves its tip
                break;
            case < BreakGrip:
                ChangeEditedLeader(labelled, leader => leader with { Start = LabelGeometry.NearestBoxPoint(frame, _mousePosition, turn) });
                break;
            case BreakGrip when areaLeader != null:
                areaLeader.Knee = DraggedKnee(LeaderOf(areaLeader));
                break;
            case BreakGrip when edited != null:
                var knee = DraggedKnee(EditedLeaderLine(labelled)!);
                ChangeEditedLeader(labelled, leader => leader with { Knee = knee });
                break;
            case TipGrip when areaLeader != null:
                areaLeader.Tip = _page!.ToPdf(_mousePosition);
                break;
            case TipGrip when edited != null:
                var tip = _page!.ToPdf(SnappedLeaderTip(labelled));
                ChangeEditedLeader(labelled, leader => leader with { Tip = tip });
                break;
            case ResizeGrip when labelled is TextMarkup text:
                (text.Text, text.BoxWidth, text.BoxHeight) = ResizedBox(frame, turn, text.Text, text.FontSize, text.Font,
                    LabelGeometry.TextInset(text.HasBorder, text.LineWidth), text.BoxWidth, deltaX, deltaY);
                break;
            case ResizeGrip when labelled is CloudMarkup cloud:
                (cloud.Text, cloud.TagWidth, cloud.TagHeight) = ResizedBox(frame, turn, cloud.Text, cloud.FontSize, cloud.Font, 0, cloud.TagWidth, deltaX, deltaY);
                break;
        }
    }

    /// <summary>
    /// A text box's corner dragged (PDF space): its text wrapped again to the new width, and the box's new width and height.
    /// <paramref name="inset"/> is the box's padding; <paramref name="oldWidth"/> the width the text was wrapped to, if any. A
    /// box turned <paramref name="turn"/> grows along its own sides.
    /// </summary>
    (string Text, double Width, double Height) ResizedBox(ViewRect frame, double turn, string text, double fontSize, string? font, double inset, double? oldWidth, double deltaX, double deltaY)
    {
        var corner = _page!.ToPdf(LabelGeometry.Turned(new ViewPoint(frame.Right, frame.Bottom), frame, turn));
        var moved = LabelGeometry.Turned(_page.ToView(new PdfPoint(corner.X + deltaX, corner.Y + deltaY)), frame, -turn); // as if the box were level
        double width = Math.Max(fontSize + 2 * inset, moved.X - frame.Left);
        string unwrapped = oldWidth is { } old ? TextLayout.Unwrap(text, fontSize, old - 2 * inset, font) : text;
        return (TextLayout.Wrap(unwrapped, fontSize, width - 2 * inset, font), width, Math.Max(fontSize * TextLayout.LineHeightPerFontSize + 2 * inset, moved.Y - frame.Top));
    }

    /// <summary>
    /// Where a dragged leader tip lands: on another text's box point, leader tip or break point within snap reach, so boxes
    /// chain into an organogram; else snapped to the drawing, as the Tag tool's first click is. Ctrl, or Snap off, places it freely.
    /// </summary>
    ViewPoint SnappedLeaderTip(Markup labelled)
    {
        _snapMarker = null;
        if (!SnapEnabled || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return _mousePosition;
        var grips = VisibleMarkups.OfType<TextMarkup>().Where(other => other != labelled).SelectMany(other =>
            LabelGeometry.BoxPoints(LabelGeometry.Frame(other, _page!), other.Rotation).Concat(LabelGeometry.Leaders(other, _page!).SelectMany(leader => leader.Skip(1))));
        var nearest = grips.Where(point => CloudGeometry.Distance(point, _mousePosition) <= SnapRadius)
            .Select(point => (ViewPoint?)point).MinBy(point => CloudGeometry.Distance(point!.Value, _mousePosition));
        if (nearest is not { } onText) return SnappedToLineWork(_mousePosition, null);
        _snapMarker = new SnapPoint(onText, SnapKind.Endpoint);
        return onText;
    }

    /// <summary>
    /// A placed sheet's edge: a faint dashed line, clickable a few pixels either side. Its inside lets clicks through to
    /// what is under it, as the sheet may cover the whole drawing.
    /// </summary>
    IEnumerable<FrameworkElement> CreateSheetFrame(ViewRect area)
    {
        double reach = 4 / _screenUnitsPerPoint;
        var clickTarget = new Rectangle
        {
            Width = area.Width + 2 * reach, Height = area.Height + 2 * reach, Stroke = Brushes.Transparent, StrokeThickness = 2 * reach,
            ToolTip = "Placed sheet: click or drag its edge to select or move it; drag a corner to resize it",
        };
        SetLeft(clickTarget, area.Left - reach);
        SetTop(clickTarget, area.Top - reach);
        yield return clickTarget;
        var line = new Rectangle
        {
            Width = area.Width, Height = area.Height, Stroke = Brushes.Gray, StrokeThickness = 1 / _screenUnitsPerPoint, StrokeDashArray = [4, 4],
            Opacity = 0.6, IsHitTestVisible = false,
        };
        SetLeft(line, area.Left);
        SetTop(line, area.Top);
        yield return line;
    }

    static ViewPoint Middle(ViewPoint a, ViewPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>
    /// A text box's grips, a text's or a callout's: the box's eight points, and with a leader clicked (edit mode) its break point
    /// and tip; otherwise the resize grip just off the box's corner.
    /// </summary>
    IEnumerable<(ViewPoint Point, int Index)> LabelGrips(ViewRect frame, ViewPoint[]? editedLeader, double turn)
    {
        foreach (var (point, index) in LabelGeometry.BoxPoints(frame, turn).Select((point, index) => (point, index))) yield return (point, index);
        double off = 1.5 * GripSize / _screenUnitsPerPoint;
        yield return (LabelGeometry.Turned(new ViewPoint((frame.Left + frame.Right) / 2, frame.Top - 2 * off), frame, turn), RotateGrip); // above the box's top
        if (editedLeader is { } leader)
        {
            yield return (leader.Length == 3 ? leader[1] : Middle(leader[0], leader[1]), BreakGrip);
            yield return (leader[^1], TipGrip);
            yield break;
        }
        yield return (LabelGeometry.Turned(new ViewPoint(frame.Right + off, frame.Bottom + off), frame, turn), ResizeGrip);
    }

    /// <summary>A text's grips (see <see cref="LabelGrips"/>). In edit mode a box point moves the leader's start; otherwise it drags out another leader.</summary>
    IEnumerable<(ViewPoint Point, int Index)> TextGrips(TextMarkup text) => LabelGrips(LabelGeometry.Frame(text, _page!), EditedLeaderLine(text), text.Rotation);

    /// <summary>A callout's grips: its area's corners, then its text box's, as a text's (see <see cref="TextGrips"/>).</summary>
    IEnumerable<(ViewPoint Point, int Index)> CloudGrips(CloudMarkup cloud)
    {
        foreach (var (point, index) in cloud.Vertices.Select((point, index) => (_page!.ToView(point), index))) yield return (point, index);
        if (cloud.TextPosition == null) yield break;
        int first = cloud.Vertices.Count;
        foreach (var (point, index) in LabelGrips(LabelGeometry.TagBox(cloud, _page!), EditedLeaderLine(cloud), cloud.TagRotation)) yield return (point, first + index);
    }

    /// <summary>Where the grips of a markup go, with their index. Pen and highlights have none: they only move.</summary>
    IEnumerable<(ViewPoint Point, int Index)> GripPoints(Markup markup) => markup switch
    {
        TextMarkup text => TextGrips(text),
        CloudMarkup cloud => CloudGrips(cloud),
        LineMarkup line => [(_page!.ToView(line.Start), 0), (_page.ToView(line.End), 1)],
        RectangleMarkup rectangle => [(_page!.ToView(rectangle.Corner1), 0), (_page.ToView(rectangle.Corner2), 1)],
        MeasureMarkup measure => measure.Points.Select((point, index) => (_page!.ToView(point), index)),
        CadLineMarkup line => line.Points.Select((point, index) => (_page!.ToView(point), index)),
        CadCircleMarkup circle => [(_page!.ToView(circle.Center), 0), (_page.ToView(new PdfPoint(circle.Center.X + circle.Radius, circle.Center.Y)), 1)],
        CadDimensionMarkup dimension => [(_page!.ToView(dimension.Start), 0), (_page.ToView(dimension.End), 1), (_page.ToView(dimension.LineMiddle()), 2)],
        PlacedSheetMarkup sheet when sheet.Visible(_page!) is var visible => [(new ViewPoint(visible.Left, visible.Top), 0), (new ViewPoint(visible.Right, visible.Bottom), 1)],
        _ => [],
    };

    /// <summary>The markup or grip an element was drawn for. Looks up from the clicked element: a label's text sits inside its border.</summary>
    object? TagOf(object? source)
    {
        for (var element = source as DependencyObject; element != null && element != this; element = VisualTreeHelper.GetParent(element))
            if (element is FrameworkElement { Tag: { } tag }) return tag;
        return null;
    }

    /// <summary>How far off a markup or grip, in screen units, the cursor still picks it: no need to be right on a thin line.</summary>
    const double PickTolerance = 3;

    /// <summary>
    /// The grip or markup under the cursor, or within <see cref="PickTolerance"/> of it. A grip near the cursor wins, as it
    /// sits on its markup's line; then the markup right under it, then the nearest one in drawing order.
    /// </summary>
    object? TagNear(object? source, ViewPoint position)
    {
        object? grip = null, near = null;
        double radius = PickTolerance / _screenUnitsPerPoint;
        VisualTreeHelper.HitTest(this, null, result =>
        {
            switch (TagOf(result.VisualHit))
            {
                case Grip found:
                    grip = found;
                    return HitTestResultBehavior.Stop;
                case { } tag:
                    near ??= tag;
                    break;
            }
            return HitTestResultBehavior.Continue;
        }, new GeometryHitTestParameters(new EllipseGeometry(new Point(position.X, position.Y), radius, radius)));
        return grip ?? TagOf(source) ?? near;
    }

    /// <summary>Reopens the text editor on a text or callout, filled with its text; on a dimension, with its length.</summary>
    void EditText(Markup markup)
    {
        if (markup is CadDimensionMarkup dimension)
        {
            EditDimension(dimension);
            return;
        }
        var (position, oldText, fontSize) = markup switch
        {
            TextMarkup text => (text.TextPosition, text.Text, text.FontSize),
            CloudMarkup { TextPosition: { } tagPosition } cloud => (tagPosition, cloud.Text, cloud.FontSize),
            _ => throw new ArgumentException("Only text, callouts and cloud tags have text.", nameof(markup)),
        };
        Select([markup]);
        _editingMarkup = markup;
        double inset = markup is TextMarkup boxed ? LabelGeometry.TextInset(boxed.HasBorder, boxed.LineWidth) : 0;
        var textStart = _page!.ToView(position);
        double? wrapWidth = markup switch { TextMarkup { BoxWidth: { } boxWidth } => boxWidth - 2 * inset, CloudMarkup { TagWidth: { } tagWidth } => tagWidth, _ => null };
        if (markup is TextMarkup { BoxWidth: { } frameWidth, BoxHeight: { } frameHeight }) // its box, dotted, as when it was typed
            _textFrame = new ViewRect(textStart.X, textStart.Y, textStart.X + frameWidth, textStart.Y + frameHeight);
        OpenTextEditor(new ViewPoint(textStart.X + inset, textStart.Y + inset), fontSize, markup.Color, markup.Font, oldText, newText =>
        {
            if (newText == NormalizeText(oldText)) return; // nothing changed: a file markup stays untouched
            if (markup is CloudMarkup cloud && (newText.Length > 0 || cloud.Style != AreaLineStyle.None))
            {
                KeepKneeSquared(cloud, () => cloud.Text = wrapWidth is { } width ? TextLayout.Wrap(newText, cloud.FontSize, width, cloud.Font) : newText); // more or fewer lines move the leader's start: its squared break point comes along
                if (newText.Length == 0) (cloud.TextPosition, cloud.Leaders) = (null, []); // emptied: the cloud stays, without its tag
            }
            else if (newText.Length == 0)
            {
                _markups.Remove(markup);
                Select([]);
            }
            else if (markup is TextMarkup text) KeepKneeSquared(text, () => text.Text = wrapWidth is { } width ? TextLayout.Wrap(newText, text.FontSize, width, text.Font) : newText);
            MarkupsChanged?.Invoke();
        }, wrapWidth, preview: markup.CopyMapped(point => point, keepAuthor: true)); // the original stays hidden and untouched until the text is done.
        // The copy is unlinked from the file: a file markup unchanged is only a click target, which would leave the text unseen.
        Redraw();
    }

    /// <summary>
    /// Asks for a dimension's new length over its value. The shapes its ends sit on change to fit (see
    /// <see cref="Dimensioning.Resize"/>); with nothing there, the dimension stays as it is, true to the drawing.
    /// </summary>
    void EditDimension(CadDimensionMarkup dimension)
    {
        Select([dimension]);
        _editingMarkup = dimension;
        string oldText = dimension.LengthMm.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture);
        OpenTextEditor(Dimensioning.Shape(dimension, _page!).TextTopLeft, dimension.TextSize, dimension.Color, dimension.Font, oldText, newText =>
        {
            if (newText == oldText || newText.Length == 0) return;
            if (DrawingScale.ParseLengthMm(newText) is not { } lengthMm)
                MeasureReadout?.Invoke("Dimension: type a length, for example 600, 60 cm or 0.6 m");
            else if (!Dimensioning.Resize(dimension, lengthMm, _markups, _page!))
                MeasureReadout?.Invoke("Dimension: no shape at its ends to change. Draw it from the corners or ends of CAD lines, circles or markups");
            else
            {
                MeasureReadout?.Invoke($"Dimension: {dimension.ValueText}");
                MarkupsChanged?.Invoke();
            }
        }, singleLine: true); // a length: Enter applies it
        Redraw();
    }

    /// <summary>How new dimensions look, as set in Settings.</summary>
    public DimensionStyle DimensionStyle { get; set; } = new();

    /// <summary>A dimension from <paramref name="start"/> to <paramref name="end"/>, its line through <paramref name="onLine"/>, in the dimension style and current scale.</summary>
    CadDimensionMarkup NewDimension(ViewPoint start, ViewPoint end, ViewPoint onLine)
    {
        var dimension = new CadDimensionMarkup
        {
            Start = _page!.ToPdf(start), End = _page.ToPdf(end), MmPerPoint = MmPerPoint, Font = CurrentFont,
            Color = DimensionStyle.Color, LineWidth = DimensionStyle.LineWidth, Ending = DimensionStyle.Ending, TextSize = DimensionStyle.TextSize,
        };
        dimension.Offset = dimension.OffsetTo(_page.ToPdf(onLine));
        return dimension;
    }

    /// <summary>
    /// Two corners of a new box, or of the box round a new oval or circle: those from its centre <paramref name="first"/>
    /// out to <paramref name="second"/> (a corner of an oval's box, a point on a circle), or with Shift the two clicked,
    /// a circle taking the square of the shorter side.
    /// </summary>
    List<ViewPoint> AreaCorners(ViewPoint first, ViewPoint second)
    {
        if (CurrentShape != AreaShape.Circle) return [first, second];
        double dx = second.X - first.X, dy = second.Y - first.Y;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            if (!CurrentShapeRound) return [first, second];
            double side = Math.Min(Math.Abs(dx), Math.Abs(dy));
            return [first, new(first.X + Math.CopySign(side, dx), first.Y + Math.CopySign(side, dy))];
        }
        if (CurrentShapeRound) dx = dy = CloudGeometry.Distance(first, second);
        return [new(first.X - Math.Abs(dx), first.Y - Math.Abs(dy)), new(first.X + Math.Abs(dx), first.Y + Math.Abs(dy))];
    }

    /// <summary>Adds a finished cloud, or for the tag tools holds the area until the next click places the tag.</summary>
    void FinishArea(List<ViewPoint> points)
    {
        var area = new CloudMarkup
        {
            Vertices = points.Select(_page!.ToPdf).ToList(), Shape = CurrentShape, Color = CurrentColor,
            Style = CurrentLineStyle, // the cloud tool only starts clouded
            LeaderWidth = Tool == MarkupTool.Cloud ? null : LabelGeometry.LeaderWidth, LineWidth = CurrentLineWidth,
        };
        if (Tool == MarkupTool.Cloud) AddMarkup(area);
        else _areaAwaitingTag = area;
    }

    void AddMarkup(Markup markup)
    {
        if (markup is not CadDimensionMarkup) // a dimension keeps the dimension style from Settings, as its preview shows it
        {
            markup.Color = markup is CadHatchMarkup ? CurrentFill ?? CurrentColor : CurrentColor; // a hatch in the fill colour; the line colour while "No fill" is picked
            markup.LineWidth = markup is TextMarkup { Leaders.Count: > 0, HasBorder: false } ? LabelGeometry.LeaderWidth : CurrentLineWidth; // a tag's weight is its leader's
        }
        if (TakesFont(markup)) markup.Font = CurrentFont;
        var lineStyle = IsLineStyle(CurrentLineStyle) ? CurrentLineStyle : AreaLineStyle.Solid;
        if (markup is LineMarkup line) (line.Style, line.DashMmPerPoint) = (lineStyle, DashScale);
        else if (markup is CadLineMarkup cadLine)
        {
            cadLine.DashMmPerPoint = DashScale; // its dashes keep the scale it was drawn at, until Refresh lines
            if (Tool is MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle) cadLine.Style = lineStyle; // an offset copy keeps its own
        }
        if (markup is CadHatchMarkup newHatch) newHatch.FillOpacity = CurrentFillOpacity;
        else if (markup is IFillable { FillColor: not null } filled && !Redaction.IsMask(markup)) (filled.FillOpacity, filled.FillScale) = (CurrentFillOpacity, CurrentHatchScale);
        markup.Subject = CurrentSubject;
        if (markup is CadMarkup) markup.Layer = NewCadLayer;
        markup.StampNew();
        _markups.Add(markup);
        MarkupsChanged?.Invoke();
    }

    void CancelDrawing()
    {
        if (_lengthPicks != null) EndLengthPick(null); // its points belong to the drawing being dropped (another tool, another page)
        CommitTextEditor(); // keep text the user already typed
        _cloudVertices.Clear();
        _areaAwaitingTag = null;
        _firstPoint = null;
        _freehandStroke = null;
        _measurePoints.Clear();
        _cadPoints.Clear();
        (_typedFirstMm, _typedSecondMm) = (null, null);
        _offsetSource = null;
        (_filletFirst, _filletSecond, _cornerPreview, _trimPreview) = (null, null, null, null);
        _snapMarker = null;
        EndMatchProperties();
        CancelPicking();
    }

    /// <summary>True while a markup is half drawn: Esc cancels it, and moving the mouse redraws its rubber band.</summary>
    bool IsDrawing => _cloudVertices.Count > 0 || _areaAwaitingTag != null || _firstPoint != null || _measurePoints.Count > 0 || _picks != null
        || _cadPoints.Count > 0 || _offsetSource != null || _filletFirst != null;

    // ---- Snapping and measuring ---------------------------------------------------------------

    /// <summary>How close the cursor must be to the line work to snap, in screen pixels.</summary>
    const double SnapRadiusPixels = 10;

    double SnapRadius => SnapRadiusPixels / _screenUnitsPerPoint;

    /// <summary>The drawing's line work on this page, for snapping. Null until the window has read it.</summary>
    public SnapIndex? Snaps
    {
        get => _snaps;
        set
        {
            _snaps = value;
            _snapMarker = null;
        }
    }

    /// <summary>Whether clicks snap to the drawing: when placing points, and while calibrating.</summary>
    public bool UsesSnapping =>
        Tool is MarkupTool.Measure or MarkupTool.Cloud or MarkupTool.Callout or MarkupTool.Tag or MarkupTool.Line or MarkupTool.Rectangle or MarkupTool.Mask
            or MarkupTool.CadLine or MarkupTool.CadPolyline or MarkupTool.CadRectangle or MarkupTool.CadCircle
        || (Tool == MarkupTool.CadDimension && _cadPoints.Count < 2) // the third click places the dimension line freely
        || _picks != null;

    /// <summary>Whether the tool needs the drawing's line work: to snap to, or (offset) to pick a line of the drawing to copy.</summary>
    public bool NeedsLineWork => UsesSnapping || Tool == MarkupTool.CadOffset || (Tool == MarkupTool.Select && _selection.Count > 0);

    /// <summary>Whether points snap to the drawing. Holding Ctrl turns snapping off while it is held.</summary>
    public bool SnapEnabled { get; set; } = true;

    /// <summary>What points snap to, as picked next to the Snap box.</summary>
    public IReadOnlySet<SnapKind> SnapKinds { get; set; } = Enum.GetValues<SnapKind>().ToHashSet();

    /// <summary>The grid and guide lines shown on the sheet (View ▸ Grid and rulers), snapped to when nothing else is in reach; null while hidden.</summary>
    public SheetGrid? Grid { get; set; }

    /// <summary>The page's scale, as real mm per point, for new measurements.</summary>
    public double MmPerPoint { get; set; } = DrawingScale.PaperMmPerPoint;

    /// <summary>The value of the measurement being drawn, or of the one just finished, for the status bar.</summary>
    public event Action<string>? MeasureReadout;

    /// <summary>Asks for two points; <paramref name="onPicked"/> gets the distance between them in points. Esc cancels.</summary>
    public void StartCalibration(Action<double> onPicked) => StartPicking(2, PickPreview.Dimension, points =>
    {
        double length = CloudGeometry.Distance(points[0], points[1]);
        if (length > 0.5) onPicked(length);
    });

    /// <summary>Asks for <paramref name="count"/> points (snapped), shown as <paramref name="preview"/>. Esc cancels.</summary>
    void StartPicking(int count, PickPreview preview, Action<List<ViewPoint>> onPicked, SnapIndex? snaps = null)
    {
        CancelDrawing();
        (_picks, _pickCount, _pickPreview, _onPicked, _pickSnaps) = ([], count, preview, onPicked, snaps);
        Redraw();
    }

    void CancelPicking()
    {
        _picks = null;
        _onPicked = null;
        _pickSnaps = null;
        bool placing = _placing != null;
        _placing = null;
        EndTransform();
        if (placing) PlacingEnded?.Invoke();
    }

    enum PickPreview { Dimension, Rectangle, Line, LineWork }

    /// <summary>
    /// Carries DXF line work under the cursor at the sheet's scale, its 0,0 on the (snapped) cursor. R or Space turns it 90°
    /// anticlockwise; a click places it as CAD lines and circles in the current line weight and in <paramref name="color"/>
    /// (null: the current colours), selected, in one undo step; Esc cancels.
    /// </summary>
    public void StartPlacing(DxfDrawing drawing, string? color = null)
    {
        StartPicking(1, PickPreview.LineWork, points =>
        {
            var (placed, turns) = (_placing ?? drawing, _placingTurns);
            AddLineWork(LineWorkAt(placed, points[0], turns, color));
            TypeSymbolTexts(placed, points[0], turns, color);
        });
        (_placing, _placingTurns, _placingColor) = (drawing, 0, color); // after StartPicking, which drops whatever was being drawn
        RedrawOverlay();
    }

    /// <summary>The line work being placed redrawn (a symbol at a new length): it keeps following the cursor, turned as it was.</summary>
    public void ReplacePlacing(DxfDrawing drawing)
    {
        if (_placing == null) return;
        _placing = drawing;
        RedrawOverlay();
    }

    /// <summary>Placing has ended: placed, cancelled, or dropped for another tool.</summary>
    public event Action? PlacingEnded;

    List<ViewPoint>? _lengthPicks; // two points picked for a length, over whatever command is on (it waits meanwhile)
    Action<double?>? _onLengthPicked;

    /// <summary>
    /// Pauses what is being drawn or placed to pick two points (snapped, a line between them); <paramref name="onPicked"/> gets
    /// the real length between them in mm, or null if Esc cancelled. The command then carries on as it was.
    /// </summary>
    public void StartLengthPick(Action<double?> onPicked)
    {
        _onLengthPicked?.Invoke(null);
        (_lengthPicks, _onLengthPicked) = ([], onPicked);
        RedrawOverlay();
    }

    public bool IsPickingLength => _lengthPicks != null;

    void EndLengthPick(double? mm)
    {
        var onPicked = _onLengthPicked;
        (_lengthPicks, _onLengthPicked) = (null, null);
        RedrawOverlay();
        onPicked?.Invoke(mm);
    }

    /// <summary>Places DXF line work with its 0,0 at <paramref name="at"/>, unturned (a symbol dropped on the page): selected, one undo step.</summary>
    public void PlaceLineWork(DxfDrawing drawing, ViewPoint at, string? color = null)
    {
        if (_page == null) return;
        CancelDrawing();
        AddLineWork(LineWorkAt(drawing, at, 0, color));
        TypeSymbolTexts(drawing, at, 0, color);
    }

    /// <summary>
    /// A placed symbol's text boxes (a grid bubble's grid ref, a section mark's two), typed one after the other, each centred
    /// on its spot and upright however the symbol turned, starting with the script's default if it has one. Enter (or Esc,
    /// or a click away) keeps the text and goes on to the next; one left empty ends it there.
    /// </summary>
    void TypeSymbolTexts(DxfDrawing drawing, ViewPoint at, int quarterTurns, string? color, int index = 0)
    {
        if (_page == null || index >= drawing.Texts.Count) return;
        var (center, height, typed) = drawing.Texts[index];
        double mmPerPoint = drawing.Paper ? DrawingScale.PaperMmPerPoint : MmPerPoint;
        var middle = _page.ToView(DxfPlacement.PlacePoint(center, _page, _page.ToPdf(at), mmPerPoint, quarterTurns));
        double fontSize = height / mmPerPoint, lineHeight = fontSize * TextLayout.LineHeightPerFontSize;
        double width = 4 * fontSize; // room for a few letters each side of the middle, which the text is centred on
        var topLeft = new ViewPoint(middle.X - width / 2, middle.Y - lineHeight / 2);
        var label = new TextMarkup
        {
            TextPosition = _page.ToPdf(topLeft), FontSize = fontSize, Color = color ?? CurrentColor, Font = CurrentFont,
            Align = TextAlign.Center, BoxWidth = width, BoxHeight = lineHeight,
        };
        OpenTextEditor(topLeft, fontSize, label.Color, label.Font, typed ?? "", text =>
        {
            if (text.Length == 0) return;
            label.Text = text;
            label.StampNew();
            _markups.Add(label);
            MarkupsChanged?.Invoke();
            Dispatcher.BeginInvoke(() => TypeSymbolTexts(drawing, at, quarterTurns, color, index + 1)); // after this editor has gone
        }, preview: label, singleLine: true);
        if (_textEditor == null) return;
        _textEditor.Width = width + 2 * TextBoxTextMargin;
        _textEditor.Dispatcher.BeginInvoke(_textEditor.SelectAll, System.Windows.Threading.DispatcherPriority.Input); // a default: typing replaces it, Enter keeps it
    }

    void AddLineWork(List<CadMarkup> placed)
    {
        foreach (var markup in placed)
        {
            markup.Layer = NewCadLayer;
            markup.StampNew();
        }
        _markups.AddRange(placed);
        MarkupsChanged?.Invoke();
        Select(placed);
    }

    /// <summary>True while line work follows the cursor to be placed.</summary>
    public bool IsPlacing => _placing != null;

    /// <summary>R or Space while placing: turns the line work a quarter turn anticlockwise. False if nothing is being placed.</summary>
    public bool TurnPlacing()
    {
        if (_placing == null) return false;
        _placingTurns++;
        RedrawOverlay();
        return true;
    }

    List<CadMarkup> LineWorkAt(DxfDrawing drawing, ViewPoint at, int quarterTurns, string? color)
    {
        var placed = DxfPlacement.ToMarkups(drawing, _page!, _page!.ToPdf(at), drawing.Paper ? DrawingScale.PaperMmPerPoint : MmPerPoint, quarterTurns, color ?? CurrentColor, Math.Min(drawing.LineWidth ?? CurrentLineWidth, CurrentLineWidth));
        // A symbol's hatch as the Hatch tool makes one: the hatch type picked, in the fill colour (the line colour while "No fill" is picked) unless a colour was given.
        foreach (var hatch in placed.OfType<CadHatchMarkup>()) (hatch.Color, hatch.Pattern, hatch.Spacing) = (color ?? CurrentFill ?? CurrentColor, CurrentHatchPattern, hatch.Spacing * CurrentHatchScale);
        return placed;
    }

    /// <summary>The last point placed in the drawing in progress, for Shift's horizontal/vertical lock.</summary>
    ViewPoint? LastDrawnPoint =>
        _picks is { Count: > 0 } picks ? picks[^1]
        : _measurePoints.Count > 0 ? _measurePoints[^1]
        : _cloudVertices.Count > 0 ? _cloudVertices[^1]
        : _cadPoints.Count > 0 ? _cadPoints[^1]
        : _firstPoint;

    /// <summary>
    /// Where a point lands: Shift (or Ctrl with the CAD tools) locks it horizontal or vertical from
    /// <paramref name="from"/>; otherwise, unless Ctrl is held or Snap is off, it snaps to the drawing's line work within
    /// reach (the <see cref="SnapKinds"/> picked, square off <paramref name="from"/> too), and to the markups' edges, corners and circles. A CAD line that snaps to nothing and runs within
    /// a few degrees of horizontal or vertical is pulled straight.
    /// </summary>
    ViewPoint Snapped(ViewPoint point, ViewPoint? from)
    {
        var snapped = SnappedToDrawing(point, from);
        return _snapMarker == null && Tool is MarkupTool.CadLine or MarkupTool.CadPolyline && from is { } origin ? LeanToOrtho(origin, snapped) : snapped;
    }

    /// <summary>How close to horizontal or vertical a CAD line is pulled straight, in degrees.</summary>
    const double OrthoLeanDegrees = 4;

    static ViewPoint LeanToOrtho(ViewPoint origin, ViewPoint point)
    {
        double angle = Math.Atan2(Math.Abs(point.Y - origin.Y), Math.Abs(point.X - origin.X)) * 180 / Math.PI;
        return angle < OrthoLeanDegrees ? new(point.X, origin.Y) : angle > 90 - OrthoLeanDegrees ? new(origin.X, point.Y) : point;
    }

    /// <summary>Where the next CAD line point lands: <paramref name="toward"/>, or the typed length from <paramref name="from"/> in its direction (a negative one the opposite way).</summary>
    ViewPoint NextCadLinePoint(ViewPoint from, ViewPoint toward, double? lengthMm)
    {
        if (lengthMm is not { } mm) return toward;
        double dx = toward.X - from.X, dy = toward.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1e-9) (dx, dy, length) = (1, 0, 1); // cursor on the point: to the right
        double scale = mm / MmPerPoint / length;
        return new(from.X + dx * scale, from.Y + dy * scale);
    }

    /// <summary>
    /// A CAD rectangle's corner opposite <paramref name="corner"/>: the typed width and height on the cursor's side (a
    /// negative one on the other side), or the cursor's.
    /// </summary>
    ViewPoint OppositeCorner(ViewPoint corner, ViewPoint toward) => new(
        _typedFirstMm is { } width ? corner.X + Math.CopySign(width / MmPerPoint, toward.X - corner.X) * (width < 0 ? -1 : 1) : toward.X,
        _typedSecondMm is { } height ? corner.Y + Math.CopySign(height / MmPerPoint, toward.Y - corner.Y) * (height < 0 ? -1 : 1) : toward.Y);

    ViewPoint SnappedToDrawing(ViewPoint point, ViewPoint? from)
    {
        if (_transform != null) return SnappedForTransform(point, from);
        _snapMarker = null;
        var modifiers = Keyboard.Modifiers;
        bool cad = IsCadTool(Tool), ortho = cad && Tool != MarkupTool.CadRectangle; // a rectangle locked flat would be a line
        if (from is { } start && modifiers.HasFlag(ModifierKeys.Shift) && Tool is MarkupTool.CadLine or MarkupTool.CadPolyline)
            return CadGeometry.RoundedAngle(start, point);
        if (from is { } corner && modifiers.HasFlag(ModifierKeys.Shift) && Tool == MarkupTool.CadRectangle)
            return CadGeometry.RoundedCorner(corner, point, DrawingScale.RoundingStepMm(MmPerPoint) / MmPerPoint); // whole mm, or tens
        bool shiftLocks = !(IsAreaTool && CurrentShape != AreaShape.Polygon); // a box or circle locked flat would be a line; Shift fits a circle to two corners
        if (((shiftLocks && modifiers.HasFlag(ModifierKeys.Shift)) || (ortho && modifiers.HasFlag(ModifierKeys.Control))) && from is { } origin)
            return Math.Abs(point.X - origin.X) >= Math.Abs(point.Y - origin.Y) ? new(point.X, origin.Y) : new(origin.X, point.Y);
        if (!SnapEnabled || modifiers.HasFlag(ModifierKeys.Control)) return point;
        return SnappedToLineWork(point, from);
    }

    /// <summary>The nearest snap within reach on the drawing's line work or the markups (showing its symbol), or the point itself. <paramref name="markups"/>: the ones to snap to, if not all shown.</summary>
    ViewPoint SnappedToLineWork(ViewPoint point, ViewPoint? from, IReadOnlyList<Markup>? markups = null)
    {
        _snapMarker = null;
        var onDrawing = (_pickSnaps ?? _snaps)?.Snap(point, SnapRadius, from, SnapKinds);
        // shortcut: the markups' snap index is rebuilt on every move; cache it if pages with thousands of markups lag.
        var onMarkups = _page != null && _pickSnaps == null
            ? new SnapIndex((markups ?? VisibleMarkups).SelectMany(markup => Dimensioning.SnapSegments(markup, _page)),
                (markups ?? VisibleMarkups).Select(markup => Dimensioning.SnapCenter(markup, _page)).OfType<ViewPoint>(),
                (markups ?? VisibleMarkups).SelectMany(markup => Dimensioning.SnapQuadrants(markup, _page))).Snap(point, SnapRadius, from, SnapKinds)
            : null;
        _snapMarker = onMarkups is { } m && (onDrawing is not { } d || SnapIndex.Beats(m, d, point)) ? onMarkups : onDrawing;
        // The grid and guides last: the drawing's and markups' own points are what the user is after when they are in reach.
        if (_snapMarker == null && _pickSnaps == null && Grid != null && SnapKinds.Contains(SnapKind.Grid))
            _snapMarker = Grid.Snap(point, SnapRadius, _screenUnitsPerPoint);
        return _snapMarker?.Point ?? point;
    }

    // ---- Placed sheets -------------------------------------------------------------------------

    /// <summary>The placed sheet, when it is the one markup selected.</summary>
    public PlacedSheetMarkup? SelectedSheet => SelectedMarkup as PlacedSheetMarkup;

    /// <summary>Adds a placed sheet (its tint in the colour picked) and selects it.</summary>
    public void PlaceSheet(PlacedSheetMarkup sheet)
    {
        CancelDrawing();
        AddMarkup(sheet);
        Select([sheet]);
    }

    /// <summary>Sets the selected sheet's opacity; <paramref name="commit"/> makes it an undo step (once a slider is let go).</summary>
    public void SetSheetOpacity(double opacity, bool commit)
    {
        if (SelectedSheet is not { } sheet) return;
        sheet.Opacity = opacity;
        if (commit) MarkupsChanged?.Invoke();
        Redraw();
    }

    public void SetSheetTinted(bool tinted) => ChangeSelected(markup => markup is PlacedSheetMarkup sheet && sheet.Tinted != tinted && Do(() => sheet.Tinted = tinted));

    public void ShowWholeSheet() => ChangeSelected(markup => markup is PlacedSheetMarkup { IsClipped: true } sheet
        && Do(() => (sheet.ClipLeft, sheet.ClipTop, sheet.ClipRight, sheet.ClipBottom) = (0, 0, 1, 1)));

    /// <summary>Cuts the selected sheet down to a rectangle: two corners picked. <paramref name="status"/> gets what to do, or how it went.</summary>
    public void StartSheetClip(Action<string> status)
    {
        if (SelectedSheet is not { } sheet || _page is not { } page) return;
        status("Clip: click two opposite corners of the part of the sheet to keep. Esc cancels");
        StartPicking(2, PickPreview.Rectangle, corners =>
        {
            if (!sheet.ClipTo(ViewRect.Around(corners), page))
            {
                status("Clip: that box misses the sheet, so nothing changed");
                return;
            }
            MarkupsChanged?.Invoke();
            status("Clipped. “Show all” brings the whole sheet back");
        });
    }

    /// <summary>
    /// Lines the selected sheet up on the drawing: two points on the sheet (snapping to <paramref name="sheetLines"/>), then
    /// the same two on the drawing. The sheet moves and scales to match; it isn't turned.
    /// </summary>
    public void StartSheetAlign(SnapIndex? sheetLines, Action<string> status)
    {
        if (SelectedSheet is not { } sheet || _page is not { } page) return;
        status("Align 1 of 2: click two points on the placed sheet, such as grid crossings (they snap to the sheet's lines). Esc cancels");
        StartPicking(2, PickPreview.Line, onSheet =>
        {
            status("Align 2 of 2: now click the same two points on the drawing, in the same order. Esc cancels");
            StartPicking(2, PickPreview.Line, onDrawing =>
            {
                PageAlignment alignment;
                try
                {
                    alignment = PageAlignment.FromPoints((onDrawing[0].X, onDrawing[0].Y), (onDrawing[1].X, onDrawing[1].Y), (onSheet[0].X, onSheet[0].Y), (onSheet[1].X, onSheet[1].Y));
                }
                catch (ArgumentException)
                {
                    status("Align: the two points must be apart. Try again");
                    return;
                }
                sheet.Map(point =>
                {
                    var onPage = page.ToView(point);
                    return page.ToPdf(new ViewPoint(onPage.X * alignment.Scale + alignment.OffsetX, onPage.Y * alignment.Scale + alignment.OffsetY));
                });
                MarkupsChanged?.Invoke();
                status($"Aligned: the sheet moved, and scaled by {alignment.Scale:0.###}");
            });
        }, sheetLines);
    }

    /// <summary>A sheet's drawing on screen, by its source and tint. Drawn in the background: null until it is ready.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], SheetImage> SheetImages = new();

    sealed record SheetImage(string? Tint, BitmapSource? Bitmap);

    /// <summary>Long side of a sheet's drawing on screen, in pixels.</summary>
    const double SheetImagePixels = 4000; // shortcut: blurs when zoomed in far on a big sheet; render the visible part at zoom if that matters

    BitmapSource? SheetBitmap(PlacedSheetMarkup sheet)
    {
        string? tint = sheet.Tinted ? sheet.Color : null;
        var source = sheet.Source;
        if (SheetImages.TryGetValue(source, out var known) && known.Tint == tint) return known.Bitmap;
        SheetImages.AddOrUpdate(source, new SheetImage(tint, null));
        double scale = SheetImagePixels / Math.Max(sheet.SourceWidth, sheet.SourceHeight);
        bool keepWhite = sheet.KeepsWhite;
        Task.Run(() => PlacedSheet.Render(source, scale, tint, keepWhite)).ContinueWith(drawn =>
        {
            if (!SheetImages.TryGetValue(source, out var current) || current.Tint != tint) return; // the tint changed meanwhile
            if (drawn.Exception is { } problem)
            {
                MeasureReadout?.Invoke($"Couldn't draw the placed sheet: {problem.InnerException?.Message}");
                return;
            }
            var pixels = drawn.Result;
            var bitmap = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.BgraPixels, pixels.Width * 4);
            bitmap.Freeze();
            SheetImages.AddOrUpdate(source, new SheetImage(tint, bitmap));
            Redraw();
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return null;
    }

    // ---- CAD tools ----------------------------------------------------------------------------

    /// <summary>The line tool's Polyline box: the line carries on from point to point until Esc (open) or Enter (closed).</summary>
    public bool CadChain { get; set; } = true;
    /// <summary>The line tool's Fill box: a polyline closed with Enter, Space or a click on its first point is filled.</summary>
    public bool CadChainFill { get; set; }

    /// <summary>The tool draws a polyline: the polyline tool, or the line tool with its Polyline box ticked.</summary>
    bool Chains => Tool == MarkupTool.CadPolyline || Tool == MarkupTool.CadLine && CadChain;

    /// <summary>Esc now ends a polyline at its last point, rather than dropping what is drawn.</summary>
    public bool EscapeEndsPolyline => Chains && _cadPoints.Count >= 2;

    /// <summary>
    /// Ends a polyline: adds what is drawn so far, open (two points or more), or closed (three or more) and then filled
    /// in the fill picked if the Fill box is ticked ("No fill" picked: in the line colour). Too few points: nothing.
    /// </summary>
    void FinishCadLine(bool closed = false)
    {
        var points = _cadPoints.ToList();
        _cadPoints.Clear();
        closed &= points.Count >= 3; // two points closed would be a line drawn twice: it stays open
        if (Chains && points.Count >= 2)
            AddMarkup(new CadLineMarkup
            {
                Points = points.Select(_page!.ToPdf).ToList(), Closed = closed,
                FillColor = closed && CadChainFill ? CurrentFill ?? CurrentColor : null, FillPattern = CurrentHatchPattern,
            });
        Redraw();
    }

    /// <summary>
    /// Enter in a size box: places the next point as a click would, but at the typed size from the last point, towards
    /// the cursor: a line's length or a circle's radius in real mm, or a rectangle at the width and height typed so far
    /// (the cursor's where none is typed). False if no first point is placed yet.
    /// </summary>
    public bool ApplyTypedSize(double firstMm)
    {
        if (_cadPoints.Count == 0 || _page == null) return false;
        var (from, toward) = (_cadPoints[^1], _mousePosition);
        double first = firstMm / MmPerPoint;
        switch (Tool)
        {
            case MarkupTool.CadLine or MarkupTool.CadPolyline:
                var end = NextCadLinePoint(from, toward, firstMm);
                if (Chains) _cadPoints.Add(end);
                else
                {
                    AddMarkup(new CadLineMarkup { Points = [_page.ToPdf(from), _page.ToPdf(end)] });
                    _cadPoints.Clear();
                }
                break;
            case MarkupTool.CadRectangle:
                AddCadRectangle(from, OppositeCorner(from, toward));
                _cadPoints.Clear();
                break;
            case MarkupTool.CadCircle:
                AddCadCircle(first);
                break;
            default:
                return false;
        }
        (_typedFirstMm, _typedSecondMm) = (null, null);
        Redraw();
        return true;
    }

    /// <summary>A circle round the centre already placed, with this radius in points.</summary>
    void AddCadCircle(double radius)
    {
        var center = _cadPoints[0];
        _cadPoints.Clear();
        if (radius >= 0.5) AddMarkup(new CadCircleMarkup { Center = _page!.ToPdf(center), Radius = radius });
    }

    /// <summary>A closed CAD polyline with these opposite corners, square to the screen.</summary>
    void AddCadRectangle(ViewPoint corner, ViewPoint opposite)
    {
        if (Math.Abs(opposite.X - corner.X) < 0.5 || Math.Abs(opposite.Y - corner.Y) < 0.5) return; // flat: nothing to draw
        ViewPoint[] corners = [corner, new(opposite.X, corner.Y), opposite, new(corner.X, opposite.Y)];
        AddMarkup(new CadLineMarkup { Points = corners.Select(_page!.ToPdf).ToList(), Closed = true });
    }

    /// <summary>Joins the selected open CAD lines into one polyline, closed if they go all round, in place of them.</summary>
    public void JoinSelectedCadLines()
    {
        var lines = _selection.OfType<CadLineMarkup>().Where(line => !line.Closed).ToList();
        if (CadGeometry.Join(lines, SnapRadius) is not { } joined)
        {
            MeasureReadout?.Invoke("Join: select two or more open CAD lines first (Select tool, click or drag a window)");
            return;
        }
        int index = _markups.FindIndex(lines.Contains);
        _markups.RemoveAll(lines.Contains);
        _markups.Insert(index, joined);
        MarkupsChanged?.Invoke();
        Select([joined]);
        MeasureReadout?.Invoke($"Joined {lines.Count} lines into {(joined.Closed ? "a closed" : "an open")} polyline");
    }

    /// <summary>Breaks the selected CAD polylines into one line per segment, in their place, as one undo step.</summary>
    public void ExplodeSelectedCadLines()
    {
        var exploded = _selection.OfType<CadLineMarkup>().Select(line => (line, pieces: CadGeometry.Explode(line))).Where(item => item.pieces != null).ToList();
        if (exploded.Count == 0)
        {
            MeasureReadout?.Invoke("Explode: select a CAD polyline or rectangle first (Select tool)");
            return;
        }
        foreach (var (line, pieces) in exploded)
        {
            int index = _markups.IndexOf(line);
            _markups.RemoveAt(index);
            _markups.InsertRange(index, pieces!);
        }
        MarkupsChanged?.Invoke();
        Select([.. exploded.SelectMany(item => item.pieces!)]);
        MeasureReadout?.Invoke($"Exploded into {exploded.Sum(item => item.pieces!.Count)} lines");
    }

    /// <summary>Adds an entity made from another one (offset, trim), keeping that one's colour and weight.</summary>
    void AddCad(CadMarkup markup)
    {
        _markups.Add(markup);
        MarkupsChanged?.Invoke();
    }

    /// <summary>The CAD line or circle under the cursor, within snapping reach.</summary>
    CadMarkup? CadEdgeAt(ViewPoint position)
    {
        var point = _page!.ToPdf(position);
        // MinBy over markups (not tuples): null when none is near, where a tuple would throw.
        return CadEdges.Where(edge => CadGeometry.DistanceTo(edge, point) <= SnapRadius).MinBy(edge => CadGeometry.DistanceTo(edge, point));
    }

    /// <summary>The drawing's own line under the cursor (a dashed gridline whole), as a CAD line in the current colour and weight on the layer for new ones, not yet added.</summary>
    CadLineMarkup? PdfLineAt(ViewPoint position) =>
        _snaps?.LineThrough(position, SnapRadius) is var (a, b)
            ? new CadLineMarkup { Points = [_page!.ToPdf(a), _page.ToPdf(b)], Color = CurrentColor, LineWidth = CurrentLineWidth, Layer = NewCadLayer }
            : null;

    // ---- Trim and fillet previews ---------------------------------------------------------------

    /// <summary>The CAD line under the cursor with the trim tool, and the piece a click would cut away (or, extending, add), drawn thin and dashed.</summary>
    (CadMarkup Target, PdfPoint Pick, List<PdfPoint> Piece, bool Adds)? _trimPreview;

    /// <summary>The two lines the fillet tool would change, and how: shown before it is applied.</summary>
    (CadMarkup First, CadMarkup Second, CadGeometry.CornerResult Result)? _cornerPreview;

    /// <summary>The fillet tool's lines, each with where it was clicked: the side kept.</summary>
    (CadMarkup Line, PdfPoint Pick)? _filletFirst, _filletSecond;

    void ShowTrimPreview()
    {
        (CadMarkup Target, PdfPoint Pick, List<PdfPoint> Piece, bool Adds)? preview = null;
        if (_windowStart == null && _page != null && CadEdgeAt(_mousePosition) is { } target)
        {
            var pick = _page.ToPdf(_mousePosition);
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                preview = CadGeometry.TrimmedAway(target, CadEdges, pick) is { } away ? (target, pick, away, false) : null;
            else if (target is CadLineMarkup line && CadGeometry.Extend(target, CadEdges, pick, PageBox) is { } longer)
                preview = (target, pick, CadGeometry.Distance(longer[0], line.Points[0]) > 1e-9 ? [line.Points[0], longer[0]] : [line.Points[^1], longer[^1]], true);
        }
        if (preview is { } now && _trimPreview is { } before
            && now.Target == before.Target && now.Adds == before.Adds && now.Piece.SequenceEqual(before.Piece)) return;
        var redrawn = new[] { _trimPreview?.Target, preview?.Target }.OfType<CadMarkup>().Distinct().ToList();
        _trimPreview = preview;
        RedrawMarkups(redrawn);
    }

    /// <summary>The fillet as it would be: with the second line picked, or else with the line under the cursor.</summary>
    void ShowCornerPreview()
    {
        (CadMarkup First, CadMarkup Second, CadGeometry.CornerResult Result)? preview = null;
        var second = _filletSecond;
        if (second == null && _page != null && CadEdgeAt(_mousePosition) is { } under) second = (under, _page.ToPdf(_mousePosition));
        if (_filletFirst is var (firstLine, firstPick) && second is var (secondLine, secondPick)
            && CadGeometry.Corner(firstLine, firstPick, secondLine, secondPick, FilletDistanceMm / MmPerPoint, FilletChamfer) is { } result)
            preview = (firstLine, secondLine, result);
        if (preview is { } now && _cornerPreview is { } before && now.First == before.First && now.Second == before.Second
            && now.Result.First.SequenceEqual(before.Result.First) && now.Result.Second.SequenceEqual(before.Result.Second)
            && now.Result.Joint?.Points.Count == before.Result.Joint?.Points.Count) return;
        var redrawn = new[] { _cornerPreview?.First, _cornerPreview?.Second, preview?.First, preview?.Second }.OfType<CadMarkup>().Distinct().ToList();
        _cornerPreview = preview;
        RedrawMarkups(redrawn);
    }

    /// <summary>A line the trim or fillet tool is about to change, drawn as it will be; null for any other markup.</summary>
    List<FrameworkElement>? PreviewedShapes(Markup markup)
    {
        if (_trimPreview is var (target, pick, piece, adds) && markup == target)
        {
            var shapes = (adds ? CreateShapes(markup) : (CadGeometry.Trim(target, CadEdges, pick) ?? []).SelectMany(CreateShapes)).ToList();
            shapes.Add(DashedPiece(markup, piece));
            return shapes;
        }
        if (_cornerPreview is var (first, second, result) && (markup == first || markup == second))
        {
            var changed = (CadLineMarkup)markup.CopyMapped(point => point);
            changed.Points = markup == first ? result.First : result.Second;
            var shapes = CreateShapes(changed).ToList();
            if (markup == first && result.Joint is { } joint) shapes.AddRange(CreateShapes(joint));
            return shapes;
        }
        return null;
    }

    /// <summary>A piece of line about to go (or come), thin and dashed in the line's colour.</summary>
    Polyline DashedPiece(Markup markup, List<PdfPoint> piece)
    {
        var dashed = new Polyline
        {
            Stroke = BrushFromHex(markup.Color), StrokeThickness = 1 / _screenUnitsPerPoint, StrokeDashArray = [6, 4], IsHitTestVisible = false,
        };
        foreach (var point in piece) dashed.Points.Add(ToWpfPoint(_page!.ToView(point)));
        return dashed;
    }

    /// <summary>
    /// A click with the fillet tool: the first line, then the second, each on the side to keep. With both picked the corner
    /// shows as it will be, and Enter (or Accept) makes it; the type and distance can still change till then.
    /// </summary>
    void PickFilletLine(ViewPoint position)
    {
        if (CadEdgeAt(position) is not CadLineMarkup line)
        {
            MeasureReadout?.Invoke("Fillet: click a CAD line, on the side to keep");
            return;
        }
        var pick = _page!.ToPdf(position);
        if (_filletFirst is not { } first || _filletSecond != null)
        {
            (_filletFirst, _filletSecond) = ((line, pick), null);
            MeasureReadout?.Invoke("Fillet: click the second line, on the side to keep");
        }
        else if (CadGeometry.Corner(first.Line, first.Pick, line, pick, FilletDistanceMm / MmPerPoint, FilletChamfer) == null)
        {
            MeasureReadout?.Invoke(CornerFailed);
            return;
        }
        else
        {
            _filletSecond = (line, pick);
            MeasureReadout?.Invoke("Fillet: Enter or Accept makes it. Change the type or distance first if needed; Esc drops it");
        }
        _cornerPreview = null;
        Redraw();
        ShowCornerPreview();
    }

    const string CornerFailed = "Fillet: these can't meet at a corner like that (in line, a middle segment, a closed shape with another line, segments of one polyline that don't meet, or too short for the distance)";

    /// <summary>Shows the fillet again after its type or distance changed.</summary>
    public void RefreshFillet()
    {
        if (Tool == MarkupTool.CadFillet) ShowCornerPreview();
    }

    /// <summary>Makes the picked fillet or chamfer, as one undo step. False if the two lines aren't picked yet.</summary>
    public bool ApplyFillet()
    {
        if (_filletFirst is not var (first, firstPick) || _filletSecond is not var (second, secondPick)) return false;
        if (CadGeometry.Corner(first, firstPick, second, secondPick, FilletDistanceMm / MmPerPoint, FilletChamfer) is not { } result)
        {
            MeasureReadout?.Invoke(CornerFailed);
            return true;
        }
        ((CadLineMarkup)first).Points = result.First;
        ((CadLineMarkup)second).Points = result.Second;
        if (result.Joint is { } joint) _markups.Insert(_markups.IndexOf(first) + 1, joint);
        (_filletFirst, _filletSecond, _cornerPreview) = (null, null, null);
        MarkupsChanged?.Invoke();
        MeasureReadout?.Invoke("Fillet: click the first line of the next corner, on the side to keep");
        Redraw();
        return true;
    }

    /// <summary>Cuts the clicked piece of a CAD line or circle back to the nearest crossing lines.</summary>
    void Trim(ViewPoint position)
    {
        _trimPreview = null;
        if (CadEdgeAt(position) is not { } target) return;
        if (TrimAt(target, _page!.ToPdf(position)) == null)
        {
            MeasureReadout?.Invoke("Trim: a closed shape needs two crossing lines to trim between");
            return;
        }
        MarkupsChanged?.Invoke();
    }

    /// <summary>Trims <paramref name="target"/> at <paramref name="pick"/>, putting what is left in its place. Null if it can't be trimmed there.</summary>
    List<CadMarkup>? TrimAt(CadMarkup target, PdfPoint pick)
    {
        if (CadGeometry.Trim(target, CadEdges, pick) is not { } pieces) return null;
        int index = _markups.IndexOf(target);
        _markups.RemoveAt(index);
        _markups.InsertRange(index, pieces);
        _selection.Remove(target);
        return pieces;
    }

    /// <summary>Shift with the trim tool: lengthens the clicked end of a CAD line to the next line, or to the page edge.</summary>
    void Extend(ViewPoint position)
    {
        _trimPreview = null;
        if (CadEdgeAt(position) is not { } target) return;
        if (CadGeometry.Extend(target, CadEdges, _page!.ToPdf(position), PageBox) is not { } points)
        {
            MeasureReadout?.Invoke("Extend: only the ends of open CAD lines extend, and this one points off the page");
            return;
        }
        ((CadLineMarkup)target).Points = points;
        MarkupsChanged?.Invoke();
    }

    /// <summary>The whole page in PDF space.</summary>
    PdfRect PageBox => _page!.ToPdf(new ViewRect(0, 0, _page.ViewWidth, _page.ViewHeight));

    /// <summary>
    /// Trims every CAD line and circle the window's edge crosses, at the crossing: the piece there goes, up to the
    /// nearest lines. With <paramref name="extend"/>, extends each open line's end nearest the crossing instead.
    /// </summary>
    void TrimInWindow(ViewRect window, bool extend)
    {
        var box = _page!.ToPdf(window);
        int changed = 0;
        if (extend)
        {
            foreach (var line in CadEdges.OfType<CadLineMarkup>().ToList())
                if (CadGeometry.Crossings(line, box) is [var at, ..] && CadGeometry.Extend(line, CadEdges, at, PageBox) is { } points)
                {
                    line.Points = points;
                    changed++;
                }
        }
        else
        {
            // What is left of a trimmed line can still cross the edge elsewhere (a line through the window): trimmed in turn.
            var queue = new Queue<CadMarkup>(CadEdges.Where(edge => CadGeometry.Crossings(edge, box).Count > 0));
            for (int guard = 0; queue.Count > 0 && guard < 1000; guard++)
            {
                var target = queue.Dequeue();
                if (CadGeometry.Crossings(target, box) is not [var at, ..] || TrimAt(target, at) is not { } pieces) continue;
                changed++;
                foreach (var piece in pieces.Where(piece => CadGeometry.Crossings(piece, box).Count > 0)) queue.Enqueue(piece);
            }
        }
        if (changed > 0) MarkupsChanged?.Invoke();
        MeasureReadout?.Invoke(changed == 0 ? $"{(extend ? "Extend" : "Trim")}: the window's edge crosses no CAD line it can change"
            : $"{(extend ? "Extended" : "Trimmed")} {changed} line{(changed == 1 ? "" : "s")}");
    }

    /// <summary>The pick cursor: a small open square, for the tools that pick lines (trim, offset).</summary>
    static readonly Cursor PickboxCursor = CreatePickboxCursor();

    static Cursor CreatePickboxCursor()
    {
        const int Size = 32, Middle = 16, Half = 2;
        var pixels = new byte[Size * Size * 4]; // BGRA, bottom row first as a .cur keeps them
        for (int y = Middle - Half - 1; y <= Middle + Half + 1; y++)
            for (int x = Middle - Half - 1; x <= Middle + Half + 1; x++)
            {
                int ring = Math.Max(Math.Abs(x - Middle), Math.Abs(y - Middle));
                if (ring < Half) continue; // open inside, so the line picked shows through
                int at = ((Size - 1 - y) * Size + x) * 4;
                byte shade = ring == Half ? (byte)0 : (byte)255; // black, edged in white outside so it shows on dark lines too
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = (shade, shade, shade, 255);
            }
        return CursorFromPixels(pixels, Middle, Middle);
    }

    // Drawing tools show a crosshair with the tool's own tool bar icon beside it, so it's plain which tool is on;
    // Shift in the Select tool shows the arrow with + or -, for what a click does to the selection.
    static readonly Geometry Crosshair = Geometry.Parse("M7.5,0 V15 M0,7.5 H15");
    static readonly Geometry Arrow = Geometry.Parse("M1.5,1.5 V17 L5,13.5 L8,20 L10.5,19 L7.5,12.5 H12.5 Z");
    const int CrosshairHot = 7, ArrowHot = 1;
    static readonly Cursor PenCursor = CreateCursor(CrosshairHot, (Crosshair, null), (Glyph(""), Brushes.Black));
    static readonly Cursor HighlightCursor = CreateCursor(CrosshairHot, (Crosshair, null), (Glyph(""), Brushes.Black));
    static readonly Cursor MeasureCursor = CreateCursor(CrosshairHot, (Crosshair, null), (Glyph(""), Brushes.Black));
    static readonly Cursor CloudCursor = CreateCursor(CrosshairHot, (Crosshair, null), (ToolBarIcon( // the tool bar's IconCloud
        "M15.54,12.3 A2.76,2.76 0 1 1 12.3,15.54 A2.76,2.76 0 1 1 7.7,15.54 A2.76,2.76 0 1 1 4.46,12.3 A2.76,2.76 0 1 1 4.46,7.7 A2.76,2.76 0 1 1 7.7,4.46 A2.76,2.76 0 1 1 12.3,4.46 A2.76,2.76 0 1 1 15.54,7.7 A2.76,2.76 0 1 1 15.54,12.3 Z"), null));
    static readonly Cursor TagCursor = CreateCursor(CrosshairHot, (Crosshair, null), // the tool bar's IconLabel, IconTagLeader and IconTagArrow
        (ToolBarIcon("M1.5,1.5 H9.5 V6.5 H1.5 Z M7,7 L15.7,15.7"), null), (ToolBarIcon("M18,18 V14 L14,18 Z"), Brushes.Black));
    static readonly Cursor AddToSelectionCursor = CreateCursor(ArrowHot, (Arrow, Brushes.White), (Glyph(""), Brushes.Black));
    static readonly Cursor RemoveFromSelectionCursor = CreateCursor(ArrowHot, (Arrow, Brushes.White), (Glyph(""), Brushes.Black));

    static Geometry Moved(Geometry shape, double x, double y)
    {
        var moved = shape.Clone();
        moved.Transform = new TranslateTransform(x, y);
        return moved;
    }

    /// <summary>A tool bar icon (drawn in a 20 x 20 box), in the bottom-right of the cursor.</summary>
    static Geometry ToolBarIcon(string data) => Moved(Geometry.Parse(data), 12, 12);

    /// <summary>An icon font glyph, centred in the bottom-right quarter of the cursor.</summary>
    static Geometry Glyph(string glyph)
    {
        var shape = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), 15, Brushes.Black, 1).BuildGeometry(new Point());
        var bounds = shape.Bounds;
        return Moved(shape, 23 - bounds.X - bounds.Width / 2, 23 - bounds.Y - bounds.Height / 2);
    }

    /// <summary>
    /// A cursor of black lines (fill null) and shapes (fill black), edged in white so they show on dark lines too,
    /// and white shapes outlined in black like the usual arrow.
    /// </summary>
    static Cursor CreateCursor(int hot, params (Geometry Shape, Brush? Fill)[] parts)
    {
        const int Size = 32;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            // Round joins, as the tool bar icons have: the cloud's sharp corners would spike out with mitred ones.
            var (halo, ink) = (new Pen(Brushes.White, 3) { LineJoin = PenLineJoin.Round }, new Pen(Brushes.Black, 1) { LineJoin = PenLineJoin.Round });
            foreach (var (shape, fill) in parts) if (fill != Brushes.White) drawing.DrawGeometry(null, halo, shape);
            foreach (var (shape, fill) in parts) drawing.DrawGeometry(fill, fill == Brushes.Black ? null : ink, shape);
        }
        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var rows = new byte[Size * Size * 4];
        new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0).CopyPixels(rows, Size * 4, 0); // a .cur wants straight alpha
        var pixels = new byte[rows.Length];
        for (int y = 0; y < Size; y++) Array.Copy(rows, y * Size * 4, pixels, (Size - 1 - y) * Size * 4, Size * 4); // a .cur keeps the bottom row first
        return CursorFromPixels(pixels, hot, hot);
    }

    /// <summary>A cursor from 32 x 32 BGRA pixels, bottom row first, with the hot spot at (x, y) from the top left.</summary>
    static Cursor CursorFromPixels(byte[] pixels, int hotX, int hotY)
    {
        const int Size = 32;
        using var file = new System.IO.MemoryStream();
        using (var writer = new System.IO.BinaryWriter(file, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            int andMask = Size * Size / 8;
            writer.Write((short)0); writer.Write((short)2); writer.Write((short)1); // a cursor file with one image
            writer.Write((byte)Size); writer.Write((byte)Size); writer.Write((short)0);
            writer.Write((short)hotX); writer.Write((short)hotY);
            writer.Write(40 + pixels.Length + andMask); writer.Write(22);
            writer.Write(40); writer.Write(Size); writer.Write(Size * 2); writer.Write((short)1); writer.Write((short)32); // the bitmap header: height counts the mask too
            writer.Write(0); writer.Write(pixels.Length + andMask); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            writer.Write(pixels);
            writer.Write(new byte[andMask]); // the alpha above decides what shows
        }
        file.Position = 0;
        return new Cursor(file);
    }

    void FinishMeasure(bool closed)
    {
        var points = _measurePoints.ToList();
        _measurePoints.Clear();
        if (points.Count < (closed ? 3 : 2)) return;
        var measure = new MeasureMarkup
        {
            Kind = closed ? MeasureKind.Area : points.Count == 2 ? MeasureKind.Distance : MeasureKind.Length,
            Points = points.Select(_page!.ToPdf).ToList(),
            MmPerPoint = MmPerPoint,
            Color = CurrentColor,
            LineWidth = CurrentLineWidth,
            Font = CurrentFont,
        };
        _measures.Add(measure);
        MeasureReadout?.Invoke($"{measure.Kind}: {measure.ValueText}");
    }

    /// <summary>Distance or length so far, up to the cursor; and the area if it were closed now.</summary>
    void ShowMeasureReadout()
    {
        if (_page == null) return;
        var points = _measurePoints.Append(_mousePosition).Select(_page.ToPdf).ToList();
        var length = new MeasureMarkup { Kind = MeasureKind.Length, Points = points, MmPerPoint = MmPerPoint };
        string text = $"{(points.Count == 2 ? "Distance" : "Length")}: {length.ValueText}";
        if (points.Count >= 3) text += $"   Area if closed: {new MeasureMarkup { Kind = MeasureKind.Area, Points = points, MmPerPoint = MmPerPoint }.ValueText}";
        MeasureReadout?.Invoke(text);
    }

    // ---- Selecting page text ----------------------------------------------------------------

    /// <summary>How close a click must be to a character to start selecting, in points.</summary>
    const double TextHitTolerance = 4;

    void StartTextSelection(ViewPoint position, int clickCount)
    {
        if (_pageText == null) return;
        int index = _pageText.CharacterAt(position, TextHitTolerance);
        if (index < 0)
        {
            ClearTextSelection();
            return;
        }
        if (clickCount == 2)
        {
            _textSelection = _pageText.WordAt(index);
            return;
        }
        _textSelection = (index, index);
        _isSelectingText = true;
        CaptureMouse();
    }

    void ClearTextSelection()
    {
        _textSelection = null;
        _isSelectingText = false;
    }

    void CopySelectedText()
    {
        if (SelectedText is not { Length: > 0 } text) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another app has the clipboard open. Rare and harmless: the user can copy again.
        }
    }

    /// <summary>Turns each line of the selection into a highlighter stroke, all as one undo step.</summary>
    void HighlightSelection()
    {
        if (_page == null || _pageText == null || _textSelection is not var (start, end)) return;
        foreach (var line in _pageText.LineRects(start, end)) _markups.Add(AssistantTools.Highlight(line, _page));
        ClearTextSelection();
        MarkupsChanged?.Invoke();
        Redraw();
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (_matchSource != null)
        {
            EndMatchProperties(); // right-click ends matching, as Esc does
            e.Handled = true;
            return;
        }
        if (_cadPoints.Count > 0 && Tool is MarkupTool.CadLine or MarkupTool.CadPolyline)
        {
            FinishCadLine(); // right-click ends the line
            e.Handled = true;
            return;
        }
        if (Tool == MarkupTool.Select && SelectedSheet == null)
        {
            var click = ToViewPoint(e.GetPosition(this));
            var source = TagNear(e.OriginalSource, click);
            if (source is Markup clicked && !_selection.Contains(clicked)) Select([clicked]);
            if (SelectedMarkup == null) return;
            var properties = new MenuItem { Header = "Properties", InputGestureText = "Alt+Enter" };
            properties.Click += (_, _) => PropertiesRequested?.Invoke();
            var menu = new ContextMenu { Items = { properties }, PlacementTarget = this };
            if (SelectedMarkup is { } labelled && labelled is ILeadered && LabelBox(labelled) is { } labelBox)
            {
                // On a leader (or the edited one's grip): delete that leader. Elsewhere: add one, from the box point nearest the click.
                // A callout's leader to its area stays: on it, add one too.
                int? onLeader = source is Grip clickedGrip && LabelGrip(clickedGrip) is BreakGrip or TipGrip && _leaderEditing == labelled ? _leaderIndex : LeaderAt(labelled, click);
                bool deletes = onLeader >= FirstOwnLeader(labelled);
                var item = new MenuItem { Header = deletes ? "Delete leader" : "Add leader" };
                item.Click += (_, _) =>
                {
                    if (deletes) RemoveLeader(labelled, onLeader!.Value);
                    else AddLeader(labelled, LabelGeometry.NearestBoxPoint(labelBox, click, LabelGeometry.Rotation(labelled)));
                };
                menu.Items.Add(item);
            }
            if (_selection.Count == 1 && StyleMatch.CanMatch(SelectedMarkup))
            {
                var match = new MenuItem { Header = "Match properties" };
                match.Click += (_, _) => StartMatchProperties();
                menu.Items.Add(match);
            }
            if (CanSaveToPalette?.Invoke(SelectedMarkup) == true)
            {
                var save = new MenuItem { Header = "Save to tool palette…" };
                save.Click += (_, _) => SaveToPaletteRequested?.Invoke();
                menu.Items.Add(save);
            }
            menu.IsOpen = true;
            e.Handled = true;
            return;
        }
        if (Tool != MarkupTool.SelectText || SelectedText is not { Length: > 0 }) return;
        var copy = new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" };
        copy.Click += (_, _) => CopySelectedText();
        var highlight = new MenuItem { Header = "Highlight selection" };
        highlight.Click += (_, _) => HighlightSelection();
        new ContextMenu { Items = { copy, highlight }, PlacementTarget = this, IsOpen = true };
        e.Handled = true;
    }

    // ---- Text editing -------------------------------------------------------------------------

    /// <summary>
    /// Opens the on-canvas text box. <paramref name="onCommit"/> gets the typed text (trimmed, possibly empty) on Enter or click-away, not on Esc.
    /// With a <paramref name="preview"/> markup, that markup is drawn with the text as it is typed, so the text shows as it will
    /// on the sheet; the box itself is see-through, only its caret and selection show. <paramref name="position"/> is where
    /// the text starts (inside a callout's border).
    /// </summary>
    void OpenTextEditor(ViewPoint position, double fontSize, string color, string? font, string initialText, Action<string> onCommit, double? wrapWidth = null, Markup? preview = null, bool singleLine = false)
    {
        _onTextCommitted = onCommit;
        _markupBeingTyped = preview;
        var brush = BrushFromHex(color);
        _textEditor = new TextBox
        {
            Template = BareTextBoxTemplate, // no frame, background or padding: the text sits where the markup's text will
            Padding = new Thickness(0), // the theme's padding would put the caret to the right of the letters drawn
            MinHeight = 0,
            FocusVisualStyle = null,
            Background = Brushes.Transparent,
            TextWrapping = wrapWidth == null ? TextWrapping.NoWrap : TextWrapping.Wrap,
            FontFamily = font == null ? LabelFont : new FontFamily(font),
            FontSize = fontSize,
            AcceptsReturn = !singleLine,
            Foreground = preview == null ? brush : Brushes.Transparent, // the preview draws the letters
            CaretBrush = brush,
            Text = initialText,
        };
        TextBlock.SetLineHeight(_textEditor, fontSize * TextLayout.LineHeightPerFontSize); // lines as far apart as the label's
        TextBlock.SetLineStackingStrategy(_textEditor, LineStackingStrategy.BlockLineHeight);
        if (wrapWidth is { } width) _textEditor.Width = width + 2 * TextBoxTextMargin; // wraps where the added text will
        if (preview != null && StyleMatch.AlignOf(preview) is { } align and not TextAlign.Left) // the caret where the centred or right-aligned letters go
            _textEditor.TextAlignment = align == TextAlign.Center ? TextAlignment.Center : TextAlignment.Right;
        if (preview != null)
        {
            void ShowText()
            {
                string text = _textEditor!.Text.Replace("\r\n", "\n");
                KeepKneeSquared(preview, () => SetText(preview, wrapWidth is { } wrap ? TextLayout.Wrap(text, fontSize, wrap, font) : text)); // as it will be when done
                SetTop(_textEditor, position.Y + TextDrop(preview)); // the caret on the lines, lower in the box as they sit lower
                RedrawOverlay();
            }
            ShowText();
            _textEditor.TextChanged += (_, _) => { if (_textEditor != null) ShowText(); };
        }
        _textEditor.PreviewKeyDown += OnTextEditorKeyDown;
        _textEditor.LostKeyboardFocus += (_, _) => CommitTextEditor();
        SetLeft(_textEditor, position.X - TextBoxTextMargin);
        SetTop(_textEditor, position.Y + (preview == null ? 0 : TextDrop(preview)));
        SetZIndex(_textEditor, 1); // markups are redrawn after it, but must not cover it
        Children.Add(_textEditor);
        Dispatcher.BeginInvoke(() =>
        {
            if (_textEditor == null) return;
            _textEditor.Focus();
            _textEditor.CaretIndex = _textEditor.Text.Length;
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>The space WPF keeps left and right of a text box's text, for the caret.</summary>
    const double TextBoxTextMargin = 2;

    static readonly ControlTemplate BareTextBoxTemplate = CreateBareTextBoxTemplate();

    static ControlTemplate CreateBareTextBoxTemplate()
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        host.SetValue(FocusableProperty, false);
        host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        host.SetValue(ScrollViewer.PaddingProperty, new Thickness(0));
        var template = new ControlTemplate(typeof(TextBox)) { VisualTree = host };
        template.Seal();
        return template;
    }

    /// <summary>How far below the top of its box a text's or callout's lines start (see <see cref="LabelGeometry.TextDrop(TextMarkup, PageGeometry)"/>).</summary>
    double TextDrop(Markup markup) => markup switch
    {
        TextMarkup text => LabelGeometry.TextDrop(text, _page!),
        CloudMarkup { TextPosition: not null } cloud => LabelGeometry.TextDrop(cloud, _page!),
        _ => 0,
    };

    static void SetText(Markup markup, string text)
    {
        switch (markup)
        {
            case TextMarkup label: label.Text = text; break;
            case CloudMarkup cloud: cloud.Text = text; break;
        }
    }

    Action<string> AddIfNotEmpty(Func<string, Markup> createMarkup) => text =>
    {
        if (text.Length > 0) AddMarkup(createMarkup(text));
    };

    /// <summary>Text as stored: trimmed, with \n line breaks (the text box gives \r\n; files may hold \r).</summary>
    static string NormalizeText(string text) => text.Trim().Replace("\r\n", "\n").Replace('\r', '\n');

    void OnTextEditorKeyDown(object sender, KeyEventArgs e)
    {
        // Esc finishes the text, as a click away does; Enter is a new line, except in a single-line box (a dimension's value).
        if (e.Key == Key.Escape || (e.Key == Key.Enter && _textEditor is { AcceptsReturn: false }))
        {
            CommitTextEditor();
            e.Handled = true;
        }
    }

    void CommitTextEditor()
    {
        if (_textEditor == null) return;
        var editor = _textEditor;
        _textEditor = null; // set before removing: removing fires LostKeyboardFocus, which calls back in here
        if (Children.IndexOf(editor) < _overlayStart) _overlayStart--;
        Children.Remove(editor);

        _markupBeingTyped = null; // added by the commit below, or dropped (Esc)
        _textFrame = null;
        var onCommit = _onTextCommitted;
        _onTextCommitted = null;
        _editingMarkup = null;
        onCommit?.Invoke(NormalizeText(editor.Text));
        Redraw();
    }

    // ---- Drawing ------------------------------------------------------------------------------

    // Children are the markups' shapes, then from here on the overlay: grips, selected page text and what is being drawn.
    // A mouse move redraws only the overlay (and the markups being dragged): rebuilding hundreds of markups each move lags.
    int _overlayStart;

    /// <summary>Draws everything again from the markup list.</summary>
    void Redraw()
    {
        for (int i = Children.Count - 1; i >= 0; i--)
            if (Children[i] != _textEditor) Children.RemoveAt(i);
        _overlayStart = Children.Count;
        if (_page == null) return;
        var editing = SelectedSheet;
        foreach (var markup in VisibleMarkups.Where(markup => markup != editing).OrderBy(Markup.StackingBand))
            AddShapes(markup);
        if (editing != null) // the sheet being edited on top, the rest washed out under it
        {
            Children.Insert(_overlayStart++, new Rectangle { Width = _page.ViewWidth, Height = _page.ViewHeight, Fill = SheetEditWash, IsHitTestVisible = false });
            AddShapes(editing);
        }
        foreach (var measure in _measures) AddShapes(measure);
        DrawOverlay();
    }

    /// <summary>Redraws the overlay only, for a change that leaves the markups as they are.</summary>
    void RedrawOverlay()
    {
        for (int i = Children.Count - 1; i >= _overlayStart; i--)
            if (Children[i] != _textEditor) Children.RemoveAt(i);
        if (_page != null) DrawOverlay();
    }

    /// <summary>Redraws these markups (the ones being dragged) and the overlay. They come on top of the rest until the next full redraw.</summary>
    void RedrawMarkups(IReadOnlyList<Markup> markups)
    {
        var redrawn = markups.ToHashSet();
        for (int i = _overlayStart - 1; i >= 0; i--)
            if (Children[i] is FrameworkElement { Tag: Markup markup } && redrawn.Contains(markup))
            {
                Children.RemoveAt(i);
                _overlayStart--;
            }
        foreach (var markup in markups) AddShapes(markup);
        RedrawOverlay();
    }

    /// <summary>Adds a markup's shapes after the other markups, under the overlay.</summary>
    void AddShapes(Markup markup)
    {
        if (markup == _editingMarkup) // the text box stands in for it
        {
            // The page image still shows a file markup as the file draws it: covered, so the old text doesn't show through the new.
            if (markup.IsUnchangedFromFile && markup.FileBounds is { } fileBounds && _page!.ToView(fileBounds) is var area)
            {
                var cover = new Rectangle { Width = area.Width, Height = area.Height, Fill = Brushes.White, IsHitTestVisible = false };
                SetLeft(cover, area.Left);
                SetTop(cover, area.Top);
                Children.Insert(_overlayStart++, cover);
            }
            return;
        }
        bool selected = _selection.Contains(markup) || markup == _offsetSource || markup == _filletFirst?.Line;
        if (selected) AddSelectionOutline(markup);
        foreach (var element in PreviewedShapes(markup) ?? CreateShapes(markup))
        {
            element.Tag = markup; // lets the Select tool find the markup that was clicked
            if (selected && element is not (Image or Shape)) element.Effect = markup == _hoveredSelection ? _hoverGlow : _selectionGlow; // shapes have the outline; a glow on a whole sheet's image is slow
            Children.Insert(_overlayStart++, element);
        }
    }

    static readonly Brush SelectionBrush = CreateFrozenBrush(Color.FromRgb(0x1A, 0x73, 0xE8));
    static readonly Brush SelectionHaloBrush = CreateFrozenBrush(Color.FromArgb(0x80, 0x1A, 0x73, 0xE8));

    static bool IsSelectionOutline(UIElement element) => element is Shape { Stroke: var stroke } && (stroke == SelectionBrush || stroke == SelectionHaloBrush);

    /// <summary>
    /// A crisp blue outline round a selected markup's shapes: one screen pixel of solid blue either side, then one of half-see-through
    /// blue. Blue copies under the shapes, wider by those pixels.
    /// </summary>
    void AddSelectionOutline(Markup markup)
    {
        double grow = markup == _hoveredSelection ? HoverGrowth : 1;
        AddSelectionOutline(markup, 2 * grow, SelectionHaloBrush); // under the solid pixel, so only its outer pixel shows
        AddSelectionOutline(markup, grow, SelectionBrush);
    }

    void AddSelectionOutline(Markup markup, double screenPixels, Brush brush)
    {
        double extra = 2 * screenPixels / _screenUnitsPerPoint;
        foreach (var shape in CreateShapes(markup).OfType<Shape>())
        {
            shape.Tag = markup; // so RedrawMarkups removes it with the markup
            shape.IsHitTestVisible = false;
            shape.Stroke = brush;
            shape.Fill = null;
            shape.Opacity = 1;
            shape.Effect = null;
            shape.StrokeDashArray = null;
            shape.StrokeStartLineCap = shape.StrokeEndLineCap = PenLineCap.Round;
            shape.StrokeLineJoin = PenLineJoin.Round;
            shape.StrokeThickness += extra;
            if (shape is Rectangle or Ellipse) // their stroke lies inside their bounds: grow them, so the outline shows outside too
            {
                shape.Width += extra;
                shape.Height += extra;
                SetLeft(shape, GetLeft(shape) - extra / 2);
                SetTop(shape, GetTop(shape) - extra / 2);
            }
            Children.Insert(_overlayStart++, shape);
        }
    }

    void DrawOverlay()
    {
        if (_textFrame is { } frame && _markupBeingTyped is TextMarkup typing)
        {
            // The dragged box, dotted grey: as wide as dragged, and taller once the text runs past its bottom.
            double textHeight = TextLayout.Lines(typing.Text).Length * typing.FontSize * TextLayout.LineHeightPerFontSize;
            Children.Add(CreateDottedFrame(frame with { Bottom = Math.Max(frame.Bottom, frame.Top + textHeight) }));
        }
        if (SelectedMarkup is { } labelled && labelled != _editingMarkup && LabelBox(labelled) is { } labelBox)
        {
            Children.Add(Turned(CreateDottedFrame(labelBox), LabelGeometry.Rotation(labelled))); // a text's or callout's box, shown or not
            Children.Add(CreateCentreMark(LabelGeometry.Centre(labelBox, LabelGeometry.Rotation(labelled)))); // its middle, which snaps when it is dragged
        }
        if (SelectedMarkup is { } selected && selected != _editingMarkup)
            foreach (var (point, index) in GripPoints(selected)) Children.Add(CreateGrip(point, new Grip(selected, index)));
        if (_pageText != null && _textSelection is (int start, int end))
            foreach (var line in _pageText.LineRects(start, end)) Children.Add(CreateTextSelectionRect(line));
        int firstPreview = Children.Count;
        if (_lengthPicks is { } lengthPicks) DrawLengthPick(lengthPicks); // instead of the paused command's preview
        else DrawInProgress();
        for (int i = firstPreview; i < Children.Count; i++) Children[i].IsHitTestVisible = false; // clicks go to the canvas, not the preview
    }

    void DrawLengthPick(List<ViewPoint> picks)
    {
        if (_snapMarker is { } marker) Children.Add(CreateSnapMarker(marker));
        if (picks.Count == 0) return;
        Children.Add(new Line { X1 = picks[0].X, Y1 = picks[0].Y, X2 = _mousePosition.X, Y2 = _mousePosition.Y, Stroke = Brushes.DodgerBlue, StrokeThickness = 1.5 / _screenUnitsPerPoint, StrokeDashArray = [4, 3] });
        Children.Add(CreateSnapMarker(new SnapPoint(picks[0], SnapKind.Intersection)));
        MeasureReadout?.Invoke($"Length: {DrawingScale.FormatLength(CloudGeometry.Distance(picks[0], _mousePosition) * MmPerPoint)}: click the second point, Esc cancels");
    }

    static readonly Brush TextSelectionBrush = CreateFrozenBrush(Color.FromArgb(90, 0x1E, 0x88, 0xE5));
    static readonly Brush CrossingWindowBrush = CreateFrozenBrush(Color.FromArgb(90, 0x43, 0xA0, 0x47));
    static readonly Brush SheetEditWash = CreateFrozenBrush(Color.FromArgb(150, 255, 255, 255));

    static Brush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    static Rectangle CreateTextSelectionRect(ViewRect line)
    {
        var rect = new Rectangle { Width = line.Width, Height = line.Height, Fill = TextSelectionBrush, IsHitTestVisible = false };
        SetLeft(rect, line.Left);
        SetTop(rect, line.Top);
        return rect;
    }

    /// <summary>The element turned <paramref name="degrees"/> anticlockwise as seen about its top-left corner, as a turned text box is.</summary>
    static T Turned<T>(T element, double degrees) where T : UIElement
    {
        if (degrees != 0) element.RenderTransform = new RotateTransform(-degrees);
        return element;
    }

    /// <summary>A small grey cross on a selected text box's middle.</summary>
    Polyline CreateCentreMark(ViewPoint centre)
    {
        double half = GripSize * 0.75 / _screenUnitsPerPoint;
        var (x, y) = (centre.X, centre.Y);
        return new Polyline
        {
            Points = [new(x - half, y), new(x + half, y), new(x, y), new(x, y - half), new(x, y + half)],
            Stroke = Brushes.Gray, StrokeThickness = 1 / _screenUnitsPerPoint, IsHitTestVisible = false,
        };
    }

    Rectangle CreateDottedFrame(ViewRect frame)
    {
        var outline = new Rectangle
        {
            Width = frame.Width, Height = frame.Height, Stroke = Brushes.Gray,
            StrokeThickness = 1 / _screenUnitsPerPoint, StrokeDashArray = [4, 4], IsHitTestVisible = false,
        };
        SetLeft(outline, frame.Left);
        SetTop(outline, frame.Top);
        return outline;
    }

    /// <summary>A grip grows a little under the mouse, so it is clear which one a click picks.</summary>
    static readonly Style GripStyle = CreateGripStyle();

    static Style CreateGripStyle()
    {
        var style = new Style(typeof(Rectangle));
        style.Setters.Add(new Setter(RenderTransformOriginProperty, new Point(0.5, 0.5)));
        var grown = new ScaleTransform(1.4, 1.4);
        grown.Freeze();
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(RenderTransformProperty, grown));
        style.Triggers.Add(hover);
        style.Seal();
        return style;
    }

    Rectangle CreateGrip(ViewPoint center, Grip grip)
    {
        double size = GripSize / _screenUnitsPerPoint;
        int labelGrip = LabelGrip(grip);
        bool onLabel = labelGrip >= 0;
        // A text box's points a leader could start at but doesn't are hollow; the one it starts at is filled like any grip.
        int? boxPoint = onLabel && labelGrip < BreakGrip ? labelGrip : null;
        // None filled while no leader is being edited: any can start another leader.
        int? leaderStart = EditingAreaLeader(grip.Markup) && grip.Markup is CloudMarkup area
            ? area.LeaderStart ?? LabelGeometry.NearestBoxPoint(LabelGeometry.TagBox(area, _page!), LeaderOf(area)[0], area.TagRotation)
            : EditedLeader(grip.Markup)?.Start;
        bool freePoint = boxPoint != null && boxPoint != leaderStart;
        var square = new Rectangle
        {
            Width = size,
            Height = size,
            RadiusX = labelGrip == RotateGrip ? size / 2 : 0, // round: it turns rather than moves
            RadiusY = labelGrip == RotateGrip ? size / 2 : 0,
            Fill = freePoint ? Brushes.White : Brushes.DodgerBlue,
            Stroke = Brushes.DodgerBlue,
            StrokeThickness = 1 / _screenUnitsPerPoint,
            // Resize grips show a resize arrow: a sheet's corners (top left, bottom right), a text box's and a circle's radius grip on its right.
            Cursor = grip switch
            {
                { Markup: PlacedSheetMarkup } => Cursors.SizeNWSE,
                _ when onLabel && labelGrip == ResizeGrip => Cursors.SizeNWSE,
                _ when onLabel && labelGrip == RotateGrip => Cursors.Hand,
                { Markup: CadCircleMarkup, Index: 1 } => Cursors.SizeWE,
                _ => Cursors.Arrow, // a grip is picked, as a markup is: the move cross is for dragging a whole markup
            },
            Style = GripStyle,
            Tag = grip,
            ToolTip = grip.Markup switch
            {
                _ when onLabel => labelGrip switch
                {
                    ResizeGrip => "Drag to resize the box: the text wraps to its new width",
                    RotateGrip => "Drag to turn the text about its middle. Shift: 15° steps. Ctrl: turn a copy",
                    TipGrip when EditingAreaLeader(grip.Markup) => "Drag to move where the leader meets the area",
                    TipGrip => "Drag to move the end of the leader",
                    BreakGrip => "Drag to bend the leader here. Ctrl+click straightens it",
                    _ when _leaderEditing != grip.Markup => "Drag out to add a leader from this point",
                    _ => "Drag to start the leader from another point of the box",
                },
                CloudMarkup { Shape: AreaShape.Polygon } => "Drag to move this corner. Ctrl+click removes it",
                _ => null,
            },
        };
        SetLeft(square, center.X - size / 2);
        SetTop(square, center.Y - size / 2);
        return square;
    }

    IEnumerable<FrameworkElement> CreateShapes(Markup markup)
    {
        if (markup is not CadMarkup && markup.IsUnchangedFromFile && markup.FileBounds is { } fileBounds) // CAD is always drawn here, for the layer switch
        {
            // The page image already shows this markup as the file draws it (another viewer's wrapping, fills, fonts...).
            // Only an invisible click target goes here, outlined while selected.
            var area = _page!.ToView(fileBounds);
            if (markup is PlacedSheetMarkup)
            {
                foreach (var edge in CreateSheetFrame(area)) yield return edge;
                yield break;
            }
            var clickTarget = new Rectangle
            {
                Width = area.Width,
                Height = area.Height,
                Fill = Brushes.Transparent,
                Stroke = _selection.Contains(markup) ? Brushes.DodgerBlue : null,
                StrokeDashArray = [4, 2],
            };
            SetLeft(clickTarget, area.Left);
            SetTop(clickTarget, area.Top);
            yield return clickTarget;
            yield break;
        }

        var brush = BrushFromHex(markup.Color);
        if (markup is IFillable { CanFill: true, FillColor: { } fillColor } filled)
        {
            // Under the outline. Hatched or solid, the inside is clickable.
            var fillOutline = filled.FillOutline(_page!);
            var fillBrush = BrushFromHex(fillColor);
            var fillArea = CreateOutline(fillOutline.Select(_page!.ToView).ToList(), AreaLineStyle.None, fillBrush, 0);
            fillArea.Fill = filled.FillPattern == HatchPattern.Solid ? fillBrush : Brushes.Transparent;
            fillArea.Opacity = filled.FillOpacity; // still clickable: opacity doesn't change hit testing
            yield return fillArea;
            if (filled.FillPattern != HatchPattern.Solid)
            {
                var hatchLines = CreateHatchLines(filled.FillStrokes(fillOutline), fillBrush, IFillable.PatternLineWidth);
                hatchLines.Opacity = filled.FillOpacity;
                yield return hatchLines;
            }
        }
        switch (markup)
        {
            case TextMarkup text:
                var frame = LabelGeometry.Frame(text, _page!);
                foreach (var leader in LabelGeometry.Leaders(text, _page!))
                    foreach (var shape in CreateLeader(leader[0], leader[^1], text.Ending, brush, text.LineWidth, leader.Length == 3 ? leader[1] : null)) yield return shape;
                // A solid border is the label's own; dashes, dash-dot and a cloud are drawn round it, turned with it, as saved.
                bool solidBorder = text.Outline is AreaLineStyle.Solid;
                if (text.HasBorder && !solidBorder)
                {
                    var borderLine = LabelGeometry.BorderLine(frame, text.BorderStyle, text.LineWidth).Select(point => LabelGeometry.Turned(point, frame, text.Rotation)).ToList();
                    yield return text.BorderStyle == AreaLineStyle.Cloud ? CreateCloud(borderLine, brush, text.LineWidth) : CreateOutline(borderLine, text.BorderStyle, brush, text.LineWidth);
                }
                yield return Turned(CreateLabel(text.Text, text.FontSize, frame.TopLeft, brush, text.HasBorder, text.LineWidth, text.Font, text.Align, frame, LabelGeometry.AlignWidth(text, _page!),
                    LabelGeometry.TextDrop(text, _page!), strokeBorder: solidBorder), text.Rotation);
                break;

            case CloudMarkup cloud:
                var vertices = cloud.Outline(_page!);
                yield return cloud.Style == AreaLineStyle.Cloud ? CreateCloud(vertices, brush, cloud.LineWidth) : CreateOutline(vertices, cloud.Style, brush, cloud.LineWidth);
                if (cloud.TextPosition is { } tagPosition)
                {
                    var tagTopLeft = _page!.ToView(tagPosition);
                    foreach (var tagLeader in LabelGeometry.CloudLeaders(cloud, _page!, vertices))
                        foreach (var shape in CreateLeader(tagLeader[0], tagLeader[^1], cloud.Ending, brush, cloud.LeaderWidth ?? cloud.LineWidth, tagLeader.Length == 3 ? tagLeader[1] : null)) yield return shape;
                    yield return Turned(CreateLabel(cloud.Text, cloud.FontSize, tagTopLeft, brush, hasBorder: false, cloud.LineWidth, cloud.Font, cloud.Align,
                        LabelGeometry.TagBox(cloud, _page!), LabelGeometry.AlignWidth(cloud, _page!), LabelGeometry.TextDrop(cloud, _page!)), cloud.TagRotation);
                }
                break;

            case HighlightMarkup highlight:
                yield return CreateFreehandStroke(highlight.Points.Select(_page!.ToView), brush, highlight.Thickness, HighlightMarkup.Opacity);
                break;

            case PenMarkup pen:
                yield return CreateFreehandStroke(pen.Points.Select(_page!.ToView), brush, pen.LineWidth, opacity: 1);
                break;

            case LineMarkup line:
            {
                var (start, end) = (_page!.ToView(line.Start), _page.ToView(line.End));
                var middle = new ViewPoint((start.X + end.X) / 2, (start.Y + end.Y) / 2); // each half from the middle out to its own ending, as saved
                var dashes = CloudMarkup.DashLengths(line.Style, line.LineWidth, line.DashMmPerPoint);
                double phase = dashes == null ? 0 : CloudMarkup.DashPhase(dashes, 0);
                foreach (var shape in CreateLeader(middle, start, line.StartEnding, brush, line.LineWidth, dashes: dashes, dashPhase: phase)) yield return shape;
                foreach (var shape in CreateLeader(middle, end, line.Ending, brush, line.LineWidth, dashes: dashes, dashPhase: phase)) yield return shape;
                break;
            }

            case RectangleMarkup rectangle:
                yield return CreateRectangle(ViewRect.Around([_page!.ToView(rectangle.Corner1), _page.ToView(rectangle.Corner2)]),
                    rectangle.HasOutline ? brush : null, rectangle.HasOutline ? rectangle.LineWidth : 0, dashes: null);
                break;

            case MeasureMarkup measure:
                foreach (var shape in CreateMeasureShapes(measure, brush)) yield return shape;
                break;

            case PlacedSheetMarkup sheet:
                var visible = sheet.Visible(_page!);
                if (SheetBitmap(sheet) is { } bitmap)
                {
                    var placed = sheet.Placed(_page!);
                    var image = new Image
                    {
                        Source = bitmap, Width = placed.Width, Height = placed.Height, Stretch = Stretch.Fill, Opacity = sheet.Opacity,
                        IsHitTestVisible = sheet == SelectedSheet, Cursor = Cursors.SizeAll, // only the sheet being edited takes clicks on its inside
                        Clip = new RectangleGeometry(new Rect(visible.Left - placed.Left, visible.Top - placed.Top, visible.Width, visible.Height)),
                    };
                    SetLeft(image, placed.Left);
                    SetTop(image, placed.Top);
                    yield return image;
                }
                foreach (var edge in CreateSheetFrame(visible)) yield return edge;
                break;

            case CadLineMarkup line:
                var linePoints = new PointCollection(line.Points.Select(point => ToWpfPoint(_page!.ToView(point))));
                Shape path = line.Closed ? new Polygon { Points = linePoints } : new Polyline { Points = linePoints };
                path.Stroke = brush;
                path.StrokeThickness = CadStroke(line);
                var lineDashes = CloudMarkup.DashLengths(line.Style, line.LineWidth, line.DashMmPerPoint);
                path.StrokeDashArray = WpfDashes(lineDashes, path.StrokeThickness);
                if (lineDashes != null && path.StrokeThickness > 0) path.StrokeDashOffset = CloudMarkup.DashPhase(lineDashes, CadGeometry.Size(line)?.Length ?? 0) / path.StrokeThickness;
                path.StrokeLineJoin = PenLineJoin.Round;
                yield return path;
                break;

            case CadCircleMarkup circle:
                var center = _page!.ToView(circle.Center);
                var ring = new Ellipse { Width = 2 * circle.Radius, Height = 2 * circle.Radius, Stroke = brush, StrokeThickness = CadStroke(circle) };
                SetLeft(ring, center.X - circle.Radius);
                SetTop(ring, center.Y - circle.Radius);
                yield return ring;
                break;

            case CadDimensionMarkup dimension:
                var dimensionShape = Dimensioning.Shape(dimension, _page!);
                var strokes = new StreamGeometry();
                using (var context = strokes.Open())
                    foreach (var (from, to) in dimensionShape.Lines)
                    {
                        context.BeginFigure(ToWpfPoint(from), isFilled: false, isClosed: false);
                        context.LineTo(ToWpfPoint(to), isStroked: true, isSmoothJoin: false);
                    }
                strokes.Freeze();
                yield return new Path { Data = strokes, Stroke = brush, StrokeThickness = dimension.LineWidth };
                foreach (var end in new[] { dimensionShape.EndA, dimensionShape.EndB })
                    foreach (var shape in CreateLeader(dimensionShape.Middle, end, dimension.Ending, brush, dimension.LineWidth)) yield return shape;
                var value = new Border
                {
                    Background = Brushes.Transparent, // clickable between the letters too
                    Child = LabelText(dimension.ValueText, dimension.TextSize, brush, dimension.Font),
                    RenderTransform = new RotateTransform(dimensionShape.TextAngle), // about its top-left corner, as in the saved file
                };
                SetLeft(value, dimensionShape.TextTopLeft.X);
                SetTop(value, dimensionShape.TextTopLeft.Y);
                yield return value;
                break;

            case CadHatchMarkup { Pattern: HatchPattern.Solid } solid:
                var fill = CreateOutline(solid.Boundary.Select(_page!.ToView).ToList(), AreaLineStyle.None, brush, 0);
                fill.Fill = brush;
                fill.Opacity = solid.FillOpacity;
                yield return fill;
                break;

            case CadHatchMarkup hatch:
                var lines = CreateHatchLines(CadGeometry.HatchStrokes(hatch), brush, hatch.LineWidth);
                lines.Opacity = hatch.FillOpacity;
                yield return lines;
                yield return CreateOutline(hatch.Boundary.Select(_page!.ToView).ToList(), AreaLineStyle.None, brush, 0); // clickable inside
                break;
        }
    }

    IEnumerable<FrameworkElement> CreateMeasureShapes(MeasureMarkup measure, Brush brush)
    {
        var points = measure.Points.Select(_page!.ToView).ToList();
        Shape outline;
        PointCollection outlinePoints;
        if (measure.Kind == MeasureKind.Area)
        {
            var polygon = new Polygon { Fill = Brushes.Transparent }; // clickable inside; no tint, as in the saved appearance
            (outline, outlinePoints) = (polygon, polygon.Points);
        }
        else
        {
            var polyline = new Polyline();
            (outline, outlinePoints) = (polyline, polyline.Points);
        }
        outline.Stroke = brush;
        outline.StrokeThickness = measure.LineWidth;
        outline.StrokeLineJoin = PenLineJoin.Round;
        // A distance has arrows at both ends: the line stops inside them, so its square ends don't show past the points.
        List<ViewPoint> drawnPoints = measure.Kind == MeasureKind.Distance
            ? [LabelGeometry.ArrowLineEnd(points[1], points[0], measure.LineWidth), LabelGeometry.ArrowLineEnd(points[0], points[1], measure.LineWidth)]
            : points;
        foreach (var point in drawnPoints) outlinePoints.Add(ToWpfPoint(point));
        yield return outline;
        if (measure.Kind == MeasureKind.Distance)
        {
            foreach (var (from, to) in new[] { (points[1], points[0]), (points[0], points[1]) })
            {
                var head = new Polygon { Fill = brush };
                foreach (var corner in LabelGeometry.ArrowHead(from, to, measure.LineWidth)) head.Points.Add(ToWpfPoint(corner));
                yield return head;
            }
        }
        // The same white box and text as the saved appearance.
        var box = measure.LabelBox(_page);
        var label = new Border
        {
            Width = box.Width, Height = box.Height, Background = Brushes.White,
            Padding = new Thickness(MeasureMarkup.LabelPadding, 1, 0, 0),
            Child = LabelText(measure.ValueText, MeasureMarkup.LabelFontSize, brush, measure.Font),
        };
        SetLeft(label, box.Left);
        SetTop(label, box.Top);
        yield return label;
    }


    void DrawInProgress()
    {
        var previewBrush = BrushFromHex(CurrentColor);
        var dashes = new DoubleCollection { 4, 3 };

        if (_cloudVertices.Count > 0)
        {
            var outline = new Polyline { Stroke = previewBrush, StrokeThickness = CurrentLineWidth, StrokeDashArray = dashes };
            foreach (var vertex in _cloudVertices.Append(_mousePosition)) outline.Points.Add(ToWpfPoint(vertex));
            Children.Add(outline);
        }
        if (_freehandStroke != null)
            Children.Add(Tool == MarkupTool.Pen
                ? CreateFreehandStroke(_freehandStroke, previewBrush, CurrentLineWidth, opacity: 1)
                : CreateFreehandStroke(_freehandStroke, previewBrush, HighlightMarkup.DefaultThickness, HighlightMarkup.Opacity));
        if (_markupBeingTyped is { } typing)
        {
            // As it will look, with the leader to where the text is being typed (the label is still empty).
            foreach (var shape in CreateShapes(typing)) Children.Add(shape);
            if (typing is CloudMarkup { Style: AreaLineStyle.None } hidden)
                Children.Add(CreateOutline(hidden.Outline(_page!), AreaLineStyle.Dashed, previewBrush, hidden.LineWidth));
        }
        if (_areaAwaitingTag is { } area)
        {
            var outline = area.Outline(_page!);
            // An area without an outline still shows where it is until its tag is placed.
            Children.Add(area.Style == AreaLineStyle.Cloud ? CreateCloud(outline, previewBrush, CurrentLineWidth)
                : CreateOutline(outline, area.Style == AreaLineStyle.None ? AreaLineStyle.Dashed : area.Style, previewBrush, CurrentLineWidth));
            var (_, onArea) = CloudGeometry.NearestPointOnEdges(outline, _mousePosition);
            Children.Add(new Line { X1 = onArea.X, Y1 = onArea.Y, X2 = _mousePosition.X, Y2 = _mousePosition.Y, Stroke = previewBrush, StrokeThickness = CurrentLineWidth, StrokeDashArray = dashes });
        }
        if (_firstPoint is { } first && Tool is MarkupTool.Rectangle or MarkupTool.Mask or MarkupTool.Text)
            Children.Add(CreateRectangle(ViewRect.Around([first, _mousePosition]), previewBrush, CurrentLineWidth, dashes,
                Tool != MarkupTool.Text && CurrentFill is { } fill ? BrushFromHex(fill) : null));
        if (_firstPoint is { } corner && IsAreaTool)
        {
            var rubberBand = new CloudMarkup { Vertices = [.. AreaCorners(corner, _mousePosition).Select(_page!.ToPdf)], Shape = CurrentShape, Style = AreaLineStyle.Dashed };
            Children.Add(CreateOutline(rubberBand.Outline(_page), AreaLineStyle.Dashed, previewBrush, CurrentLineWidth));
        }
        if (_measurePoints.Count > 0)
        {
            var path = new Polyline { Stroke = previewBrush, StrokeThickness = CurrentLineWidth, StrokeDashArray = dashes };
            foreach (var point in _measurePoints.Append(_mousePosition)) path.Points.Add(ToWpfPoint(point));
            Children.Add(path);
        }
        if (_placing != null && _picks != null)
            foreach (var markup in LineWorkAt(_placing, _mousePosition, _placingTurns, _placingColor))
                foreach (var shape in CreateShapes(markup))
                {
                    shape.IsHitTestVisible = false;
                    Children.Add(shape);
                }
        if (_picks is { } transformPicks && _transform != null) DrawTransformPreview(transformPicks); // a picked mirror line shows before any click
        else if (_picks is { Count: > 0 } picks)
        {
            var ends = picks.Count == 1 ? [picks[0], _mousePosition] : picks;
            if (_pickPreview == PickPreview.Dimension) // calibrating: what was picked, and what it measures now
            {
                var dimension = new MeasureMarkup { Kind = MeasureKind.Distance, Points = ends.Select(_page!.ToPdf).ToList(), MmPerPoint = MmPerPoint };
                foreach (var shape in CreateMeasureShapes(dimension, Brushes.DodgerBlue)) Children.Add(shape);
            }
            else if (_pickPreview == PickPreview.Rectangle)
                Children.Add(CreateRectangle(ViewRect.Around(ends), Brushes.DodgerBlue, 1.5 / _screenUnitsPerPoint, dashes));
            else
            {
                Children.Add(new Line { X1 = ends[0].X, Y1 = ends[0].Y, X2 = ends[^1].X, Y2 = ends[^1].Y, Stroke = Brushes.DodgerBlue, StrokeThickness = 1.5 / _screenUnitsPerPoint, StrokeDashArray = dashes });
                foreach (var point in picks) Children.Add(CreateSnapMarker(new SnapPoint(point, SnapKind.Intersection)));
            }
        }
        if (_cadPoints.Count > 0 && Tool == MarkupTool.CadDimension)
        {
            // The dimension as it will be: to the cursor while picking its end, then its line following the cursor.
            var (end, onLine) = _cadPoints.Count == 1 ? (_mousePosition, _mousePosition) : (_cadPoints[1], _mousePosition);
            if (CloudGeometry.Distance(_cadPoints[0], end) >= 0.5)
                foreach (var shape in CreateShapes(NewDimension(_cadPoints[0], end, onLine))) Children.Add(shape);
        }
        else if (_cadPoints.Count > 0 && Tool == MarkupTool.CadCircle)
        {
            var center = _cadPoints[0];
            double radius = CloudGeometry.Distance(center, _mousePosition);
            Children.Add(CreateSnapMarker(new SnapPoint(center, SnapKind.Intersection))); // an X on the centre
            var circle = new Ellipse { Width = 2 * radius, Height = 2 * radius, Stroke = previewBrush, StrokeThickness = CurrentLineWidth, IsHitTestVisible = false };
            SetLeft(circle, center.X - radius);
            SetTop(circle, center.Y - radius);
            Children.Add(circle);
            Children.Add(new Line { X1 = center.X, Y1 = center.Y, X2 = _mousePosition.X, Y2 = _mousePosition.Y, Stroke = previewBrush, StrokeThickness = CurrentLineWidth, StrokeDashArray = dashes });
        }
        else if (_cadPoints.Count > 0)
        {
            var rubberBand = new Polyline { Stroke = previewBrush, StrokeThickness = CurrentLineWidth };
            bool line = Tool is MarkupTool.CadLine or MarkupTool.CadPolyline;
            var origin = _cadPoints[0];
            var mouse = line ? NextCadLinePoint(_cadPoints[^1], _mousePosition, _typedFirstMm) : OppositeCorner(origin, _mousePosition);
            List<ViewPoint> points = Tool switch
            {
                MarkupTool.CadLine when !CadChain => [origin, mouse],
                MarkupTool.CadRectangle => [origin, new(mouse.X, origin.Y), mouse, new(origin.X, mouse.Y), origin],
                _ => [.. _cadPoints, mouse],
            };
            foreach (var point in points) rubberBand.Points.Add(ToWpfPoint(point));
            Children.Add(rubberBand);
            {
                // The size next to the cursor, blue once typed (then it is fixed and only the direction follows the cursor).
                var label = new TextBlock
                {
                    Text = line ? DrawingScale.FormatLength(CloudGeometry.Distance(_cadPoints[^1], mouse) * MmPerPoint)
                        : $"{DrawingScale.FormatLength(Math.Abs(mouse.X - origin.X) * MmPerPoint)} × {DrawingScale.FormatLength(Math.Abs(mouse.Y - origin.Y) * MmPerPoint)}",
                    FontSize = 12 / _screenUnitsPerPoint, Padding = new Thickness(3 / _screenUnitsPerPoint, 0, 3 / _screenUnitsPerPoint, 0),
                    Foreground = (_typedFirstMm ?? _typedSecondMm) != null ? Brushes.DodgerBlue : Brushes.Black,
                    Background = new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)), IsHitTestVisible = false,
                };
                SetLeft(label, _mousePosition.X + 14 / _screenUnitsPerPoint);
                SetTop(label, _mousePosition.Y + 14 / _screenUnitsPerPoint);
                Children.Add(label);
            }
        }
        if (_offsetSource is { } picked && !_markups.Contains(picked)) // a line of the PDF: glow it, as a picked CAD line glows
            foreach (var shape in CreateShapes(picked))
            {
                shape.Effect = _selectionGlow;
                Children.Add(shape);
            }
        if (_offsetSource is { } source && CadGeometry.Offset(source, OffsetDistanceMm / MmPerPoint, _page!.ToPdf(_mousePosition)) is { } offsetPreview)
            foreach (var shape in CreateShapes(offsetPreview))
            {
                shape.Opacity = 0.5;
                Children.Add(shape);
            }
        if (_snapMarker is { } marker) Children.Add(CreateSnapMarker(marker));
        foreach (var (from, to) in _kneeGuides)
            Children.Add(new Line { X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y, Stroke = SnapBrush, StrokeThickness = 1 / _screenUnitsPerPoint, StrokeDashArray = [4, 3] });
        if (_windowStart is { } windowStart)
        {
            var window = ViewRect.Around([windowStart, _mousePosition]);
            bool crossing = _mousePosition.X < windowStart.X && Tool != MarkupTool.CadTrim; // right to left: dashed green, as it takes what it touches
            var rectangle = new Rectangle
            {
                Width = window.Width, Height = window.Height, Stroke = crossing ? Brushes.ForestGreen : Brushes.DodgerBlue, StrokeThickness = 1 / _screenUnitsPerPoint,
                StrokeDashArray = crossing ? [4, 3] : null, Fill = crossing ? CrossingWindowBrush : TextSelectionBrush,
            };
            SetLeft(rectangle, window.Left);
            SetTop(rectangle, window.Top);
            Children.Add(rectangle);
        }
        if (_firstPoint is { } start && Tool is MarkupTool.Line or MarkupTool.Tag)
        {
            Children.Add(new Line
            {
                X1 = start.X, Y1 = start.Y, X2 = _mousePosition.X, Y2 = _mousePosition.Y,
                Stroke = previewBrush, StrokeThickness = CurrentLineWidth, StrokeDashArray = dashes,
            });
        }
    }

    static readonly Brush SnapBrush = CreateFrozenBrush(Color.FromRgb(0x00, 0xA8, 0x4F));

    /// <summary>The usual CAD symbols: square at an end point, X at an intersection, circle at a centre, diamond at a quadrant, triangle at a midpoint, hourglass on a line, a plus on the grid or a guide.</summary>
    Shape CreateSnapMarker(SnapPoint snap)
    {
        double half = GripSize * 0.75 / _screenUnitsPerPoint;
        var (x, y) = (snap.Point.X, snap.Point.Y);
        Point[] corners = snap.Kind switch
        {
            SnapKind.Endpoint => [new(x - half, y - half), new(x + half, y - half), new(x + half, y + half), new(x - half, y + half), new(x - half, y - half)],
            SnapKind.Intersection => [new(x - half, y - half), new(x + half, y + half), new(x, y), new(x + half, y - half), new(x - half, y + half)],
            SnapKind.Midpoint => [new(x - half, y + half), new(x, y - half), new(x + half, y + half), new(x - half, y + half)],
            SnapKind.Center => [.. Enumerable.Range(0, 17).Select(i => new Point(x + half * Math.Cos(i * Math.PI / 8), y + half * Math.Sin(i * Math.PI / 8)))],
            SnapKind.Quadrant => [new(x, y - half), new(x + half, y), new(x, y + half), new(x - half, y), new(x, y - half)],
            SnapKind.Perpendicular => [new(x - half, y - half), new(x - half, y + half), new(x + half, y + half), new(x, y + half), new(x, y), new(x - half, y)], // ⊾
            SnapKind.Grid => [new(x - half, y), new(x + half, y), new(x, y), new(x, y - half), new(x, y + half)], // +
            _ => [new(x - half, y - half), new(x + half, y - half), new(x - half, y + half), new(x + half, y + half), new(x - half, y - half)],
        };
        var symbol = new Polyline { Stroke = SnapBrush, StrokeThickness = 2 / _screenUnitsPerPoint, IsHitTestVisible = false };
        foreach (var corner in corners) symbol.Points.Add(corner);
        return symbol;
    }

    /// <summary>A label: its text in a box that fits it, or in <paramref name="frame"/> if given (the text stays at its top left).</summary>
    static Border CreateLabel(string text, double fontSize, ViewPoint topLeft, Brush brush, bool hasBorder, double lineWidth, string? font, TextAlign align = TextAlign.Left, ViewRect? frame = null,
        double? alignWidth = null, double drop = 0, bool strokeBorder = true)
    {
        var box = frame ?? LabelGeometry.Box(topLeft, text, fontSize, hasBorder, lineWidth, font);
        var content = LabelText(text, fontSize, brush, font, align, alignWidth);
        content.Margin = new Thickness(0, drop, 0, 0); // lower in a taller box, for middle or bottom alignment
        content.HorizontalAlignment = HorizontalAlignment.Left; // lines up on its widest line (or in a dragged box), as in the file, not on a wider box
        if (alignWidth is { } width && content is TextBlock) content.Width = width;
        content.VerticalAlignment = VerticalAlignment.Top;
        double borderWidth = hasBorder && strokeBorder ? lineWidth : 0; // a border drawn apart from the label still takes its room
        var label = new Border
        {
            // Minimum rather than fixed size: if Arial is wider than the estimate, the box grows instead of cutting the text.
            MinWidth = box.Width,
            MinHeight = box.Height,
            BorderBrush = brush,
            BorderThickness = new Thickness(borderWidth),
            Padding = new Thickness(hasBorder ? LabelGeometry.CalloutPadding + lineWidth - borderWidth : 0),
            Background = Brushes.Transparent, // clickable inside, not just on the letters
            Child = content,
        };
        SetLeft(label, box.Left);
        SetTop(label, box.Top);
        return label;
    }

    /// <summary>
    /// A label's text: Arial as a text block, any other font as the outlines of its letters, the same ones the saved
    /// file fills, so the two match.
    /// </summary>
    static FrameworkElement LabelText(string text, double fontSize, Brush brush, string? font, TextAlign align = TextAlign.Left, double? alignWidth = null) => font == null
        ? new TextBlock
        {
            Text = text,
            FontFamily = LabelFont,
            FontSize = fontSize,
            Foreground = brush,
            LineHeight = fontSize * TextLayout.LineHeightPerFontSize,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = align switch { TextAlign.Right => TextAlignment.Right, TextAlign.Center => TextAlignment.Center, _ => TextAlignment.Left },
        }
        : new Path { Data = SystemFontSource.Letters(font, text, fontSize, align, alignWidth), Fill = brush };

    /// <summary>
    /// A line from <paramref name="from"/> to <paramref name="to"/>, bent at <paramref name="knee"/> if given, ending at
    /// <paramref name="to"/> in a filled arrow, dot or tick if asked.
    /// </summary>
    static IEnumerable<Shape> CreateLeader(ViewPoint from, ViewPoint to, LineEnding ending, Brush brush, double lineWidth, ViewPoint? knee = null, double[]? dashes = null, double dashPhase = 0)
    {
        var start = from;
        if (knee is { } bend) from = bend; // the ending points along the last stretch
        var lineEnd = ending == LineEnding.Arrow ? LabelGeometry.ArrowLineEnd(from, to, lineWidth) : to; // the line's square end stays inside the head
        var line = new Polyline { Stroke = brush, StrokeThickness = lineWidth, StrokeDashArray = WpfDashes(dashes, lineWidth), StrokeDashOffset = lineWidth > 0 ? dashPhase / lineWidth : 0 };
        foreach (var point in knee == null ? new[] { start, lineEnd } : new[] { start, from, lineEnd }) line.Points.Add(ToWpfPoint(point));
        yield return line;
        if (ending == LineEnding.Arrow)
        {
            var arrowHead = new Polygon { Fill = brush };
            foreach (var corner in LabelGeometry.ArrowHead(from, to, lineWidth)) arrowHead.Points.Add(ToWpfPoint(corner));
            yield return arrowHead;
        }
        else if (ending == LineEnding.Dot)
        {
            double radius = LabelGeometry.DotRadius(lineWidth);
            var dot = new Ellipse { Width = 2 * radius, Height = 2 * radius, Fill = brush };
            SetLeft(dot, to.X - radius);
            SetTop(dot, to.Y - radius);
            yield return dot;
        }
        else if (ending == LineEnding.Tick)
        {
            var (a, b) = LabelGeometry.Tick(from, to, lineWidth);
            yield return new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = brush, StrokeThickness = lineWidth };
        }
    }

    /// <summary>A rectangle stroked along <paramref name="middleOfStroke"/>, as in the saved file. Clickable on its outline, and inside if filled.</summary>
    static Rectangle CreateRectangle(ViewRect middleOfStroke, Brush? brush, double lineWidth, DoubleCollection? dashes, Brush? fill = null)
    {
        var outerEdge = middleOfStroke.Inflate(lineWidth / 2);
        var rectangle = new Rectangle { Width = outerEdge.Width, Height = outerEdge.Height, Stroke = brush, StrokeThickness = lineWidth, StrokeDashArray = dashes, Fill = fill };
        SetLeft(rectangle, outerEdge.Left);
        SetTop(rectangle, outerEdge.Top);
        return rectangle;
    }

    // shortcut: WPF has no multiply blending, so on screen black lines under a highlight look slightly faded; the saved PDF multiplies properly.
    static Polyline CreateFreehandStroke(IEnumerable<ViewPoint> points, Brush brush, double thickness, double opacity)
    {
        var stroke = new Polyline
        {
            Stroke = brush,
            StrokeThickness = thickness,
            Opacity = opacity,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
        };
        foreach (var point in points) stroke.Points.Add(ToWpfPoint(point));
        return stroke;
    }

    Path CreateCloud(List<ViewPoint> vertices, Brush brush, double lineWidth)
    {
        var figure = new PathFigure { StartPoint = ToWpfPoint(vertices[0]), IsClosed = true };
        foreach (var arc in CloudGeometry.Arcs(vertices, CloudGeometry.ArcLength(_page!)))
            figure.Segments.Add(new BezierSegment(ToWpfPoint(arc.Control1), ToWpfPoint(arc.Control2), ToWpfPoint(arc.End), true));
        return new Path
        {
            Data = new PathGeometry([figure]),
            Stroke = brush,
            StrokeThickness = lineWidth,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent, // clickable inside the cloud
        };
    }

    /// <summary>A solid, dashed or invisible outline. Clickable inside, like a cloud.</summary>
    Path CreateHatchLines(List<(PdfPoint A, PdfPoint B)> strokes, Brush brush, double lineWidth)
    {
        var lines = new StreamGeometry();
        using (var context = lines.Open())
            foreach (var (from, to) in strokes)
            {
                context.BeginFigure(ToWpfPoint(_page!.ToView(from)), isFilled: false, isClosed: false);
                context.LineTo(ToWpfPoint(_page.ToView(to)), isStroked: true, isSmoothJoin: false);
            }
        lines.Freeze();
        return new Path { Data = lines, Stroke = brush, StrokeThickness = lineWidth };
    }

    static Polygon CreateOutline(List<ViewPoint> corners, AreaLineStyle style, Brush brush, double lineWidth)
    {
        var outline = new Polygon
        {
            Stroke = style == AreaLineStyle.None ? null : brush,
            StrokeThickness = lineWidth,
            StrokeDashArray = WpfDashes(CloudMarkup.DashLengths(style, lineWidth), lineWidth),
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
        };
        foreach (var corner in corners) outline.Points.Add(ToWpfPoint(corner));
        return outline;
    }

    /// <summary>Dash lengths in points as WPF takes them: in stroke thicknesses.</summary>
    static DoubleCollection? WpfDashes(double[]? dashes, double thickness) =>
        dashes == null || thickness <= 0 ? null : new(dashes.Select(dash => dash / thickness));

    static SolidColorBrush BrushFromHex(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    static ViewPoint ToViewPoint(Point point) => new(point.X, point.Y);
    static Point ToWpfPoint(ViewPoint point) => new(point.X, point.Y);
}
