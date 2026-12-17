using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ZeroSignal.Ai;

/// <summary>
/// The app's own tools, offered to the AI over the Model Context Protocol.
///
/// `ZeroSignal.exe --mcp` is a tiny stdio MCP server that the Claude CLI launches. It holds no
/// logic: each tool call is forwarded over a current-user-only named pipe to the running app,
/// which executes it and replies.
/// </summary>
public static class McpBridge
{
    public static string PipeName => "ZeroSignal.Control" + Settings.Suffix;

    public static readonly JsonArray Tools = JsonNode.Parse("""
    [
      {"name":"now_playing","description":"What the Apple Music app is playing right now (title, artist, album, position), the current listening mode and visualizer preset.","inputSchema":{"type":"object","properties":{}}},
      {"name":"search_catalog","description":"Search the Apple Music catalog. Returns name, artist, album, genre, year, duration and a music.apple.com url for each hit. Use the url with play or queue.","inputSchema":{"type":"object","properties":{"term":{"type":"string","description":"Search words, e.g. 'Daft Punk Derezzed'"},"kind":{"type":"string","enum":["song","album","artist"],"description":"Default song"},"limit":{"type":"integer","description":"1-25, default 5"}},"required":["term"]}},
      {"name":"play","description":"Play something now in the Apple Music app. For a song pass its url AND its exact title; for an album pass only the album url.","inputSchema":{"type":"object","properties":{"url":{"type":"string"},"title":{"type":"string","description":"Exact song title when the url is a song"}},"required":["url"]}},
      {"name":"queue","description":"Play a set of songs in order using Apple Music's own queue. With replace=true (default) the first song starts playing now and the rest are added to the queue; with replace=false every song is appended after what is already queued. Each track takes about 3 seconds to add, so keep sets to 12 songs or fewer.","inputSchema":{"type":"object","properties":{"tracks":{"type":"array","items":{"type":"object","properties":{"url":{"type":"string"},"title":{"type":"string"},"artist":{"type":"string"}},"required":["url","title"]}},"replace":{"type":"boolean"}},"required":["tracks"]}},
      {"name":"transport","description":"Playback control of the Apple Music app.","inputSchema":{"type":"object","properties":{"action":{"type":"string","enum":["play","pause","toggle","next","previous","shuffle","repeat"]}},"required":["action"]}},
      {"name":"set_mode","description":"Switch the listening mode (focus, flow, energy, chill, discover). It changes visualizer pacing and should shape what you select next.","inputSchema":{"type":"object","properties":{"mode":{"type":"string","enum":["focus","flow","energy","chill","discover"]}},"required":["mode"]}},
      {"name":"listening_history","description":"Tracks recently played through this app on this computer, plus the most played artists. Use it to personalise recommendations.","inputSchema":{"type":"object","properties":{"limit":{"type":"integer","description":"Recent tracks to return, default 40"}}}},
      {"name":"visualizer","description":"Control the projectM visualizer: next or previous preset, toggle favourite for the current one, or find presets by name and load the first match.","inputSchema":{"type":"object","properties":{"action":{"type":"string","enum":["next","previous","favorite","find"]},"query":{"type":"string"}},"required":["action"]}}
    ]
    """)!.AsArray();

    // ---------------------------------------------------------------- stdio MCP server (child process)

    public static int RunStdioServer()
    {
        using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        string? line;
        while ((line = stdin.ReadLine()) != null)
        {
            if (line.Length == 0) continue;
            JsonNode? msg;
            try { msg = JsonNode.Parse(line); } catch { continue; }
            if (msg == null) continue;
            JsonNode? id = msg["id"];
            string method = msg["method"]?.GetValue<string>() ?? "";
            if (id == null) continue;                      // notifications need no reply

            JsonNode? result = null; JsonObject? error = null;
            switch (method)
            {
                case "initialize":
                    result = new JsonObject
                    {
                        ["protocolVersion"] = msg["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18",
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "zerosignal", ["version"] = "1.0.0" },
                    };
                    break;
                case "ping":
                    result = new JsonObject();
                    break;
                case "tools/list":
                    result = new JsonObject { ["tools"] = Tools.DeepClone() };
                    break;
                case "tools/call":
                    string name = msg["params"]?["name"]?.GetValue<string>() ?? "";
                    JsonNode args = msg["params"]?["arguments"]?.DeepClone() ?? new JsonObject();
                    (bool ok, string text) = CallApp(name, args);
                    result = new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                        ["isError"] = !ok,
                    };
                    break;
                default:
                    error = new JsonObject { ["code"] = -32601, ["message"] = "Method not found: " + method };
                    break;
            }
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
            if (error != null) reply["error"] = error; else reply["result"] = result;
            stdout.WriteLine(reply.ToJsonString());
        }
        return 0;
    }

    private static (bool ok, string text) CallApp(string name, JsonNode args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            var enc = new UTF8Encoding(false);
            using var writer = new StreamWriter(pipe, enc, 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            using var reader = new StreamReader(pipe, enc, false, 4096, leaveOpen: true);
            writer.WriteLine(new JsonObject { ["name"] = name, ["args"] = args }.ToJsonString());
            string? reply = reader.ReadLine();
            if (reply == null) return (false, "ZERO//SIGNAL closed the connection.");
            var node = JsonNode.Parse(reply)!;
            return (node["ok"]?.GetValue<bool>() ?? false, node["text"]?.GetValue<string>() ?? "");
        }
        catch (TimeoutException) { return (false, "ZERO//SIGNAL is not running."); }
        catch (Exception ex) { return (false, "Tool bridge error: " + ex.Message); }
    }

    // ---------------------------------------------------------------- pipe server (inside the app)

    public static void StartPipeServer(Func<string, JsonNode, Task<(bool ok, string text)>> handler, CancellationToken stop)
    {
        for (int i = 0; i < 2; i++) _ = Task.Run(() => ServeLoop(handler, stop));
    }

    private static async Task ServeLoop(Func<string, JsonNode, Task<(bool ok, string text)>> handler, CancellationToken stop)
    {
        var enc = new UTF8Encoding(false);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop);
                using var reader = new StreamReader(pipe, enc, false, 4096, leaveOpen: true);
                using var writer = new StreamWriter(pipe, enc, 4096, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                string? line = await reader.ReadLineAsync(stop);
                if (line == null) continue;
                bool ok; string text;
                try
                {
                    var req = JsonNode.Parse(line)!;
                    (ok, text) = await handler(req["name"]!.GetValue<string>(), req["args"] ?? new JsonObject());
                }
                catch (Exception ex) { ok = false; text = "Tool failed: " + ex.Message; }
                await writer.WriteLineAsync(new JsonObject { ["ok"] = ok, ["text"] = text }.ToJsonString());
                pipe.WaitForPipeDrain();
            }
            catch (OperationCanceledException) { return; }
            catch { await Task.Delay(200); }
        }
    }
}
