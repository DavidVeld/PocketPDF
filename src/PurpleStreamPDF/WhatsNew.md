# What's new in PurpleStreamPDF

<!-- Shown after an update, and in Help ▸ What's new. Newest first. Put each change on a "- " line under "## Next":
     a build shows Next as its own version number. Once a build is on the server, rename Next to that number (the
     build output says it) and start a new Next above it. A line is shown once: users who already saw it under an
     older version don't see it again. Write for the people using the app, a line or two each. -->

## Next
- Fixed: importing a DXF brings in every copy of a block repeated in rows and columns, not just the first.
- Fixed: importing a DXF no longer draws the control points of a smoothed polyline as part of the line.
- Change paper size: puts a page on other paper with the drawing at the size it is, such as an A1 drawing printed on an A0 sheet. It finds the drawing and takes the borders off; drag the paper to place it yourself. Markups, scale and links stay right. In the page list's right-click menu (pick several pages to do them together) and in Tools. What is cut off is hidden, not deleted.
- Guide lines stay when you insert, delete or move pages.
- Faster on dense drawings: zooming to a new level drops the drawing still under way, and the part you are looking at turns sharp first.
- Zoomed far in, the whole page is no longer drawn again at every step: only the part in view.
- Fixed: the window could freeze for seconds while page thumbnails were waiting for a dense page to be drawn.
- Snapping no longer lags on pages with thousands of CAD lines.
- Fixed: after turning a page, selecting text works on the turned page, and guide lines turn with the drawing.
- Fixed: the page thumbnails follow when you turn several pages quickly.
- Fixed: comparing with an old revision that has fewer pages shows the extra pages as all new, not against the old file's last page.
- Fixed: shapes made in other programs without an outline colour no longer get a red outline when you edit them.
- Fixed: offsetting a line of the drawing puts the copy on the layer picked in the Layers panel, like other new CAD lines.
- Fixed: text you drag no longer lines up with text on a layer that is off.
- Fixed: replacing a page with a new revision keeps the bookmarks and links to it.
- PurpleStreamPDF tells you when a file is digitally signed, and asks before saving over it, as a change makes the signature invalid.
- Save as no longer writes over a file that is open in another tab.
- Fixed: accepting a comparison keeps the layers your markups are on, shown or hidden as they were.
- Fixed: a markup's last changed time is when it was changed, no longer when the file was last saved.
- Your settings and tool palette are safe if the app or the PC stops while saving them.
- Fixed: printing, PNG export and flattened export leave out the markups on layers that are off, as the screen does.
- Fixed: a page placed on a sheet keeps its layers as they were in its own file, so layers that were off no longer show.
- Fixed: when a drawing has two layers of the same name, the second gets a number in the Layers panel, such as “Walls (2)”, and markups stay on the one you put them on.
- Apply redactions asks about bookmarks that share words with what's under a mask, and can give them plain titles.
- Quick switches at the bottom right, next to the scale: grid and rulers, line weights, sharp close zoom, the CAD layer and dark mode, one click each. Filled is on. They are the same switches as in the View menu.
- View ▸ Grid and rulers (or type GD): a grid over the sheet like graph paper, dark grey every 10 mm and light grey every 1 mm, with rulers in mm along the view. Drag out of a ruler for a guide line. Points snap to the grid and guides, which you can switch off next to Snap. Change the spacing, colours and border in View ▸ Grid settings. The grid is only on screen, never printed or saved.
- Fixed: a drawing scale you change on a sheet that already had one is now saved. Before, the old scale came back when you opened the file again, so check the scale on sheets you corrected earlier.
- Apply redactions now also takes out notes, stamps and pictures that are only partly under a mask. The warning says how many there are.
- Fixed: combined files, and pages inserted from another file, keep their layers, and layers that were off stay off.
- Fixed: switching the CAD layer off hides saved CAD lines straight after opening a file.
- Fixed: a sheet could open or stay partly out of view until you zoomed. Opened after a close-up of another drawing, only a part of it could show at first, and the fitted page ran past the edge of a window made smaller, a turned page, or the next page of another size. A page fitted to the window now stays whole until you zoom.
- Trimming or joining CAD lines keeps their line style and layer.
- Fixed: black and grey markups made in other programs no longer turn red when you edit them.
- Fixed: files with thousands of bookmarks, and files that list a markup twice, can be saved.
- Text boxes can have a border: select one and pick Solid, Dashed, Dash-dot or Cloud in the line style list. It is drawn in the text's colour and line weight, and None takes it off again.
- A thin bright orange line frames the PurpleStreamPDF window while AI assistants can connect to it, so you can see at a glance which window they work in.
- New CAD lines go on the layer picked in the Layers panel. If the drawing has only one layer of its own, they go on the CAD layer instead, but a layer you add yourself always takes them.
- Fixed: after zooming in close on a big sheet, other pages and new sheets could show on a much bigger white page than their real size, with the drawing small in its top-left corner.
- Try it out: while you draw a CAD line or another shape with a size, the length you type also shows in a small box next to the cursor. Switch it off in View ▸ Size box at cursor.
- What's new: after an update, PurpleStreamPDF lists what changed since the version you had. Help ▸ What's new shows it again.
- File ▸ Export ▸ Word document: turns a report PDF into an editable Word file, with its headings, lists, tables, columns, pictures, charts, header and footer.
- Export to Word keeps chart and diagram pages, such as an organisation chart, as they are: the text sits in text boxes where it was, with the lines and pictures, on a page of the same size.
- Export to Word lays letters out as in the PDF: addresses side by side stay side by side, a logo stays on the right, signature lines stay on their own lines, and a figure keeps its whole caption on its page.
- Export to Word keeps the pages of the PDF: each page starts a new page in Word, with the same line spacing and margins, so the page count matches.
- Export to Word keeps more of a styled document: shaded tables and headings, highlights, letter spacing, open line spacing, a logo in the header and roman page numbers on the front pages. Letters made on a Mac no longer come out one line per paragraph.
- The page thumbnail marks the part of the page in view: drag the box to move around the page.
- Deleted sheets are gone from the file once it's saved, with their bookmarks and links.
- Markups and their grips are easier to pick: a click a few pixels off still gets them.
- Callouts brought in from other files keep their leader when edited.
