using System.Text.Json.Nodes;

namespace PurpleStreamPDF.Core.Tests;

public class AssistantBridgeTests
{
    [Fact]
    public void Replies_come_from_an_event_stream_or_a_plain_body()
    {
        Assert.Equal(["{\"id\":1}", "{\"id\":2}"], AssistantBridge.Replies("text/event-stream", "event: message\r\ndata: {\"id\":1}\r\n\r\nevent: message\ndata: {\"id\":2}\n"));
        Assert.Equal(["{\"id\":3}"], AssistantBridge.Replies("application/json", "{\"id\":3}\n"));
        Assert.Empty(AssistantBridge.Replies(null, "")); // a notification's 202
    }

    [Fact]
    public void With_no_window_open_the_tools_are_still_listed_and_a_call_says_to_open_it()
    {
        string tools = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tools, "{\"tools\":[{\"name\":\"get_document\"}]}");
            JsonNode Reply(string request) => JsonNode.Parse(Assert.Single(AssistantBridge.Offline(JsonNode.Parse(request)!.AsObject(), tools)))!;

            Assert.Equal("2025-06-18", Reply("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""")["result"]!["protocolVersion"]!.GetValue<string>());
            Assert.Equal("get_document", Reply("""{"jsonrpc":"2.0","id":"a","method":"tools/list"}""")["result"]!["tools"]![0]!["name"]!.GetValue<string>());
            var call = Reply("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_document"}}""");
            Assert.Equal(2, call["id"]!.GetValue<int>());
            Assert.True(call["result"]!["isError"]!.GetValue<bool>());
            Assert.Empty(AssistantBridge.Offline(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")!.AsObject(), tools));
        }
        finally { File.Delete(tools); }
    }

    [Fact]
    public void Registering_adds_PurpleStream_and_keeps_Claudes_other_settings()
    {
        string config = AssistantBridge.RegisterWithClaude("""{"mcpServers":{"other":{"command":"x"}},"preferences":{"a":1}}""", @"C:\Apps\PurpleStreamPDF.exe");
        var root = JsonNode.Parse(config)!;
        Assert.Equal("x", root["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal(1, root["preferences"]!["a"]!.GetValue<int>());
        Assert.Equal(@"C:\Apps\PurpleStreamPDF.exe", root["mcpServers"]!["purplestream"]!["command"]!.GetValue<string>());
        Assert.Equal("--mcp", root["mcpServers"]!["purplestream"]!["args"]![0]!.GetValue<string>());
        Assert.Contains("purplestream", AssistantBridge.RegisterWithClaude(null, "p.exe"));
    }

    [Fact]
    public void Unregistering_removes_only_PurpleStream()
    {
        string config = AssistantBridge.RegisterWithClaude("""{"mcpServers":{"other":{"command":"x"}},"preferences":{"a":1}}""", "p.exe");
        var root = JsonNode.Parse(AssistantBridge.UnregisterFromClaude(config)!)!;
        Assert.Null(root["mcpServers"]!["purplestream"]);
        Assert.Equal("x", root["mcpServers"]!["other"]!["command"]!.GetValue<string>());
        Assert.Equal(1, root["preferences"]!["a"]!.GetValue<int>());
        Assert.Null(AssistantBridge.UnregisterFromClaude("""{"a":1}""")); // not there: nothing to write
        Assert.Null(AssistantBridge.UnregisterFromClaude("""{"mcpServers":{"other":{}}}"""));
        Assert.Null(AssistantBridge.UnregisterFromClaude(""));
    }
}
