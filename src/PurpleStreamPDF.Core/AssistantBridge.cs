using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace PurpleStreamPDF.Core;

/// <summary>
/// "PurpleStreamPDF.exe --mcp": what the Claude desktop app starts to reach the open window. Claude talks MCP to it
/// over standard input and output, a message per line, and it hands each message on to the window's own MCP address.
/// While no window is listening it still answers, so Claude keeps the tools and can say what to open.
/// </summary>
public static class AssistantBridge
{
    public const string NotOpen = "PurpleStreamPDF isn't open, or \"Let AI assistants work on the open drawing\" is off in its settings. Open it and try again.";

    public static async Task RunAsync(TextReader input, TextWriter output, Uri address, string toolsFile)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) }; // big page images take a while
        while (await input.ReadLineAsync() is { } line)
        {
            if (line.Trim().Length == 0) continue;
            JsonObject request;
            try { request = JsonNode.Parse(line)!.AsObject(); }
            catch (Exception) { continue; } // not a message: nothing to answer
            foreach (var reply in await Forward(http, address, line) ?? Offline(request, toolsFile))
            {
                if (request["method"]?.GetValue<string>() == "tools/list" && JsonNode.Parse(reply)?["result"] is { } tools)
                    TrySave(toolsFile, tools.ToJsonString());
                await output.WriteLineAsync(reply);
                await output.FlushAsync();
            }
        }
    }

    /// <summary>The window's replies to one message, or null when no window is listening.</summary>
    static async Task<List<string>?> Forward(HttpClient http, Uri address, string message)
    {
        using var post = new HttpRequestMessage(HttpMethod.Post, address) { Content = new StringContent(message, Encoding.UTF8, "application/json") };
        post.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        post.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        try
        {
            using var response = await http.SendAsync(post);
            return Replies(response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException) { return null; }
    }

    /// <summary>The messages in a reply: an event stream's data lines, or a JSON body as it is.</summary>
    public static List<string> Replies(string? mediaType, string body)
    {
        if (mediaType != "text/event-stream") return body.Trim().Length == 0 ? [] : [body.ReplaceLineEndings("").Trim()];
        List<string> replies = [];
        var data = new StringBuilder();
        foreach (var line in body.Split('\n').Select(line => line.TrimEnd('\r')).Append(""))
        {
            if (line.StartsWith("data:")) data.Append(line[5..].TrimStart());
            else if (line.Length == 0 && data.Length > 0)
            {
                replies.Add(data.ToString());
                data.Clear();
            }
        }
        return replies;
    }

    /// <summary>Answers while no window is listening: the tools the window had last time, and a tool call says to open it.</summary>
    public static List<string> Offline(JsonObject request, string toolsFile)
    {
        if (request["id"] is not { } id) return []; // a notification: no reply
        JsonNode result = request["method"]?.GetValue<string>() switch
        {
            "initialize" => new JsonObject
            {
                ["protocolVersion"] = request["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18",
                ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                ["serverInfo"] = new JsonObject { ["name"] = "PurpleStreamPDF", ["version"] = "bridge" },
            },
            "tools/list" => (File.Exists(toolsFile) ? JsonNode.Parse(File.ReadAllText(toolsFile)) : null) ?? new JsonObject { ["tools"] = new JsonArray() },
            "tools/call" => new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = NotOpen }),
                ["isError"] = true,
            },
            _ => new JsonObject(), // ping and the rest
        };
        return [new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result }.ToJsonString()];
    }

    static void TrySave(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        catch (IOException) { } // only a convenience for next time
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Every existing folder where some version of the Claude desktop app keeps claude_desktop_config.json: each
    /// %LOCALAPPDATA%\Claude-Data\claude_* (current versions), each Microsoft Store package's redirected folder, and
    /// %APPDATA%\Claude (older standard installs).
    /// </summary>
    public static IEnumerable<string> ClaudeConfigFolders(string localAppData, string appData)
    {
        static IEnumerable<string> Under(string parent, string pattern) =>
            Directory.Exists(parent) ? Directory.GetDirectories(parent, pattern) : [];
        return Under(Path.Combine(localAppData, "Claude-Data"), "claude_*")
            .Concat(Under(Path.Combine(localAppData, "Packages"), "Claude_*").Select(package => Path.Combine(package, "LocalCache", "Roaming", "Claude")))
            .Append(Path.Combine(appData, "Claude"))
            .Where(Directory.Exists);
    }

    /// <summary>
    /// The folders from <see cref="ClaudeConfigFolders"/> Claude still reads. When Claude moves its settings it leaves a
    /// .user-data-left.* file in the old folder.
    /// </summary>
    public static IEnumerable<string> LiveClaudeConfigFolders(string localAppData, string appData) =>
        ClaudeConfigFolders(localAppData, appData).Where(folder => Directory.GetFiles(folder, ".user-data-left.*").Length == 0);

    /// <summary>
    /// The Claude desktop app's config (claude_desktop_config.json, or null for none yet) with PurpleStreamPDF listed
    /// among its MCP servers, started as <paramref name="exePath"/> --mcp. Everything else in it is kept.
    /// </summary>
    public static string RegisterWithClaude(string? config, string exePath)
    {
        var root = (string.IsNullOrWhiteSpace(config) ? null : JsonNode.Parse(config)) as JsonObject ?? [];
        if (root["mcpServers"] is not JsonObject servers) root["mcpServers"] = servers = [];
        servers["purplestream"] = new JsonObject { ["command"] = exePath, ["args"] = new JsonArray("--mcp") };
        return root.ToJsonString(new() { WriteIndented = true });
    }

    /// <summary>
    /// The Claude desktop app's config without PurpleStreamPDF among its MCP servers, everything else in it kept;
    /// null when it wasn't there, so nothing needs writing.
    /// </summary>
    public static string? UnregisterFromClaude(string config)
    {
        if (string.IsNullOrWhiteSpace(config) || JsonNode.Parse(config) is not JsonObject root) return null;
        if ((root["mcpServers"] as JsonObject)?.Remove("purplestream") != true) return null;
        return root.ToJsonString(new() { WriteIndented = true });
    }
}
