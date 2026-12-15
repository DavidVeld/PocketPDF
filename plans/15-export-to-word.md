# Phase 15 – Export a report to Word

## Plan

A PDF holds placed characters, not paragraphs, so a Word file has to be rebuilt from the layout. The work is split in
two: a basic conversion first (built), then the parts that need more guessing.

### Step 1: basic conversion (built, app check pending)

- **Core `VectorExtractor.ReadReportPage`** (through `PdfRenderer.ReadReportPage` and its lock): every character in
  PDFium's reading order with its loose box, font size, weight, italic flag, font family and colour; and every picture
  drawn on the page, rendered as it shows and saved as PNG (`PngEncoder`, no WPF).
- **Core `ReportLayout.Build`** (pure, tested with hand-built PDFs):
  - lines at PDFium's line breaks, split into parts at gaps wider than 1.5 × the font size;
  - the commonest size is body text; each bigger size is a heading level, biggest first (up to five); a short line all
    in bold at body size is the level below;
  - lines close below each other in the same style make one paragraph; a gap, an indent, a bullet or number, or a short
    line ending a sentence starts a new one; a word split by a hyphen at a line end is mended; a paragraph that runs on
    over a page break is joined back up;
  - two or more lines in a row split into parts are a table, with columns where the parts' spans overlap; a bullet or
    number set apart from its text by a tab is not a cell;
  - lines repeating (numbers aside) at the top or bottom tenth of at least half the pages are headers and footers, and are left out;
  - a paragraph whose lines are all centred on the text is centred;
  - pictures go before the first paragraph or table that starts below their top;
  - page size from the first page, margins from the text extents (½ to 1½ inch).
- **Core `WordExport`**: writes the `.docx` with the MIT-licensed DocumentFormat.OpenXml package. Heading levels are Word's
  `Heading1…` styles (navigation pane and table of contents work), body font and size are the document defaults,
  runs carry bold, italic, colour, size and font only where they differ from their style.
- **App**: File ▸ Export ▸ Word document…. Asks first if a page is bigger than A3 (probably a drawing). Reads off the UI
  thread with the page count in the status bar, offers to open the file when done.

**App check:** export a typical engineering report (cover, contents, numbered headings, tables, photos, appendix
drawings) and a scanned report. Open both in Word: headings in the navigation pane, paragraphs flow, tables and photos in
place, no page numbers in the text.

### Step 2: the hard parts (built, app check pending)

1. **Ruled tables** (`ReportLayout.Tables`): thin lines and the straight edges of outlined shapes are rules; rules
   that cross make a grid with at least two columns. A rule missing down a row merges cells across (grid span); one
   missing between rows merges them down. Column widths come from the rules. Text in a cell becomes its paragraphs.
   A grid with text in fewer than a quarter of its cells is a chart's grid or a frame, not a table.
2. **Tables without rules**: a line close under a row, right of its first column (or narrower than it), carries on
   that row's cells, so wrapped cells stay in one row.
3. **Lists**: a bullet, or a number, letter or roman numeral with a stop or brackets (or a bare one set well apart
   from its text), starts a list item. Its later lines line up with its text. Levels come from how far in the markers
   sit within one list; numbering restarts for a new list, a deeper level, another style or a number not following on.
   Written as Word numbering, with the indents from the page.
4. **Columns** (`ReportLayout.Columns`): a gap down the middle half of the text that no part crosses, with running
   text on both sides, makes two columns. Lines PDFium read across both are split, and the left column is read first,
   between lines that run across both.
5. **Header and footer** (`ReportLayout.Furniture`): the repeating lines of the second page go into the Word header and
   footer, parts at the left, middle and right at matching tabs, the page number and page count as PAGE and NUMPAGES
   fields. Repeating pictures there (logos) are left out of the body.
6. **Spacing, indents, alignment**: the gap above each paragraph beyond the usual line gap; line spacing from the line
   pitch; left, first-line and hanging indents from the frame (page, column or cell); centred, right-aligned and
   justified from where lines start and end. A page that ends short starts the next on a new page.
7. **Charts and sketches** (`ReportLayout.Figures`): a cluster of paths with curves or slanted lines, or several shapes,
   with little text, plus its labels and any picture on it, is rendered at 150 dpi as a picture; the text in it is
   left out of the body.
8. **Contents pages**: a line with dot leaders and a page number is a paragraph with a right tab with a dot leader.

**Checked:** 11 layout tests on hand-placed characters and 3 more export tests on hand-built PDFs (ruled table with a
merged cell, a curved figure with its label, Word numbering, header and footer fields), plus a schema check of the
Word files. A generated four-page survey (contents, numbered and nested lists, a ruled table with wrapped and merged
cells, a bar chart, a two-column page, header and footer) came back with all of these in place.

### Step 3: styled documents (built, app check pending)

Found on a styled specification exported from a word processor, and on a letter:

1. **Text scaled from a 1 pt font**: some writers set the font to 1 pt and scale it up with the text matrix; the size
   is now read from the character's matrix, so word gaps no longer look like column gaps.
2. **Tables told apart by shading**: a grid ruled only across its top and bottom gets its rows from where the rules
   down it stop and start, and from shading that fills a cell from rule to rule. Strips behind single lines of a cell
   don't split the row. Written with no rules across between the rows.
3. **Shading and colour**: cells keep their shading, tables the colour of their rules, rows their height, and text in
   the middle of a cell stays there. A line on a coloured band across the page (a heading bar) gets paragraph shading;
   a fill behind some words is a highlight (Word's highlighter where the colour is one of its own, shading otherwise).
4. **Letter spacing**: a steady gap between letters is written as expanded character spacing.
5. **Open line spacing**: the usual gap between wrapped lines is measured over the document, so paragraphs set with
   wide line spacing still join up instead of breaking at every line.
6. **Reading order**: a line that sits above lines read before it is moved up, for pages written footer or band first.
7. **Header and footer**: roman page numbers count as page numbers when matching lines across pages; repeating
   pictures (a logo) go into the header or footer; where the numbering starts again (roman front pages, then 1) a new
   section starts with its own numbering. A top-level heading after a page that stopped short starts a new page.

### Step 4: pages that match (built, app check pending)

1. **Each PDF page starts a Word page**: a page break (or a section break where the numbering starts again) at every
   page of the PDF, except inside a paragraph that runs on over the page. The first thing on each page keeps its
   distance below the top margin. The paragraphs that only carry a break are a tenth of a point high.
2. **Line pitch**: the body's line pitch is Word's least line height, so lines sit as far apart as in the PDF whatever
   the font's own spacing; a paragraph or cell whose lines are closer or further apart keeps its own.
3. **Bottom margin**: the room below the lowest text less a line, and at most half an inch, so a paragraph that wraps
   once more in Word still fits its page. Word keeps the text clear of the footer.
4. **Tables and footer keep their height**: a table with its row heights from the page has no cell margin above and
   below the text (the padding is in the rows), and every line in its cells gets the pitch of the table's wrapped lines,
   so rows don't grow; header and footer paragraphs use single spacing, not the body's.
5. **Weight in the font name**: a font named for its weight ("... Demi") is not made bold again.

### Step 5: letters (built, app check pending)

1. **Address blocks side by side**: short lines in two blocks, one left and one right of the middle of the text, that
   run alongside each other (two lines or more each) become a table of one row with no rules and no cell padding.
   Each line is its own paragraph, so the blocks keep their lines and sit level.
2. **Lines ended by hand**: two short lines (each under half the text width) stay apart when the first word of the
   second would have fitted on the first with room to spare, as in a signature block. A line ending in a hyphen joins.
3. **Whole captions**: a figure's area takes in the rest of any word it cuts through, so a caption that starts just
   outside the picture keeps its first letter, and the letter is not left to join the next page's first paragraph.
4. **Picture placement**: a picture against the right margin (a logo) is set right; one set in from the left keeps
   its indent.
5. **Right margin from the text**: the right margin is where the text lines end, not where a figure's labels reach.

### Step 6: chart and diagram pages (built, app check pending)

1. **Telling them apart**: a page with six or more pieces of text, few of them long (no more than 15% over 40% of the
   text width) and few lined up at a common left edge (the two commonest edges hold under 40% of the pieces), is laid
   out freely, like an organisation chart. Running text, letters, lists and tables line up and stay in the flow.
2. **Text boxes**: on such a page, pieces of text that sit under each other and line up at the left, the right or the
   middle go in one text box with no border or padding, a paragraph per line at the page's line pitch (exact), aligned
   as they were. Each box sits where its text was, from the page's top left, with room to the side the text grows
   into so Word's font never wraps it.
3. **Lines, shapes and pictures**: the page's paths become shapes behind the text, in their colours and line widths
   (one shape per path; on a page of more than 200, one per style). Pictures are placed where they were.
4. **A section of its own**: the page is a section with its own page size and orientation (an A3 chart in an A4
   letter stays A3), no margins, and an empty header and footer where the document has them. Page numbering carries on.
5. **Reading the PDF**: pictures inside forms are read, placed by the forms' matrices (a logo in a stamped title block),
   and text filled and outlined (a regular font made to look bold) reads as bold.

### Later, if needed

- Two-column pages written as a two-column Word section (they are read in the right order, but come out as one column).
- Borders of single cells, and repeated header rows.
- Bold or italic headings in the heading styles' own look, and fonts embedded in the Word file.
- Scanned pages with a hidden text layer: the picture and the text both come out now.
