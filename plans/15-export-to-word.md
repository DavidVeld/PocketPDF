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

### Later, if needed

- Two-column pages written as a two-column Word section (they are read in the right order, but come out as one column).
- Shading and borders of table cells, and repeated header rows.
- Bold or italic headings in the heading styles' own look, and fonts embedded in the Word file.
- Scanned pages with a hidden text layer: the picture and the text both come out now.
