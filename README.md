# PurpleStreamPDF

A small Windows PDF viewer and markup tool for engineering drawings. Open a drawing, mark it up, measure it to
scale, draw on it with simple CAD tools, overlay an old revision to see what changed, and save the markups back
into the PDF as standard annotations that other viewers show too.

![PurpleStreamPDF in light mode with a drawing open: clouds, callouts, hatched fills, measurements and CAD hatching on a sample sheet](img/screenshot.png)

*A made-up sample sheet with one of each kind of markup and a row of steel sections under the plan. The style of new
markups is set along the top, the tools are down the right with the tool palette beside them, and pages, snap and its
settings, zoom and the drawing scale (green once set) are in the status bar.*

![The same sheet in dark mode](img/screenshot-dark.png)

*The same in dark mode (View ▸ Dark mode). The drawing itself stays on white paper.*

## Features

- **Markups**: text, callouts, tags, clouds, pen, highlight, lines, rectangles and masks, in a choice of colour,
  line weight, line ends and text size. Select, move, edit, copy and paste them, also between open documents.
- **Fills**: any closed shape (rectangle, cloud or area, text box, closed CAD polyline or circle) can be
  filled with a colour as hatch, crosshatch, solid or one of the basic ANSI patterns (ANSI31 to ANSI38), at an opacity (100, 75, 50, 25% or one typed in) so the drawing shows through;
  CAD hatches take the opacity too, masks always stay solid. *Company colours* in the fill picker swaps its colours for the company's material
  colours (existing structure, concrete, steel, timber…), read from `company-colours.txt` in
  `%AppData%\PurpleStreamPDF` (written with the defaults the first time; one `#RRGGBB name` per line, edit it to change
  them). *Standard colours* swaps back. No fill and Custom… are always there.
- **Measuring**: set the sheet's scale (pick 1:50, 1:100… or calibrate on a known length), or take it from the
  sheet: a page with no scale set uses the "1:###" written furthest bottom right (NTS is skipped). The scale in the status
  bar is green once set, orange while only read off the sheet (confirm it from its menu), and red when there is none. Then measure
  distances, lengths and areas. Measurements are temporary: they go when you press Esc or pick another tool (use
  the CAD dimension tool for dimensions that stay on the sheet). Points snap to the drawing's line ends, crossings, circle centres, quadrants (the quarter points
  of circles and arcs, due left, right, above and below the centre) and midpoints,
  square off the last point placed (perpendicular), and to the corners, edges, circle centres and quadrants of the
  markups and CAD lines drawn on it. The button next to Snap in the status bar picks which of these are on.
- **Grid and rulers** (View ▸ Grid and rulers, or GD): a grid over the sheet like technical graph paper, dark grey
  lines every 10 mm and light grey every 1 mm on paper, stopping 10 mm in from the sheet's edges, with rulers in mm along
  the top and left of the view. Drag out of a ruler for a guide line; drag its mark on the ruler to move it, right-click
  the ruler to take guides away. Points snap to the grid and the guides when nothing of the drawing or the markups is in
  reach (Snap to grid, next to Snap). Spacing, colours and border are in View ▸ Grid settings. Only on screen: the grid
  and guides are never printed or saved in the PDF.
- **QA checks**: *Check text overlaps* boxes every piece of text on the page that lines, arrows or fills run through;
  *Check spelling* boxes the words that aren't in the dictionary, text in capitals included. *Clear QA markers*
  removes these boxes from the whole document in one go. Their look is set in File ▸ Settings.
- **Placed sheets**: put a page of another PDF, or an image, on the drawing, such as the architect's plan over the
  structure. Its white paper is see-through; set its opacity, draw it all in one colour, clip it to a rectangle, and
  line it up by clicking two grid crossings on it and the same two on the drawing. Ctrl+V pastes a copied image or
  PDF file the same way. It saves in the PDF, so other viewers show it too.
- **Match properties**: select a markup, then click others to give them its style: line to line (colour, weight, line
  style, line end), fill to fill (colour, fill type, opacity), text to text (font, size, alignment, border; a callout's text takes the font, size and alignment).
- **CAD tools** (once the sheet has a scale): line (or polyline), rectangle, circle, offset, trim,
  fillet or chamfer, hatch, dimension and join, with sizes typed in real millimetres. They sit on their own CAD layer.
- **Compare**: overlay an old revision (old in red, new in blue), line the two up on two points, put clouds
  round every change (in the style set in File ▸ Settings), and export the overlay or carry on marking it up.
- **Settings** (File ▸ Settings): a list per tab, one row per setting, edited in place. *General*: the colour, line
  weight and other looks of QA boxes, compare clouds and new CAD dimensions. *Tool palette*: the
  symbol folders, and a tick for each folder row (Steel\UB) to show or leave out of the palette.
  *Shortcuts*: every command's letters, with a search box.
- **Side panel**: one panel on the right with a tab each for the tool palette, the layers and search. View ▸ Tool
  palette and View ▸ Layers show or hide their tabs, Shift+F search; each tab's ✕ hides it, and the panel goes with
  the last one. Drag its left edge to make it wider.
- **Layers** (View ▸ Layers, LA): the PDF's layers, as the file lists them. Tick to show or hide one: the drawing on
  it and the markups on it go. + adds a layer under the picked one, the bin deletes it (what was on it stays, on no
  layer, and always shows), the arrows move it up or down the list, and the last button puts the selected markups on
  it. Saving writes the layers into the file, which opens with them as you left them in any viewer. Prints, PNG images
  and flattened exports leave out what is on a layer that is off. Layers with the same name are numbered, as in
  "Walls (2)".
- **Tool palette**: a tab of ready-made tools, open from the start.
  View ▸ Tool palette shows and hides it. Each section is a list, one row per tool or symbol.
  The gear button at its top opens Settings ▸ Tool palette, to pick which steel families and other folder rows it shows.
  Drag its left edge to make it wider or narrower; the width is kept for next time.

  ![The tool palette beside a 1:20 sheet of steel sections placed from it, each with its centre lines and hatch](img/tool-palette.png)

  - *Review tools*: dashed-box callouts whose colour says delete, edit or add, for review markups a script or AI can
    act on, and a magenta Comment for the reviewer to read, which asks for no change.
  - *My tools*: your own. Right-click a markup ▸ Save to tool palette… keeps its tool and style under a name;
    right-click one there to rename or remove it. Each row shows the icon of the tool it draws with, in its
    colour, so a leader reads as a leader.
  - *Symbols*: DXF and scripted symbols (drawn 1:1 in mm, insertion point at 0,0) from the program's Symbols folder, a shared
    folder (only ever read) and a local folder, both set in File ▸ Settings, one section per subfolder. Click one to
    carry it onto the page (R or Space turns it; Space also takes a length typed for it), or drag it there. A folder inside a section (Steel\UB) is one row:
    the small button at its right end lists the folder's symbols, and picking one carries it onto the page and makes it
    the row's symbol (remembered), so clicking the row places it again.
  - *Placing a symbol*: it comes with a centre line each way through the centroid of its section (easy to snap to;
    the middle for a symmetric section) and its section hatched, as separate lines and a hatch you can delete. It is
    drawn in black, whatever colour is picked, in the line weight picked (its centre lines are always 0.25 pt, thinner
    than any weight on offer, and dash-dot like gridlines), its hatch in the fill type picked.
  - *Steel sections*: shipped in Symbols\Steel as one script per family (Steel\UB\UB.script), drawn with their root
    and corner radii, each placed by its centroid: angles are set out from the heel by their published cy and cz, and
    channels from the back of the web by c, both to 0.1 mm. The full UK ranges of
    universal beams in UB (107 sizes, 127x76x13 to 1016x305x584, with the 16 extra UK beams marked + in the tables
    among them, named UKB), universal columns in UC (46 sizes, 152x152x23 to 356x406x1299, with the 5 extra UK
    columns marked + among them, named UKC), parallel flange channels in PFC (16 sizes, 100x50x10 to 430x100x64, web on the left), hot-finished
    square and rectangular hollow sections in SHS (151 sizes, 40x40x3 to 400x400x20) and RHS (265 sizes, 50x30x3 to
    500x300x20), corners 1.5t outside and 1.0t inside, circular hollow sections in CHS (158 sizes, 21.3x2.6 to
    508x16), and equal and unequal angles in EA (32 sizes, 90x90x7 to 200x200x24) and UKA (9 sizes, 90x90x12 to
    200x150x18), heel at the bottom left. European sections: HEA, HEB and HEM (24 sizes each, 100 to 1000) and IPE
    (18 sizes, 80 to 600).
  - *Timber sections*: shipped in Symbols\Timber\Timber\Timber.script, the UK regularised and CLS sizes (41 sizes,
    38x63 to 200x300, width x depth). Each is drawn as its rectangle with the diagonal cross timber is shown with in
    section, centred on its middle, and placed as drawn: the cross takes the place of the hatch and centre lines (snap
    to where the diagonals cross for the middle). Beside them, a Grain row (Symbols\Timber\Grain) has a knot and five
    grain marks for timber seen in elevation, drawn in mm on paper like the drawing symbols, so they come out the same
    size at any scale and need no sheet scale.
  - *Bolts*: the Fixings section has hex bolts M8 to M39 (M8, M10, M12, M16, M20, M24, M27, M30, M33, M36, M39), sized
    to the standard hex bolt, nut and washer tables. *Bolt side* shows a bolt from the side, through a joint: washer and head
    above the joint's face (its insertion point, on the axis), the shank, then a washer, nut and three threads past it, the
    head and nut seen across their corners. While it follows the cursor, its length is the gap between its two washers (the joint it clamps), typed in
    the Length box in the status bar (100 to start with, remembered): Enter, Space, or moving the mouse for a second
    redraws it, and then Space or R turns it again. *Bolt top* shows the head from
    above with its chamfer circle and washer, placed with centre lines and no hatch.
  - *Screws*: also in Fixings, seen from the side with their thread drawn to the point, each with a length typed in the
    status bar while placing, like the bolts. *Screw*: general screws ø3.5 to ø12, a flat head 2d across, threaded from under the head
    (60 mm to start with). *Coach screw*: ø6 to ø20, hex head on a washer, plain shank, then the thread over the lower
    60% (100 mm to start with). Both are inserted at the face of the timber under the head (or washer), on the axis.
  - *Shear studs*: also in Fixings, headed studs ø16, ø19, ø22 and ø25 seen from the side, sized to the standard
    headed stud tables, inserted at the base on the axis (the top of the flange). The length typed while placing is
    the height after welding (100 to start with), so a 19x125 stud is the ø19 with 125 typed.
  - *Resin anchors*: also in Fixings, M8 to M30 (M8, M10, M12, M16, M20, M24, M30) seen from the side: the threaded rod
    set into the concrete down to its chisel point, a washer and nut on the surface and the rod's end standing above
    the nut, inserted on the axis at the concrete surface. The length typed while placing is the embedment depth,
    point included (125 to start with).
  - *Opaque break line*: the Masks section has a break line over a white mask that blanks out the drawing beyond the
    break, the mask following the zigzag along its top. It is drawn in real mm at the sheet's scale: the Length typed in the
    status bar while placing is the break line's length (600 to start with; the zigzag grows with it and the line runs a twentieth
    of it past each side of the mask) and the Depth beside it how far the mask reaches below it (300). The insertion
    point is the middle of the zigzag; R turns it to blank out another side. Like the Mask tool, it only covers: what's
    under it is still in the file.
  - *Drawing symbols*: the Symbols section has a break line, elevation mark, section mark, grid line and round and
    square targets, all placed as drawn, without centre lines or hatch. The break line, marks and grid line are drawn in
    mm on paper, so they come out the same size at any scale and need no sheet scale. The grid line's line is dash-dot,
    and once it is placed a text box opens in its bubble for the grid ref. The elevation mark is a split circle with a
    pointer; the section mark adds a dashed cut line with a tail. Once either is placed, a text box opens in the top
    half for its ref and then in the bottom half for the drawing it is on, starting as X and 1100 and selected, so typing
    replaces them (Enter goes on; leave one empty to stop).
    The targets are drawn their real size at the sheet's scale: the Size typed in the status bar while placing is how
    far across they are in mm (100 to start with, remembered).
  - *Scripted symbols*: a .script file in a symbol folder draws its symbols from commands instead of stored lines:
    one `size` line per symbol with its numbers (`size 127x76x13 h=127 b=76 tw=4 tf=7.6 r=7.6`; `size UKB 610x178x82 …`
    names its own family instead of the file's), then `move x y`,
    `line x y`, `arc cx cy r start sweep`, `close`, `fill` (closes the line and fills it solid) and `circle cx cy r`,
    run once per size. Any number can be a sum of the size's numbers, without spaces (`b/2-tw`); `#` starts a comment.
    A `paper` line makes the numbers mm on paper instead of real mm, an `asdrawn` line places the symbol without
    the hatch and centre lines a section gets, and `nohatch` without just the hatch. A `linewidth 0.5` line places it with lines
    0.5 pt wide at most (thinner if a thinner weight is picked), as the fixings are. A `length 100` line gives the
    symbol a length `L` (100 unless another length was typed while placing it) to draw with, as the bolts do, a
    `depth 300` line a depth `D` the same way (`length 100 size` calls the length Size in the status bar),
    `dashed` or `dashdot` makes the next line (from the next `move`) dashed or dash-dot, `text cx cy h` opens a text
    box centred on cx,cy with letters h mm high once the symbol is placed (`text cx cy h A` starts it with A typed in), `mask` closes the line and fills and outlines it white, and
    `repeat n` … `end` draws the lines between n times with `i` counting 0, 1, 2…, as the screws' threads do. The shipped steel and timber sections and drawing symbols are all drawn
    this way.
  - *DXF*: File ▸ Import DXF… places the lines, polylines, arcs and circles of an ASCII DXF on
    the page at its scale (R or Space turns it, a click places it), and File ▸ Export ▸ DXF… saves the page's CAD lines
    and circles as a DXF in real millimetres.
- **Tabs**: several documents open at once, each with its own undo history, page, zoom, scale and compare.
  PDFs opened together from Explorer, or while PurpleStreamPDF is open, all go into tabs of the one window.
- **Pages**: the page list, and first / previous / next / last buttons in the status bar, where you can also
  type a page number. Under each page number the list shows the sheet's drawing number, when one is written on it
  (a number of four or more parts joined by hyphens, the one furthest bottom right). When you are zoomed in, a
  magenta box on the current page's thumbnail marks the part of the sheet in view, and follows as you pan and zoom.
  Drag the box to move around the sheet, or click elsewhere on that thumbnail to jump there. Rotate a page clockwise, counter-clockwise or 180° with its markups; saving keeps it turned.
  Right-click the page list to insert a blank sheet or every page of another PDF, delete pages, export them as a new
  PDF, or move them up, down, to the top or to the end. In Export As, the file type *PDF files, markups flattened*
  draws the markups into the pages, so whoever gets the file can't move, edit or hide them; the open document keeps
  them as markups. File ▸ Export ▸ PNG… saves the page in view, with its markups as shown, as a 300 dpi PNG picture
  (less on sheets bigger than A1, to keep it under 100 million pixels). File ▸ Export ▸ Word document… turns a report
  into an editable Word file: its paragraphs with their spacing, indents and alignment, headings (as Word heading
  styles, so the navigation pane and a table of contents work), bold, italic and coloured text, numbered and bulleted
  lists as Word lists, tables (ruled ones with their merged cells and column widths), pictures, charts and sketches
  drawn with lines (as pictures, labels included), contents pages with dotted tabs, two-column pages in reading order,
  and the header and footer with live page numbers. Markups are not included, and a PDF bigger than A3 is checked with
  you first, as it is probably a drawing. *Replace with PDF…* swaps the picked pages for the first
  pages of another PDF, such as a new revision of the sheet: the markups and the scale stay on the new page. Ctrl- or Shift-click picks several pages; their markups go with them.
- **Change paper size** (right-click the page list, or Tools): puts the picked pages on other paper, A4 to A0 or a custom size, with the
  drawing at the size it is. It takes the borders off an A1 drawing that was printed on an A0 sheet: the paper goes round the
  drawing on each page, and can be dragged or typed to another place in the preview. Markups, links and the scale stay
  right. A warning shows when something falls outside the new paper. That is hidden, not deleted: a bigger paper brings it back, and
  only *Apply redactions* takes things out of the file.
- **New sheet**: a blank page in A4 to A0 or a custom size, portrait or landscape.
- **Combine PDFs**: select PDFs in Explorer, right-click, *Combine PDFs* (add it to the Explorer menu from the
  Help menu).
- **Saved as standard PDF annotations**: other PDF viewers show the markups too.
- **AI assistants**: switch on *Let AI assistants work on the open drawing* in Settings, and an AI assistant on
  this computer that speaks MCP (Claude, for one) can look at the open drawing and mark it up while you watch:
  ask it to "highlight every UB on this sheet" or "cloud the gridlines". It draws to scale with CAD lines,
  circles, dimensions and hatches, places steel sections, fixings and other symbols from the tool palette's library
  (centre lines and hatch included), and writes notes with thin 0.5 pt leaders. For the Claude desktop app, press
  *Register with Claude* next to it, then quit Claude fully and open it again: PurpleStreamPDF is among the
  connectors in a chat's + menu (Claude starts `PurpleStreamPDF.exe --mcp`, which passes its requests to the open
  window). Other assistants connect to `http://127.0.0.1:47823/mcp`; for Claude Code:
  `claude mcp add --transport http purplestream http://127.0.0.1:47823/mcp`. Claude on the web or a phone can't reach it.
  It can read the page list and scales, see a page or part of one as an image, read and search the text, add
  highlights, rectangles, clouds, lines, arrows, pen strokes, text and CAD lines, circles and dimensions (on the CAD layer),
  set the drawing scale ("draw this detail at 1:10 in CAD lines"), and list, change and delete the markups
  already there (ask it to "list every Delete markup" or "turn the Comments blue"). Each request is one step Undo
  takes back, markups it adds or changes carry your name with "(AI)", and it never saves: you do. Only programs on this computer can connect.
- **Show me the tricks**: press F1 for a quick guided tour of the window.

## Tools

<img src="img/tools-bar.png" alt="The tool bar down the right of the window" align="right" width="44">

The drawing tools are down the right of the window and under **Draw** and **CAD tools** in the menu. The commands
on the selected markups (move, copy, rotate, mirror, bring forward or send back, align and distribute) are in a row of
their own under the style pickers, and under **Modify** in the menu. Move, copy, rotate and mirror started with nothing selected first ask for a selection: select the
markups, then press Enter to carry on (Esc cancels). Type a tool's letters to pick it (see [Shortcuts](#shortcuts)).

| Tool | Key | What it does |
| --- | --- | --- |
| Select | MD | Click to select; drag a window left to right to select what is wholly inside it, right to left to select what it touches; drag to move. Double-click or F2 edits text. |
| Move | MV | The selected markups: click a base point, then where it goes, or type a distance and press Enter (it goes towards the cursor). Shift: 0, 20, 30, 45, 60, 70 or 90°. Ctrl: copy instead. |
| Copy | CO | As Move, but keeps the original. Ctrl: move instead. |
| Rotate | RO | The selected markups: click the centre, a reference point, then where the reference turns to, or type an angle and press Enter (it turns the way the cursor does). Ctrl: 5° steps. Shift: copy. |
| Mirror (draw a line) | DM | The selected markups, mirrored in a line you draw: click two points on it (Shift: 0, 20, 30, 45, 60, 70 or 90°). Keeps the original; Ctrl moves instead. Text stays readable, and rectangles and box or round clouds mirror only in lines at steps of 45°. |
| Mirror (pick a line) | MM | As above, in a line already there: click a line of the drawing (a dashed gridline counts whole) or a markup's straight edge. |
| Align left, centre, right | AL, AC, AR | Two or more selected markups: their left edges, middles or right edges line up on those of all of them together. One undo step. |
| Align top, middle, bottom | AT, AM, AB | The same, up and down. |
| Distribute horizontally, vertically | DH, DV | Three or more selected markups: equal gaps between them, side to side or top to bottom. The outermost two stay put. |
| Align text box widths | AW | Two or more selected texts, tags or callouts: their text boxes all as wide as the widest, keeping their left edges, so with the left edges lined up their leaders start in line. |
| Remove leaders | RL | The selected text loses all its leaders and keeps its box; a callout keeps only its leader to its area. |
| Select text | ST | Select the drawing's own text to copy it, or right-click to highlight it. |
| Text | TX | Click to place text, or drag a box for it to wrap in. |
| Callout | CA | Mark an area (box, oval, circle or polyline, picked in the status bar), then click where the text goes. |
| Tag | TG | Click the spot the arrow points at, then where the text goes. No box round the text. |
| Cloud | CL | A revision cloud round a box, oval, circle or polyline (picked in the status bar). A callout without text that starts with the cloud line style. |
| Pen | PE | Freehand, in the line weight. |
| Highlight | HL | A see-through marker stroke. |
| Line | LI | A straight line from the first click (its tail) to the second (its head). Each end can be an arrow, a dot, a tick or plain, set with Line start and Line end at the top: an arrow points at the second click. |
| Rectangle | RT | Click one corner, then the opposite one. |
| Mask | MK | A white box without outline, to blank out part of the drawing. It only covers: what's under it is still in the file until you apply redactions. |
| Measure | ME | Distances, lengths along several points, and areas, to the sheet's scale. They clear on Esc or another tool. |
| Calibrate | CB | Click both ends of a known length and type its real length: sets the scale. |
| Check text overlaps | | Puts a QA box round text that lines, arrows or fills run through. In the Tools menu only. |
| Check spelling | | Puts a QA box round the words on the page that the Windows spell checker doesn't know, text in capitals included (it uses the dictionary of your Windows language). Words touching a number (150mm, S355) and short abbreviations (TBC, MEP) are skipped. In the Tools menu only. |
| Clear QA markers | | Removes the boxes the QA checks put on any page of the document, as one undo step. Other markups stay. In the Tools menu only. |
| Place PDF or image | | Puts a PDF page or an image on the page (Tools menu, or Ctrl+V a copied image or PDF file). A bar above the drawing sets its opacity, colour, clip and alignment; drag its edge to move it, a corner to resize it. In the Tools menu only. |
| Apply redactions | | Takes what lies under every mask in the document out of the file for good, after a warning. Text that reaches under a mask goes whole (all of its line, also the part outside the mask), lines and fills are cut at the mask's edge, images are painted white under it, and markups a mask covers whole go too, as do ones only partly under it if they hold text or a picture (the warning counts those). The masks stay, to show where something was taken out. Where something under a mask can't be cut out on its own (a group of drawing content, a shading, a line on a layer or clipped to a viewport), the warning says so and that page becomes an image of itself: its text can't be selected or searched any more and its lines don't snap. If bookmarks share words with the text under a mask, it asks whether to give them plain titles. The file changes when you save. In the Tools menu only. |

**CAD tools** (on once the sheet has a scale). Type sizes in real millimetres in the status bar. Enter or Space takes
a size; with a second box (a rectangle's length, a symbol's depth) it goes on to that first, as moving the mouse for a
second also does. A line's or rectangle's size can be negative: it goes the other way from the cursor.
Or click the picker beside a size box and click two points on the sheet: what is being drawn or placed waits, the
line between the points goes in the box as its length, and the command carries on (Enter or a click uses it). Esc drops the pick.

| Tool | What it does |
| --- | --- |
| Line | Clicks, or typed lengths towards the cursor (a negative one away from it). With **Polyline** ticked in the status bar (the default) it carries on from point to point: Esc ends it at the last point (open, and the line tool stays on for the next one; Esc again leaves it), Enter, Space or a click on the first point closes it. With **Fill** ticked a closed polyline is filled in the fill colour, type and opacity picked (the line colour while No fill is picked); one ended with Esc stays open, without a fill. Polyline unticked: two points make a line. |
| Rectangle | Two corners, or a typed width and length (negative: the other way). |
| Circle | The centre, then a point on it, or a typed diameter or radius. |
| Offset | Copies a CAD line or circle, or a line of the drawing itself (a dashed gridline whole), to one side at the typed distance. |
| Trim | Cuts away the piece of a CAD line up to the lines crossing it; a polyline or rectangle is also cut at its own corners and where it crosses itself, so a click takes out one side. Or drag a window from empty space to trim every line its edge crosses. Hold Shift to extend instead: the clicked end (or each line the window crosses) runs on to the next line, or to the page edge. Pointing at a line first shows what a click does: the piece that goes (or, extending, the piece added) thin and dashed. Trim, offset and fillet show a small square pick cursor. |
| Fillet or chamfer | Click two CAD lines, each on the side to keep: they are cut back or run on to meet, and the corner is rounded with an arc of the radius in the status bar (Fillet) or cut off straight that far back along each line (Chamfer); 0 leaves a sharp corner. The corner shows as it will be while you point at the second line and once it is picked; change the type or distance in the status bar, then Enter or Accept makes it. To round off a corner inside a polyline or rectangle, click the two segments that meet there: the arc (kept as short straight pieces) or the cut goes into it, and it stays one polyline. Otherwise, on a polyline pick its first or last segment. |
| Hatch | Fills a region closed off by CAD lines, as hatch, crosshatch, solid or an ANSI pattern, in the fill colour. |
| Dimension | Two points, then where the dimension line goes: drawn as in CAD, with ticks and the length above, in the dimension style set in File ▸ Settings. Double-click it (Select tool) and type a new length: a shape both ends sit on stretches (a circle grows), a shape only the far end sits on moves, and dimensions on them follow. Changing the scale leaves dimensions at the scale they were drawn at, and new dimensions use the new scale; the refresh button beside the scale brings a page's dimensions up to it. |
| Join | Joins the selected CAD lines into one polyline with clean corners. |
| Explode | Breaks the selected CAD polylines and rectangles into one line per segment, each in the same colour, weight, line style and layer. |

### Style of new markups

The bar along the top sets how new markups look. With markups selected, it changes them too. Each tool remembers
the style it was last left in, also after a restart, so turning the highlighter yellow leaves the other tools as they
were; symbols are placed in the Select tool's style. A saved tool (My tools) keeps its own style and doesn't change
its tool's.

| Group | Pickers |
| --- | --- |
| Line | Colour (also of text), line start and line end (arrow, dot, none, tick), line weight (0.5 to 3 pt, or type any from 0.1 to 20 and press Enter), line style (clouds and callouts: cloud, dashed, dash-dot, solid, none, the cloud tool starting clouded; lines and CAD lines: solid, dashed, dash-dot, as for gridlines) |
| Text | Font, text size (8 to 24 pt, or type any from 2 to 200 and press Enter), align left, centre or right, and under those top, middle or bottom (text, tags and callouts; in a box made wider or taller than its text, the lines line up in the box) |
| Fill | Fill colour, fill opacity (100, 75, 50, 25% or type your own), fill type (hatch, crosshatch, solid; pick ANSI hatching to list ANSI31 to ANSI38 instead of hatch and crosshatch, Standard hatching to go back), hatch scale (×1 as the pattern goes, ×2 lines twice as far apart, ×0.5 half; type your own) |

Dashed and dash-dot lines are sized for the page's scale when drawn: at 1:20 as the patterns go, closer together at
smaller scales (half as long at 1:40), between a quarter and twice that length. A line keeps the scale it was drawn at;
the refresh button beside the scale in the status bar (Tools ▸ Refresh to scale) sizes every dashed line on the page
for the current scale, and brings its dimensions up to it. Symbols' centre lines are dash-dot, sized for the scale
they are placed at. Hatches, ANSI patterns included, are the same size on paper at any scale (ANSI32: lines 3.18 mm,
then 6.35 mm to the next pair, on the sheet), so at 1:10 they stand for ten times that. The dash pattern is centred on the middle of the line, a dot on the middle, so both halves match and
gridlines drawn across each other cross on their dots.

Properties (Alt+Enter) on a CAD line, polyline, circle or hatch also gives its length at the page's scale (the whole way
round a closed one) and, for a closed one, its area.

### Menus

| Menu | Has |
| --- | --- |
| File | New sheet, Open, Open recent, Save, Save as, Close, Import DXF, Export ▸ PNG, Word document and DXF, Print, Settings, Exit |
| Edit | Undo, Redo, Copy, Paste, Paste in place, Delete, Select all |
| View | Grid and rulers, Grid settings, Line weights (off draws every line of the drawing, and the CAD lines and circles, one pixel wide), Sharp close zoom (zoomed in close on a big sheet, redraws the part in view sharp), Show CAD layer, Tool palette, Layers, Dark mode |
| Modify | Select, Select text, Create similar, Match properties; Move, Copy, Rotate, Mirror; Bring to front, Bring forward, Send backward, Send to back; Align left, centre, right, top, middle, bottom, Distribute horizontally and vertically; Align text box widths; Remove leaders |
| Draw | Text, Callout, Tag, Cloud, Pen, Highlight, Line, Rectangle, Mask |
| Tools | Measure, Calibrate, Refresh to scale; the QA checks (Compare with old revision, Check text overlaps, Check spelling, Clear QA markers); Place PDF or image, Apply redactions, Rotate page |
| CAD tools | The CAD tools, Join and Explode |
| Help | Show me the tricks, add or remove *Combine PDFs* in the Explorer menu, About |

The status bar has the page list switch, Snap and its settings, rotate page, page buttons, fit and zoom, the cursor position in
real millimetres, on/off switches for the grid and rulers, line weights, sharp close zoom, the CAD layer and dark mode (the same as in the
View menu), the drawing scale (click it to pick or calibrate one) and the refresh to scale button beside it.

## Build and run

Needs Windows 10 or 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build
dotnet run --project src/PurpleStreamPDF
dotnet test tests/PurpleStreamPDF.Core.Tests
```

To open a file straight away: `dotnet run --project src/PurpleStreamPDF -- path\to\drawing.pdf`.

### Project layout

| Folder | What's in it |
| --- | --- |
| `src/PurpleStreamPDF` | The WPF app: the window, the markup canvas, dialogs. |
| `src/PurpleStreamPDF/Symbols` | The palette's shipped symbols, copied next to the program: one folder per kind, one per section family inside, each a script of its sizes (Steel\UB\UB.script). |
| `src/PurpleStreamPDF.Core` | Everything that can be tested without a window: reading and writing markups, geometry, scales, compare, combining, DXF line work in and out, and rebuilding reports as Word files. |
| `tests/PurpleStreamPDF.Core.Tests` | xUnit tests for the core library. |

PDFs are drawn with [Docnet](https://github.com/GowenGit/docnet) (PDFium) and edited with
[PDFsharp](https://www.pdfsharp.com/). PDFsharp stays at 6.2.x: later versions have a different licence.

### Version

The version is `0.x.y`, made at build time from the number of git commits since the versioning started: every
commit is a new version. 0.0.98 was followed by 0.1.0, and each 0.x.999 by the next 0.x.0. Nothing needs bumping by hand. It shows in the title
bar and under Help ▸ About. A build without git (from a downloaded zip) shows the .NET default, 1.0.0.
Every build writes it to `version.txt` next to the program.

### Updates

Copies update from one **central folder** on a server that holds the latest release build.

1. Copy a Release build into a fixed folder on the server, then in **File ▸ Settings ▸ General ▸ Updates** press
   **Set central folder…** and pick it. That writes `central.txt` there, naming the folder (as a network path, not a
   mapped drive letter). Only someone who can write to the folder can do this.
2. Someone who opens PurpleStreamPDF straight from the central folder gets a copy on their desktop
   (`Desktop\PurpleStreamPDF`), which then starts. A copy of the folder made by hand works the same way: its
   `central.txt` names a folder other than its own, so it is a local copy.
3. At every start a local copy compares its `version.txt` with the central one's. While the central one is newer it
   asks to install it; Cancel starts the old version for now. A server out of reach is skipped after 3 seconds.
4. OK closes PurpleStreamPDF and starts the central version, which copies itself next to the local copy with a progress
   bar, swaps it in once the old one has closed, and starts it. A dropped connection leaves the old copy as it was.

To release a new version, copy the new build over the central folder: `central.txt` stays.

Every install and update from the central folder adds a line to `Installs\installs.txt` in it: the date and time, the
Windows user name, the computer, the version and whether it was installed or updated. The `Installs` folder is hidden
and made on the server the first time someone installs. It isn't part of a build, so copying a new build over the
central folder leaves it alone, and it is never copied to anyone's desktop. If it can't be written (no write access to
the folder), the install goes ahead without it. Copies made by hand are only logged once they update.

#### What's new

The release notes are `src/PurpleStreamPDF/WhatsNew.md`, copied next to the program by every build: a `## ` heading
per version, newest first, and a `- ` line per change. Write new lines under `## Next`, which a build shows as its own
version number; once that build is on the server, rename `Next` to the number and start a new `Next` above it.

When an update finishes, the updated copy opens with a short **What's new** window listing the lines its notes have
that the old copy's didn't, under their versions: every version skipped is covered, and nothing already seen is shown
again (even if it was left under `Next` past a release). An old copy from before the notes existed gets only the
newest section. A fresh install, or an update with nothing new written, shows nothing. The window isn't modal: Got it
or Esc closes it. **Help ▸ What's new** shows the latest three versions' notes at any time.

## Keyboard and mouse

### Shortcuts

Every tool and command on the selected markups has a shortcut of two letters, typed quickly one after the other
anywhere but in a text box: **MV** move, **CO** copy, **RO** rotate, **MM** / **DM** mirror, **TX** text, **DI**
dimension, and so on. See [Tools](#tools) for the drawing tools; the others are:

| Letters | Does | Letters | Does |
| --- | --- | --- | --- |
| FF / FW | Bring to front / forward | BW / BB | Send backward / to back |
| DL | CAD line (and polyline) | MA | Match properties: click markups to give them the selected one's style; Esc, right-click or empty paper ends it |
| DR | CAD rectangle | CI | CAD circle |
| OF | CAD offset | TR | CAD trim |
| FI | CAD fillet or chamfer | HA | CAD hatch |
| DI | CAD dimension | EX | Explode CAD polylines |
| JN | Join CAD lines | FR | Search |
| ZF or ZE | Fit the page in the window | PP | Properties |
| DE | Delete | SA | Select all |
| SO | Snap on or off | TL | Line weights on or off |
| GD | Grid and rulers on or off | | |
| CS | Create similar: the tool that draws the selected markup, in its style | RF | Refresh to scale (dashed lines and dimensions) |

**Double-press Alt** to see every shortcut on its button (and the ones without a button in a list); any key or click
hides them. Change them in **File ▸ Settings ▸ Shortcuts**, or in the text file `shortcuts.txt` next to the settings
(`%AppData%\PurpleStreamPDF`), one command per line: `Copy = CO, CC`. New commands are added to the file as they
come.

### Drawing

While drawing: **Shift** keeps lines straight across or up (CAD tools: steps of 0, 30, 45, 60, 90°),
**Ctrl** places the point without snapping (CAD lines: straight across or up), **Esc** ends the command, whatever it is, and goes back to the select arrow. With a CAD tool on, just type a size: it goes into
the boxes in the status bar, and Enter applies it.

### Commands

| Keys | Does |
| --- | --- |
| Ctrl+N | New sheet |
| Ctrl+O | Open |
| Ctrl+S / Ctrl+Shift+S | Save / Save as |
| Ctrl+W | Close the tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Next / previous tab |
| Ctrl+P | Print |
| Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) | Undo / redo |
| Ctrl+A | Select all markups on the page; again for the whole document |
| Ctrl+C / Ctrl+V | Copy / paste at the cursor |
| Ctrl+Shift+V | Paste in place: the same spot on the sheet (or the same pages, for markups from several pages) |
| Delete | Delete the selection |
| F2 | Edit the selected markup's text |
| Ctrl+0 | Fit the page in the window |
| Page Up / Page Down | Previous / next page |
| Home / End | First / last page |
| F1 | Show me the tricks |

### Mouse

- **Wheel**: zoom, keeping the point under the cursor in place.
- **Ctrl+wheel**: next or previous page. A page of the same size opens at the same zoom and spot, so you can flick
  between sheets of a set; a page of another size is fitted in the window.
- **Middle button drag**: pan.
- **Middle button double-click**: fit the page in the window.
- **Select tool**: click to select; drag a window over empty space left to right (solid blue) to select what lies wholly
  inside it, or right to left (dashed green) to select everything it touches; Shift+click to
  add or remove, drag to move, double-click to edit text. A selected markup's outline grows a little under the mouse, which
  shows the move cross; a grip grows under the mouse and keeps the arrow. Dragged text snaps its box's edges and middles in line with
  other text boxes nearby, shown by dashed guides, or its middle onto the drawing (Ctrl or Snap off: no snap). Other dragged
  markups snap by the end point, centre, quadrant or midpoint nearest where they were picked up, and a dragged grip snaps
  itself, onto the drawing and the other markups, the snap's symbol shown. Shift while dragging keeps the move straight across or
  up, Ctrl+drag drags a copy, Ctrl+Shift+drag a copy straight across or up. Ctrl+click a selected cloud's edge
  adds a corner, Ctrl+click a corner removes it.
- **Text boxes and leaders**: all text sits in a box, shown or not, with eight points: its corners and the middles
  of its sides. A selected text shows its box dotted and the eight points: drag one out to give the text a leader to
  wherever you drop it (text with a leader is a tag). Text can have as many leaders as you drag out, all ending alike. A new leader ends in the
  line end picked, or in an arrow while None is picked, as a leader points at something. New leaders, from
  the Tag and Callout tools too, are 0.5 pt whatever line weight is picked; pick another with a tag selected to
  change its leader (a callout's weight is its outline's, and its leader stays 0.5 pt). Click a leader to edit it: the
  box's eight points, the break point and the end show. A leader starts at one of the eight points (drag its start
  to another), and is straight until you drag the break point in its middle, which bends it there (Ctrl+click it to
  straighten the leader again). Near level with or plumb over the leader's start or end, the break point snaps
  square with it, shown by a dashed guide, so the legs run straight across and up; hold Ctrl to place it freely. A break
  point squared off with the start comes along when the start moves to another box point, or the box grows or shrinks, as when typing more lines. A dragged
  end snaps to another text's box points, leader ends and break points first, so boxes chain into an organogram, and
  else to the drawing as it does when the tag is drawn (Ctrl places it freely). Dragging the text, or lining it up with Align, moves the box and the break point:
  the ends stay on what the leaders point at, and a straight leader stays straight. Move, Copy, Rotate and Mirror
  take the leaders along. Right-click a leader ▸ Delete leader takes that one off; Remove leaders (RL) takes them all;
  right-click the text elsewhere (on one of its box points) ▸ Add leader puts a short one there, ready to drag its end. The small grip just off the box's bottom-right
  corner resizes it, and the text wraps to the new width. Callouts work the same: a selected callout shows its
  text's box dotted, the eight points (drag one out for another leader) and the resize grip, which makes the box
  wider or taller; click a leader for its break point and end, and the eight points then move its start. Add leader
  and Delete leader are on the right-click menu too. Drag the text to move it (and the break points) without the
  area. The callout's first leader always points at its area and can't be deleted: it ends on the area's edge
  nearest its break point, or nearest where its end was dragged to, so it stays on the area as that changes.
- **Bring to front, Bring forward, Send backward, Send to back**: change which of the selected markups lie over
  which, one step at a time or all the way. Placed sheets stay under markups, and hatches under the rest. The saved
  file keeps the order, so other viewers stack them the same way.
- **Move, Copy and Rotate**: precision versions of dragging, for the selected markups. Every point snaps as the
  drawing tools' points do, and Ctrl and Shift can be held together. A typed distance is in real mm at the sheet's
  scale. Text turns where it sits but stays level; rectangles and box or round clouds turn only in steps of 90°.
