using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ZeroSignal.Ai;

public sealed record AiEvent(string Kind, string Text);     // kind: status | tool | text | done | error

/// <summary>
/// The AI DJ. Reuses the locally installed Claude Code CLI in headless mode, so it runs on the
/// listener's existing Claude sign-in (no API key is stored by this app). The CLI is locked
/// down: no built-in tools, no file or shell access, and only two MCP servers: this app's own
/// tools and the Apple Music API server.
/// </summary>
public sealed class AiEngine
{
    private readonly string _workDir = Path.Combine(Settings.Dir, "ai");
    private string? _sessionId;
    private Process? _running;

    public string? CliPath { get; private set; }
    public string CliVersion { get; private set; } = "";
    public string State { get; private set; } = "offline";       // offline | standby | thinking | online | error
    public string Model { get; set; } = "sonnet";
    public string LastDetail { get; private set; } = "";
    public Dictionary<string, string> McpStatus { get; } = new();
    public bool AppleApiSignedIn { get; private set; }
    public string AppleApiDetail { get; private set; } = "not checked";
    public event Action? StateChanged;

    public async Task DetectAsync()
    {
        CliPath = FindOnPath("claude.exe") ?? FindOnPath("claude.cmd");
        if (CliPath == null) { Set("offline", "Claude Code CLI not found on PATH"); return; }
        try
        {
            var (code, output) = await RunAsync(CliPath, new[] { "--version" }, 15000);
            CliVersion = code == 0 ? output.Trim().Split('\n')[0].Trim() : "";
        }
        catch { }
        Set("standby", CliVersion);
        _ = CheckAppleApiAsync();
    }

    /// <summary>Asks the Apple Music MCP server's own CLI whether it is signed in.</summary>
    public async Task CheckAppleApiAsync()
    {
        string? uvx = FindOnPath("uvx.exe");
        if (uvx == null) { AppleApiSignedIn = false; AppleApiDetail = "uvx not installed"; StateChanged?.Invoke(); return; }
        try
        {
            var (_, output) = await RunAsync(uvx, new[] { "applemusic-mcp", "status" }, 60000);
            string api = output.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("API:"))?.Trim() ?? "";
            AppleApiSignedIn = api.Length > 0 && !api.Contains("not configured", StringComparison.OrdinalIgnoreCase);
            AppleApiDetail = AppleApiSignedIn ? "signed in" : "sign-in required";
        }
        catch { AppleApiSignedIn = false; AppleApiDetail = "status check failed"; }
        StateChanged?.Invoke();
    }

    public void ResetConversation() => _sessionId = null;

    public void Abort()
    {
        try { _running?.Kill(true); } catch { }
    }

    public async Task AskAsync(string prompt, string systemPrompt, bool allowDestructive, Action<AiEvent> emit)
    {
        if (CliPath == null) { emit(new AiEvent("error", "AI engine offline: the Claude Code CLI was not found. Install it, then restart.")); return; }
        if (State == "thinking") { emit(new AiEvent("error", "AI engine is busy. Type 'abort' to cancel the running request.")); return; }

        Directory.CreateDirectory(_workDir);
        string exe = Environment.ProcessPath!;
        var servers = new JsonObject
        {
            ["zerosignal"] = new JsonObject { ["command"] = exe, ["args"] = Settings.Profile.Length > 0 ? new JsonArray("--mcp", "--profile", Settings.Profile) : new JsonArray("--mcp") },
        };
        string? uvx = FindOnPath("uvx.exe");
        if (uvx != null)
            servers["apple-music"] = new JsonObject { ["command"] = uvx, ["args"] = new JsonArray("applemusic-mcp", "serve", "--level", "api") };
        string mcpFile = Path.Combine(_workDir, "mcp.json");
        File.WriteAllText(mcpFile, new JsonObject { ["mcpServers"] = servers }.ToJsonString());
        string promptFile = Path.Combine(_workDir, "system-prompt.txt");
        File.WriteAllText(promptFile, systemPrompt);

        // Every Apple Music API call is vetted by ToolGuard before it runs (see ToolGuard.cs).
        string guardFile = Path.Combine(_workDir, "guard-settings.json");
        string guardCommand = $"\"{exe.Replace('\\', '/')}\" --guard";
        File.WriteAllText(guardFile, new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["PreToolUse"] = new JsonArray(new JsonObject
                {
                    ["matcher"] = "mcp__apple-music__.*",
                    ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = guardCommand }),
                }),
            },
        }.ToJsonString());

        var args = new List<string>
        {
            "-p", "--output-format", "stream-json", "--verbose",
            "--model", Model,
            "--strict-mcp-config", "--mcp-config", mcpFile,
            "--tools", "",
            "--disable-slash-commands",
            // Only the four Apple Music tools the DJ needs. Its config tool (sign-out, credential reset) and its
            // playback and queue tools are never reachable.
            "--allowedTools", "mcp__zerosignal,mcp__apple-music__catalog,mcp__apple-music__discover,mcp__apple-music__library,mcp__apple-music__playlist",
            "--disallowedTools", "mcp__apple-music__config,mcp__apple-music__playback,mcp__apple-music__queue",
            "--settings", guardFile,
            "--system-prompt-file", promptFile,
        };
        if (_sessionId != null) { args.Add("--resume"); args.Add(_sessionId); }

        var psi = new ProcessStartInfo
        {
            WorkingDirectory = _workDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (CliPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "cmd.exe"; psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(CliPath); }
        else psi.FileName = CliPath;
        foreach (string a in args) psi.ArgumentList.Add(a);
        // Set only from the listener's own typed words; the guard hook inherits it through the CLI.
        psi.Environment[ToolGuard.AllowVariable] = allowDestructive ? "1" : "0";

        Set("thinking", "");
        var sw = Stopwatch.StartNew();
        var stderr = new StringBuilder();
        bool gotResult = false, failed = false;
        try
        {
            using var proc = Process.Start(psi)!;
            _running = proc;
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
            proc.BeginErrorReadLine();
            await proc.StandardInput.WriteAsync(prompt);
            proc.StandardInput.Close();

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            using var reg = timeout.Token.Register(() => { try { proc.Kill(true); } catch { } });
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync()) != null)
            {
                if (line.Length == 0 || line[0] != '{') continue;
                JsonNode? ev;
                try { ev = JsonNode.Parse(line); } catch { continue; }
                switch (ev?["type"]?.GetValue<string>())
                {
                    case "system" when ev["subtype"]?.GetValue<string>() == "init":
                        _sessionId = ev["session_id"]?.GetValue<string>() ?? _sessionId;
                        McpStatus.Clear();
                        foreach (var s in ev["mcp_servers"]?.AsArray() ?? new JsonArray())
                            McpStatus[s?["name"]?.GetValue<string>() ?? "?"] = s?["status"]?.GetValue<string>() ?? "?";
                        StateChanged?.Invoke();
                        break;
                    case "assistant":
                        foreach (var block in ev["message"]?["content"]?.AsArray() ?? new JsonArray())
                        {
                            string? type = block?["type"]?.GetValue<string>();
                            if (type == "text")
                            {
                                string text = block!["text"]?.GetValue<string>()?.Trim() ?? "";
                                if (text.Length > 0) emit(new AiEvent("text", text));
                            }
                            else if (type == "tool_use")
                            {
                                string tool = block!["name"]?.GetValue<string>() ?? "";
                                emit(new AiEvent("tool", DescribeTool(tool, block["input"])));
                            }
                        }
                        break;
                    case "result":
                        gotResult = true;
                        _sessionId = ev["session_id"]?.GetValue<string>() ?? _sessionId;
                        if (ev["is_error"]?.GetValue<bool>() == true)
                        {
                            failed = true;
                            emit(new AiEvent("error", ev["result"]?.GetValue<string>() ?? "The AI engine reported an error."));
                        }
                        break;
                }
            }
            await proc.WaitForExitAsync();
            if (!gotResult)
            {
                failed = true;
                string err; lock (stderr) err = stderr.ToString().Trim();
                emit(new AiEvent("error", err.Length > 0 ? Truncate(err, 400) : $"AI engine exited without a result (code {proc.ExitCode})."));
            }
        }
        catch (Exception ex)
        {
            failed = true;
            emit(new AiEvent("error", "AI engine failed to run: " + ex.Message));
        }
        finally
        {
            _running = null;
            Set(failed ? "error" : "online", $"{sw.Elapsed.TotalSeconds:F1}s");
            emit(new AiEvent("done", $"{sw.Elapsed.TotalSeconds:F1}s"));
        }
    }

    private static string DescribeTool(string tool, JsonNode? input)
    {
        string name = tool.StartsWith("mcp__") ? tool[5..].Replace("__", ".") : tool;
        string detail = "";
        if (input is JsonObject o)
        {
            foreach (string key in new[] { "term", "action", "mode", "title", "query", "url" })
                if (o[key] is JsonValue v) { detail = v.ToString(); break; }
            if (detail.Length == 0 && o["tracks"] is JsonArray t) detail = t.Count + " tracks";
        }
        return detail.Length > 0 ? $"{name}  {Truncate(detail, 70)}" : name;
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private void Set(string state, string detail)
    {
        State = state; LastDetail = detail;
        StateChanged?.Invoke();
    }

    public static string? FindOnPath(string file)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), file);
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", file);
        return File.Exists(local) ? local : null;
    }

    private static async Task<(int code, string output)> RunAsync(string file, string[] args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (file.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) { psi.FileName = "cmd.exe"; psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(file); }
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } return (-1, ""); }
        return (p.ExitCode, await stdout + await stderr);
    }
}
