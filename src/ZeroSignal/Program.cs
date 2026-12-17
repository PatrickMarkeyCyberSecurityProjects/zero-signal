using ZeroSignal.Ai;

namespace ZeroSignal;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        if (Arg("--profile") is string profile && profile.All(char.IsLetterOrDigit)) Settings.Profile = profile;

        // Child modes launched by the Claude CLI: the stdio MCP server that forwards tool calls to
        // the running app, and the pre-tool-use guard that vets Apple Music library changes.
        if (args.Contains("--mcp")) return McpBridge.RunStdioServer();
        if (args.Contains("--guard")) return ToolGuard.Run();

        if (Arg("--probe") is string probeFile)
            return Task.Run(() => Probe.RunAsync(probeFile, args.Contains("--play"))).GetAwaiter().GetResult();

        var opts = new LaunchOptions(
            Design: Arg("--design"),
            Theme: Arg("--theme"),
            ShotFile: Arg("--shot"),
            ShotDelayMs: int.TryParse(Arg("--shot-delay"), out int sd) ? sd : 6000,
            BenchFile: Arg("--bench"),
            BenchSeconds: int.TryParse(Arg("--bench-seconds"), out int bs) ? bs : 20,
            Bounds: Arg("--bounds")?.Split(',').Select(s => int.TryParse(s, out int v) ? v : 0).ToArray(),
            Dev: args.Contains("--dev"),
            Commands: args.Select((a, i) => (a, i)).Where(x => x.a == "--cmd" && x.i + 1 < args.Length).Select(x => args[x.i + 1]).ToArray(),
            LogFile: Arg("--log"),
            ExitAfterMs: int.TryParse(Arg("--exit-after"), out int ea) ? ea : 0);

        using var single = new Mutex(true, "ZeroSignal.SingleInstance" + Settings.Suffix, out bool first);
        if (!first)
        {
            MessageBox.Show("ZERO//SIGNAL is already running.", "ZERO//SIGNAL", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(Settings.Load(), opts));
        return 0;
    }
}
