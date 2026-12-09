using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PurpleStreamPDF.Core;

namespace PurpleStreamPDF;

// AI assistants (Claude and others) connect over MCP to read the open drawing and add markups to it, while the user watches.
public partial class MainWindow
{
    const int AssistantPort = 47823;
    public static readonly string AssistantAddress = $"http://127.0.0.1:{AssistantPort}/mcp";

    /// <summary>The longest side of a page image sent to an assistant: bigger ones cost more and are scaled down anyway.</summary>
    const int MaxAssistantImagePixels = 1568;

    WebApplication? _assistantServer;

    static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    /// <summary>The tools the window offered last time, for the bridge to list while it isn't open.</summary>
    static readonly string AssistantToolsFile = Path.Combine(AppData, "PurpleStreamPDF", "assistant-tools.json");

    /// <summary>
    /// "--mcp": relays the Claude desktop app's messages to the open window until Claude closes the connection, or the
    /// window it has reached closes. Started before the window opens, it waits for it. Once it has gone, Claude shows the
    /// connector as stopped until Claude is started again.
    /// </summary>
    public static int RunAssistantBridge()
    {
        // Not disposed: on the window closing, the read still waiting on Claude would hold up the exit.
        var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { NewLine = "\n" };
        // Off the UI thread: awaiting on it while it waits here would never finish.
        var relay = Task.Run(() => AssistantBridge.RunAsync(input, output, new Uri(AssistantAddress), AssistantToolsFile));
        Task.WaitAny(relay, Task.Run(WaitForWindowToClose));
        return 0;
    }

    /// <summary>Returns once the window's connection for assistants has been open and then is gone (missed twice running, so a busy moment doesn't count).</summary>
    static async Task WaitForWindowToClose()
    {
        bool seen = false;
        int misses = 0;
        while (true)
        {
            bool open = await IsWindowListening();
            seen |= open;
            misses = open ? 0 : misses + 1;
            if (seen && misses >= 2) return;
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }

    static async Task<bool> IsWindowListening()
    {
        using var client = new System.Net.Sockets.TcpClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            await client.ConnectAsync(System.Net.IPAddress.Loopback, AssistantPort, timeout.Token);
            return true;
        }
        catch (Exception exception) when (exception is System.Net.Sockets.SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Lists PurpleStreamPDF among the Claude desktop app's MCP servers (claude_desktop_config.json), started as this
    /// program with --mcp. Gives what to tell the user: what to do next, or why it couldn't.
    /// </summary>
    public static string RegisterWithClaude()
    {
        // Installed as a package (Microsoft Store, winget or the current installer), Claude reads its settings from its
        // package folder only, even when %APPDATA%\Claude exists too (its own Edit Config opens that one): so the package wins.
        string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        string? package = Directory.Exists(packages) ? Directory.GetDirectories(packages, "Claude_*").FirstOrDefault() : null;
        string folder = package != null ? Path.Combine(package, "LocalCache", "Roaming", "Claude") : Path.Combine(AppData, "Claude");
        if (package == null && !Directory.Exists(folder))
            return "The Claude desktop app isn't installed for this Windows user. Install it from claude.ai/download, open it once, then try again.";
        string path = Path.Combine(folder, "claude_desktop_config.json");
        try
        {
            Directory.CreateDirectory(folder); // a package that hasn't written its settings yet
            string? config = File.Exists(path) ? File.ReadAllText(path) : null;
            string registered = AssistantBridge.RegisterWithClaude(config, Environment.ProcessPath!);
            if (config != null) File.WriteAllText(path + ".bak", config); // Claude's other settings, in case
            File.WriteAllText(path, registered);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return $"Couldn't change Claude's settings ({path}): {exception.Message}";
        }
        return "PurpleStreamPDF is registered with Claude. Quit Claude fully (right-click its icon by the clock ▸ Quit) and open it again: "
            + "PurpleStreamPDF is then among its connectors, in the + menu of a chat. Keep PurpleStreamPDF open while Claude works on a drawing.";
    }

    /// <summary>
    /// Takes PurpleStreamPDF off the Claude desktop app's MCP servers in every place Claude keeps its settings: each
    /// installed package's folder and %APPDATA%\Claude. Gives what to tell the user: what changed and what failed.
    /// </summary>
    public static string UnregisterFromClaude()
    {
        string packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
        var folders = (Directory.Exists(packages) ? Directory.GetDirectories(packages, "Claude_*") : [])
            .Select(package => Path.Combine(package, "LocalCache", "Roaming", "Claude"))
            .Append(Path.Combine(AppData, "Claude"));
        List<string> removed = [], failed = [];
        foreach (string path in folders.Select(folder => Path.Combine(folder, "claude_desktop_config.json")).Where(File.Exists))
        {
            try
            {
                string config = File.ReadAllText(path);
                if (AssistantBridge.UnregisterFromClaude(config) is not { } unregistered) continue; // not in this one
                File.WriteAllText(path + ".bak", config); // Claude's other settings, in case
                File.WriteAllText(path, unregistered);
                removed.Add(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                failed.Add($"{path}: {exception.Message}");
            }
        }
        string message = removed.Count == 0
            ? "PurpleStreamPDF wasn't in any of Claude's settings."
            : "PurpleStreamPDF is taken off Claude's connectors in:\n" + string.Join("\n", removed)
                + "\n\nQuit Claude fully (right-click its icon by the clock ▸ Quit) and open it again for Claude to drop it. "
                + "A copy of each file before the change is beside it, ending in .bak.";
        return failed.Count == 0 ? message : message + "\n\nCouldn't change:\n" + string.Join("\n", failed);
    }

    /// <summary>Starts or stops the connection for AI assistants, to match the setting.</summary>
    async void UpdateAssistantConnection()
    {
        if (_settings.AssistantConnection == (_assistantServer != null)) return;
        if (_assistantServer is { } running)
        {
            _assistantServer = null;
            await running.DisposeAsync();
            NoticeStatus.Text = "AI assistants can no longer connect";
            return;
        }
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{AssistantPort}"); // this computer only
        builder.Logging.ClearProviders();
        // Only requests addressed to this computer: a web page that points its own name at 127.0.0.1 is refused.
        builder.Services.AddHostFiltering(options => options.AllowedHosts = ["127.0.0.1", "localhost"]);
        builder.Services.AddMcpServer(options => options.ServerInfo = new() { Name = "PurpleStreamPDF", Version = AppVersion })
            .WithHttpTransport(options => options.Stateless = true)
            .WithTools(new AssistantMcpTools(this));
        var server = builder.Build();
        server.UseHostFiltering();
        server.MapMcp("/mcp");
        try
        {
            await server.StartAsync();
            _assistantServer = server;
            NoticeStatus.Text = $"AI assistants can connect at {AssistantAddress}";
        }
        catch (Exception exception)
        {
            await server.DisposeAsync();
            NoticeStatus.Text = $"AI assistants can't connect: {exception.Message} (is PurpleStreamPDF open twice?)";
        }
    }

    /// <summary>Runs an assistant's request on the window's thread, against the document on screen.</summary>
    Task<T> OnAssistantRequest<T>(Func<DocumentTab, T> work) => Dispatcher.InvokeAsync(() =>
        _doc?.Loaded != null ? work(_doc) : throw new McpException("No drawing is open in PurpleStreamPDF.")).Task;

    /// <summary>The page index for an assistant's 1-based page number, or the page on screen for none.</summary>
    int AssistantPageIndex(DocumentTab doc, int? page) =>
        page is not { } number ? Math.Max(0, CurrentPageIndex)
        : number >= 1 && number <= doc.Loaded.Pages.Count ? number - 1
        : throw new McpException($"There is no page {number}: the drawing has {doc.Loaded.Pages.Count}.");

    [McpServerToolType]
    sealed class AssistantMcpTools(MainWindow window)
    {
        const string Positions = "Positions are page points as the page is shown: from its top-left corner, x to the right, y down, 72 to the inch.";

        [McpServerTool(Name = "get_document", ReadOnly = true)]
        [Description("The drawing open in PurpleStreamPDF: its file name, its pages (size in points, drawing scale where known), the page on screen, and whether markups can be added. " + Positions)]
        public Task<object> GetDocument() => window.OnAssistantRequest(doc => (object)new
        {
            file = Path.GetFileName(doc.FilePath),
            pageOnScreen = window.CurrentPageIndex + 1,
            canAddMarkups = !doc.IsViewOnly && doc.ComparePdf == null,
            whyNot = doc.Loaded.ViewOnlyReason ?? (doc.ComparePdf != null ? "The user is comparing revisions." : null),
            pages = doc.Loaded.Pages.Select((page, pageIndex) => new
            {
                page = pageIndex + 1,
                width = Math.Round(page.ViewWidth, 1),
                height = Math.Round(page.ViewHeight, 1),
                scale = doc.Loaded.MmPerPointByPage.TryGetValue(pageIndex, out double set) ? DrawingScale.Describe(set)
                    : doc.FoundScaleByPage.GetValueOrDefault(pageIndex) is { } found ? DrawingScale.Describe(found) : null,
            }),
        });

        [McpServerTool(Name = "get_page_image", ReadOnly = true)]
        [Description("A PNG of a page, or of part of it to see detail, with its markups as they are now (unsaved ones too) or without them. " + Positions)]
        public async Task<CallToolResult> GetPageImage(
            [Description("Page number from 1; the page on screen if left out.")] int? page = null,
            [Description("Left edge of the part to show, in page points; with top, right and bottom. Leave all four out for the whole page.")] double? left = null,
            double? top = null, double? right = null, double? bottom = null,
            [Description("Resolution, 72 = one pixel per point. Lowered so the image's longest side is at most 1568 pixels.")] double dpi = 100,
            [Description("False for the drawing alone, without any markups.")] bool withMarkups = true)
        {
            var (pdf, pageIndex, area) = await window.OnAssistantRequest(doc =>
            {
                int pageIndex = window.AssistantPageIndex(doc, page);
                var geometry = doc.Loaded.Pages[pageIndex];
                var area = new ViewRect(left ?? 0, top ?? 0, right ?? geometry.ViewWidth, bottom ?? geometry.ViewHeight);
                area = new(Math.Max(0, area.Left), Math.Max(0, area.Top), Math.Min(geometry.ViewWidth, area.Right), Math.Min(geometry.ViewHeight, area.Bottom));
                if (area.Width < 1 || area.Height < 1) throw new McpException("That part is not on the page.");
                // The page image leaves out markups not saved yet: draw from a copy with them, as printing does.
                var pdf = withMarkups && !doc.IsViewOnly ? new PdfRenderer(MarkupFile.SaveToBytes(doc.Loaded)) : doc.Pdf;
                return (pdf, pageIndex, area);
            });
            double scale = Math.Min(Math.Clamp(dpi, 10, 600) / 72, MaxAssistantImagePixels / Math.Max(area.Width, area.Height));
            var png = await Task.Run(() =>
            {
                var pixelArea = new PixelArea((int)(area.Left * scale), (int)(area.Top * scale), Math.Max(1, (int)(area.Width * scale)), Math.Max(1, (int)(area.Height * scale)));
                var (pixels, width, height) = pdf.Render(pageIndex, scale, includeAnnotations: withMarkups, area: pixelArea);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
                using var stream = new MemoryStream();
                encoder.Save(stream);
                return stream.ToArray();
            });
            return new CallToolResult
            {
                Content =
                [
                    ImageContentBlock.FromBytes(png, "image/png"),
                    new TextContentBlock { Text = $"Page {pageIndex + 1}, from x {area.Left:0.#} to {area.Right:0.#} and y {area.Top:0.#} to {area.Bottom:0.#} points. " +
                        $"One pixel is {1 / scale:0.###} points: page x = {area.Left:0.#} + pixel x * {1 / scale:0.###}, page y = {area.Top:0.#} + pixel y * {1 / scale:0.###}." },
                ],
            };
        }

        [McpServerTool(Name = "get_page_text", ReadOnly = true)]
        [Description("Every line of text on a page, with its box, in reading order. Empty when the page's text is drawn as lines (then read it from get_page_image). " + Positions)]
        public async Task<List<AssistantTools.TextHit>> GetPageText([Description("Page number from 1; the page on screen if left out.")] int? page = null)
        {
            var (pdf, pageIndex) = await window.OnAssistantRequest(doc => (doc.Pdf, window.AssistantPageIndex(doc, page)));
            return await Task.Run(() => AssistantTools.Lines(pdf.GetText(pageIndex)));
        }

        [McpServerTool(Name = "find_text", ReadOnly = true)]
        [Description("Where text is on the drawing: each match with one box per line it covers. Text drawn as lines can't be found: look at get_page_image instead. " + Positions)]
        public async Task<object> FindText(
            [Description("The text to find, or a .NET regular expression if regex is true, such as \\d+\\s*x\\s*\\d+\\s*x\\s*\\d+\\s*UB for universal beam sizes.")] string query,
            bool regex = false,
            bool matchCase = false,
            [Description("Page number from 1; every page if left out.")] int? page = null)
        {
            var (pdf, pageIndexes) = await window.OnAssistantRequest(doc =>
                (doc.Pdf, page == null ? Enumerable.Range(0, doc.Loaded.Pages.Count).ToList() : [window.AssistantPageIndex(doc, page)]));
            try
            {
                return await Task.Run(() => pageIndexes
                    .SelectMany(pageIndex => AssistantTools.FindText(pdf.GetText(pageIndex), query, regex, matchCase).Select(hit => new { page = pageIndex + 1, hit.Text, hit.Lines }))
                    .Take(1000).ToList());
            }
            catch (ArgumentException exception) // a bad pattern
            {
                throw new McpException($"Bad regular expression: {exception.Message}");
            }
            catch (RegexMatchTimeoutException)
            {
                throw new McpException("The regular expression took too long: make it simpler.");
            }
        }

        [McpServerTool(Name = "add_markups", Destructive = false)]
        [Description("Adds markups to a page, all as one step the user can undo. The file is not saved: the user saves it. Each markup has a type and points, each point [x, y] in page points: " +
            "highlight and rectangle: two opposite corners; cloud: two corners of a box, or three or more corners of a polygon; line: start and end; " +
            "arrow: from and to, the head at \"to\" (0.5 pt unless lineWidth is given); pen: two or more points of a stroke; " +
            "text: the top-left corner of the text, and for a note with a leader the point its arrow points at, or a break point in the leader and then that point " +
            "(the leader is 0.5 pt, as in the app: use this for notes rather than separate lines and arrows); " +
            "cadLine: two or more points of a line or polyline drawn as CAD linework, on the CAD layer (closed: true joins the last point to the first); cadCircle: the centre and a point on the circle, on the CAD layer; " +
            "cadDimension: the two points measured and a point the dimension line runs through, on the CAD layer, showing the length at the page's scale (fontSize: its text height on paper); " +
            "cadHatch: three or more corners of an area to hatch, on the CAD layer: pattern lines (the default), crosshatch, solid or ansi31 to ansi38, spacing (points on paper between the lines, 9 by default), angleDegrees (45 by default). " +
            "Hatch an area with cadHatch, never with lines. For linework drawn to scale use cadLine and cadCircle, and set_scale first: at 1:N one real mm is 72 / (25.4 x N) page points. " +
            "For steel sections, fixings, grid lines, section marks and other standard symbols use list_symbols and place_symbols, rather than drawing them. " +
            "Optional: text (for text), color (#RRGGBB; red by default, yellow for highlights), lineWidth (points), fontSize (points, 12 by default), subject (what it means, such as \"UB\"). " +
            "If any markup is wrong, none are added and the error says which. " + Positions)]
        public Task<string> AddMarkups(
            [Description("The markups to add.")] List<AssistantTools.MarkupSpec> markups,
            [Description("Page number from 1; the page on screen if left out.")] int? page = null) => EditMarkups(doc =>
        {
            int pageIndex = window.AssistantPageIndex(doc, page);
            var style = window._settings.Dimension;
            // The page's scale as the status bar shows it: the one set, else the one written on the sheet, else 1:1.
            double mmPerPoint = doc.Loaded.MmPerPointByPage.TryGetValue(pageIndex, out double set) ? set
                : doc.FoundScaleByPage.GetValueOrDefault(pageIndex) ?? DrawingScale.PaperMmPerPoint;
            var dimension = new CadDimensionMarkup
            {
                MmPerPoint = mmPerPoint, Font = window.MarkupLayer.CurrentFont,
                Color = style.Color, LineWidth = style.LineWidth, Ending = style.Ending, TextSize = style.TextSize,
            };
            var added = AssistantTools.ToMarkups(markups ?? [], doc.Loaded.Pages[pageIndex], Author, dimension);
            doc.Loaded.MarkupsByPage[pageIndex].AddRange(added);
            return ([pageIndex], $"added {Count(added.Count)} to page {pageIndex + 1}");
        });

        [McpServerTool(Name = "list_symbols", ReadOnly = true)]
        [Description("The symbol library of the tool palette: steel sections (UB, UC, PFC, EA angles, CHS, RHS, SHS and more), timber, fixings, grid lines, section marks, " +
            "break lines and the user's own. Each with its name for place_symbols, its folder, its size (width and height in real mm, or in mm on paper for a paper symbol, " +
            "which is the same size at any scale), and whether a length or depth can be given. At most 300 are listed: narrow it down with search.")]
        public async Task<object> ListSymbols(
            [Description("Only symbols whose name or folder holds every word of this, such as \"UB 305\" or \"EA 100x100\".")] string? search = null)
        {
            var places = await window.Dispatcher.InvokeAsync(window.SymbolPlaces);
            var words = (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var found = await Task.Run(() => ReadLibrary(places)
                .Where(symbol => words.All(word => $"{symbol.Folder} {symbol.File.Name}".Contains(word, StringComparison.OrdinalIgnoreCase)))
                .ToList());
            return new
            {
                count = found.Count,
                symbols = found.Take(300).Select(symbol =>
                {
                    var points = symbol.File.Drawing!.Polylines.SelectMany(line => line.Points)
                        .Concat(symbol.File.Drawing.Circles.SelectMany(circle => new[] { new DxfPoint(circle.Center.X - circle.Radius, circle.Center.Y - circle.Radius), new DxfPoint(circle.Center.X + circle.Radius, circle.Center.Y + circle.Radius) }))
                        .ToList();
                    return new
                    {
                        name = symbol.File.Name, folder = symbol.Folder, paper = symbol.File.Drawing.Paper,
                        widthMm = points.Count == 0 ? 0 : Math.Round(points.Max(p => p.X) - points.Min(p => p.X), 1),
                        heightMm = points.Count == 0 ? 0 : Math.Round(points.Max(p => p.Y) - points.Min(p => p.Y), 1),
                        lengthMm = symbol.File.Drawing.Length, depthMm = symbol.File.Drawing.Depth,
                    };
                }),
            };
        }

        [McpServerTool(Name = "place_symbols", Destructive = false)]
        [Description("Places symbols from the library (names from list_symbols) on a page as the tool palette does: CAD linework in black on the CAD layer, at the page's scale, " +
            "a section with its centre lines and hatch. All as one step the user can undo. Each goes with the middle of its extents at x, y (page points), " +
            "turned anticlockwise by quarterTurns x 90° (a steel section as listed stands upright: 1 lays it on its side). " +
            "length and depth (real mm) set those of symbols that have them, such as bolts. The page needs a scale (set_scale) unless every symbol is a paper one. " +
            "Gives back the box each one covers, to line up what comes next. If any is wrong, none are placed. " + Positions)]
        public async Task<object> PlaceSymbols(
            [Description("The symbols to place.")] List<AssistantTools.SymbolSpec> symbols,
            [Description("Page number from 1; the page on screen if left out.")] int? page = null)
        {
            if (symbols is not { Count: > 0 }) throw new McpException("Give at least one symbol.");
            if (symbols.Count > 200) throw new McpException("At most 200 symbols at a time.");
            var places = await window.Dispatcher.InvokeAsync(window.SymbolPlaces);
            var library = await Task.Run(() => ReadLibrary(places));
            // Each symbol's drawing, at the length and depth asked for: read off the window's thread, a script can be slow.
            var drawings = await Task.Run(() => symbols.Select((spec, i) =>
            {
                var symbol = library.FirstOrDefault(symbol => string.Equals(symbol.File.Name, spec.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (symbol.File == null) throw new McpException($"Symbol {i + 1}: no symbol is called \"{spec.Name}\". list_symbols gives their names.");
                var drawing = symbol.File.Drawing!;
                if ((spec.Length != null && drawing.Length == null) || (spec.Depth != null && drawing.Depth == null))
                    throw new McpException($"Symbol {i + 1} ({symbol.File.Name}) has no {(spec.Length != null ? "length" : "depth")} to set.");
                if (spec.Length == null && spec.Depth == null) return drawing;
                if (spec.Length is { } length && (!double.IsFinite(length) || length <= 0 || length > 100000)) throw new McpException($"Symbol {i + 1}: length must be from 0 to 100000 mm.");
                if (spec.Depth is { } depth && (!double.IsFinite(depth) || depth <= 0 || depth > 100000)) throw new McpException($"Symbol {i + 1}: depth must be from 0 to 100000 mm.");
                try
                {
                    return SymbolScript.Read(symbol.File.Path, spec.Length ?? drawing.Length, spec.Depth ?? drawing.Depth).Single(other => other.Name == symbol.File.Name).Drawing;
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    throw new McpException($"Symbol {i + 1} ({symbol.File.Name}) can't be drawn: {exception.Message}");
                }
            }).ToList());
            var boxes = new List<AssistantTools.Box>();
            await EditMarkups(doc =>
            {
                int pageIndex = window.AssistantPageIndex(doc, page);
                double? mmPerPoint = doc.Loaded.MmPerPointByPage.TryGetValue(pageIndex, out double set) ? set : doc.FoundScaleByPage.GetValueOrDefault(pageIndex);
                if (mmPerPoint == null && drawings.Any(drawing => !drawing.Paper))
                    throw new McpException($"Page {pageIndex + 1} has no scale: set one with set_scale first.");
                var added = new List<Markup>();
                for (int i = 0; i < symbols.Count; i++)
                {
                    var spec = symbols[i];
                    try
                    {
                        if (!double.IsFinite(spec.X) || !double.IsFinite(spec.Y)) throw new ArgumentException("x and y must be numbers.");
                        var (markups, box) = AssistantTools.PlaceSymbol(drawings[i], doc.Loaded.Pages[pageIndex], new ViewPoint(spec.X, spec.Y),
                            mmPerPoint ?? DrawingScale.PaperMmPerPoint, spec.QuarterTurns, SymbolColor, window.MarkupLayer.CurrentLineWidth);
                        foreach (var markup in markups)
                        {
                            markup.StampNew();
                            markup.Author = Author;
                            markup.Subject = spec.Name.Trim();
                        }
                        added.AddRange(markups);
                        boxes.Add(box);
                    }
                    catch (ArgumentException exception)
                    {
                        throw new ArgumentException($"Symbol {i + 1} ({spec.Name}): {exception.Message}");
                    }
                }
                doc.Loaded.MarkupsByPage[pageIndex].AddRange(added);
                return ([pageIndex], $"placed {symbols.Count} symbol{(symbols.Count == 1 ? "" : "s")} on page {pageIndex + 1}");
            });
            return new { placed = symbols.Select((spec, i) => new { name = spec.Name, bounds = boxes[i] }) };
        }

        /// <summary>Every symbol that can be drawn in the library folders, with its folder as the palette shows it ("Steel\UB").</summary>
        static List<(string Folder, SymbolFile File)> ReadLibrary((string? Root, string Name, string Suffix)[] places) =>
            places.SelectMany(place => ReadSymbolFolder(place.Root, place.Name, place.Suffix))
                .SelectMany(section => section.Files.Select(file => (section.Title, file))
                    .Concat(section.Groups.SelectMany(group => group.Files.Select(file => ($@"{section.Title}\{group.Name}", file)))))
                .Where(symbol => symbol.Item2.Drawing != null)
                .ToList();

        [McpServerTool(Name = "set_scale", Destructive = true)]
        [Description("Sets the drawing scale of a page, or of every page, as 1:ratio. Measurements and new dimensions use it, and it is saved with the file when the user saves. " +
            "Dimensions already drawn keep the scale they were drawn at.")]
        public Task<string> SetScale(
            [Description("The N of 1:N, such as 10 for 1:10.")] double ratio,
            [Description("Page number from 1; the page on screen if left out.")] int? page = null,
            [Description("True to set it on every page.")] bool allPages = false) => window.OnAssistantRequest(doc =>
        {
            if (!double.IsFinite(ratio) || ratio < 0.01 || ratio > 100000) throw new McpException("ratio must be from 0.01 to 100000.");
            int pageIndex = window.AssistantPageIndex(doc, page);
            window.SetScale(DrawingScale.FromRatio(ratio), allPages, pageIndex);
            string done = $"set the scale to {DrawingScale.Describe(DrawingScale.FromRatio(ratio))} on {(allPages ? "every page" : $"page {pageIndex + 1}")}";
            window.NoticeStatus.Text = $"An AI assistant {done}";
            return $"{char.ToUpperInvariant(done[0])}{done[1..]}.";
        });

        [McpServerTool(Name = "list_markups", ReadOnly = true)]
        [Description("The markups on the drawing, the user's and other people's, in stacking order: id, page, type, colour, subject (what it means, such as \"Delete\" or \"Comment\"), text, " +
            "who drew and last changed it and when, its bounds, and its points (in the order add_markups takes them, for the types it knows). " +
            "Ids stay the same until the user undoes or redoes: then list again. At most 500 are returned. " + Positions)]
        public Task<object> ListMarkups(
            [Description("Page number from 1; every page if left out.")] int? page = null,
            [Description("Only this type: highlight, rectangle, cloud, line, arrow, pen, text, measure, cadLine, cadCircle, cadDimension, cadHatch or placedSheet.")] string? type = null,
            [Description("Only markups with this subject.")] string? subject = null,
            [Description("Only markups drawn or last changed by someone whose name contains this.")] string? author = null) => window.OnAssistantRequest(doc =>
        {
            var markups = AssistantTools.ListMarkups(doc.Loaded, page == null ? null : window.AssistantPageIndex(doc, page), type, subject, author);
            return (object)new { count = markups.Count, markups = markups.Take(500) };
        });

        [McpServerTool(Name = "update_markups", Destructive = true)]
        [Description("Changes markups by id (from list_markups), all as one step the user can undo. Only the values given change: color (#RRGGBB), lineWidth (points), " +
            "subject (empty to clear it), text and fontSize (text and clouds only), moveBy ([dx, dy] in page points, y down). " +
            "To reshape a markup, delete it and add a new one. If any change is wrong, none are made and the error says which. " + Positions)]
        public Task<string> UpdateMarkups([Description("The changes, one per markup.")] List<AssistantTools.MarkupChange> changes) => EditMarkups(doc =>
        {
            var pages = AssistantTools.UpdateMarkups(doc.Loaded, changes ?? [], Author);
            return (pages, $"changed {Count(changes?.Count ?? 0)}");
        });

        [McpServerTool(Name = "delete_markups", Destructive = true)]
        [Description("Deletes markups by id (from list_markups), all as one step the user can undo. If any id is not found, none are deleted.")]
        public Task<string> DeleteMarkups([Description("The ids of the markups to delete.")] List<string> ids) => EditMarkups(doc =>
        {
            var pages = AssistantTools.DeleteMarkups(doc.Loaded, ids ?? []);
            return (pages, $"deleted {Count(ids?.Count ?? 0)}");
        });

        static string Author => $"{Environment.UserName} (AI)";

        static string Count(int count) => $"{count} markup{(count == 1 ? "" : "s")}";

        /// <summary>Makes a change to the markups as one undo step, and tells the user in the status bar.</summary>
        Task<string> EditMarkups(Func<DocumentTab, (List<int> Pages, string Done)> edit) => window.OnAssistantRequest(doc =>
        {
            if (doc.Loaded.ViewOnlyReason is { } reason) throw new McpException($"Markups can't be changed: {reason}");
            if (doc.ComparePdf != null) throw new McpException("Markups can't be changed while the user is comparing revisions.");
            window.MarkupLayer.FinishTextEditing();
            (List<int> Pages, string Done) result;
            try
            {
                result = edit(doc);
            }
            catch (ArgumentException exception)
            {
                throw new McpException(exception.Message);
            }
            window.CommitPages(result.Pages);
            window.NoticeStatus.Text = $"An AI assistant {result.Done}: Undo takes it back";
            return $"{char.ToUpperInvariant(result.Done[0])}{result.Done[1..]}.";
        });
    }
}
