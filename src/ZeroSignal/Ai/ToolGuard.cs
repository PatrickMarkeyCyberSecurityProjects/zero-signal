using System.Text;
using System.Text.Json;

namespace ZeroSignal.Ai;

/// <summary>
/// A deterministic check that runs before every Apple Music API tool call (Claude Code
/// PreToolUse hook: `ZeroSignal.exe --guard`).
///
/// Track titles, playlist names and descriptions come from the internet and reach the model, so
/// a crafted title could try to talk it into damaging the library ("prompt injection"). The
/// model's judgement is not the safeguard: actions that delete or remove are refused here unless
/// the listener's own typed request contained a delete/remove word, which the app signals to this
/// process through an environment variable that tool results cannot influence.
/// </summary>
public static class ToolGuard
{
    public const string AllowVariable = "ZEROSIGNAL_ALLOW_DESTRUCTIVE";
    private static readonly string[] Destructive = { "delete", "remove", "clear", "reset", "logout", "unlove" };

    /// <summary>True when the listener's own words ask for something to be deleted or removed.</summary>
    public static bool ListenerAskedToDelete(string typed) =>
        System.Text.RegularExpressions.Regex.IsMatch(typed, @"\b(delete|remove|unfavou?rite|unlove|clear out)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static int Run()
    {
        try
        {
            using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            using var doc = JsonDocument.Parse(stdin.ReadToEnd());
            var root = doc.RootElement;
            string tool = root.TryGetProperty("tool_name", out var t) ? t.GetString() ?? "" : "";
            if (!tool.StartsWith("mcp__apple-music__")) return 0;

            // Fail closed: a call whose action cannot be read is treated as destructive.
            string action = root.TryGetProperty("tool_input", out var input) && input.ValueKind == JsonValueKind.Object &&
                            input.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
                ? a.GetString()!.ToLowerInvariant() : "unreadable";
            bool destructive = action == "unreadable" || Destructive.Any(action.Contains);
            if (!destructive || Environment.GetEnvironmentVariable(AllowVariable) == "1") return 0;

            Console.Error.WriteLine($"Blocked by ZERO//SIGNAL: '{action}' changes or deletes library content and the listener did not ask for that in their own words. Do not retry; tell the listener to ask explicitly (for example \"delete the playlist ...\").");
            return 2;       // exit code 2 = block the tool call and show the reason to the model
        }
        catch
        {
            Console.Error.WriteLine("Blocked by ZERO//SIGNAL: the tool call could not be inspected.");
            return 2;
        }
    }
}
