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

### Step 2: the hard parts (next)

1. **Tables with wrapped cells**: a single-part line under a table row, sitting inside one column, is more text for that
   cell, not the end of the table. Use the ruling lines of the table (`GetLineWork`) when there are any: they give the
   rows and columns exactly, and merged cells. Fall back to the text gaps when there are none.
2. **Lists as Word lists**: bullets and numbers at the start of a paragraph become a numbering definition with the
   right levels (by indent), instead of the marker kept as text.
3. **Columns**: two side-by-side columns of text read down the left first. Find columns from a vertical gap that runs
   down most of the page, and order lines column by column.
4. **Headers and footers**: put the removed header and footer text into the Word header and footer, with a page
   number field in place of the number.
5. **Fonts and spacing**: paragraph spacing before and after from the gaps, line spacing from the line pitch, first
   line and hanging indents, right-aligned and justified text.
6. **Line work**: charts and sketches drawn as lines are lost now. Render the area of a cluster of paths with no text
   in it as a picture.
7. **Contents page**: dotted leaders and page numbers ("2.1 Scope ........ 4") as a tab with a dot leader.

**Done when:** a typical report round-trips with its tables, lists and numbered headings editable as Word ones, and no
text in the wrong order.

## Prompt (step 2)

```
Improve File ▸ Export ▸ Word document in PurpleStreamPDF (.NET 10). Read plans/15-export-to-word.md, then
src/PurpleStreamPDF.Core/ReportLayout.cs, WordExport.cs and VectorExtractor.Report.cs, and
tests/PurpleStreamPDF.Core.Tests/WordExportTests.cs.

Do step 2 item by item, in the order listed, each with tests built from hand-written PDF content streams like
WordExportTests.ReportPdf (standard Helvetica fonts need no font files). Keep ReportLayout pure: new facts from
PDFium go into ReportPage via VectorExtractor.ReadReportPage, through PdfRenderer's lock. Keep using the MIT
DocumentFormat.OpenXml package; no paid or AGPL libraries, and PDFsharp stays at 6.2.x. Run dotnet test.
```
