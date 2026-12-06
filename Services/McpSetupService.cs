using System.Diagnostics;
using System.Text.Json;

namespace ScopePilot.Services;

public sealed record McpSetupResult(bool Success, IReadOnlyList<string> Messages);

public sealed class McpSetupService
{
    public async Task<McpSetupResult> ConfigureAsync()
    {
        var messages = new List<string>();
        var codex = FindLatest(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenAI", "Codex", "bin"), "codex.exe");
        if (codex is null) messages.Add("Codex CLIが見つかりません。");
        var servers = ResolveServers(messages);
        if (messages.Count > 0) return new(false, messages);

        messages.Add(await EnsureServerAsync(codex!, "playwright", servers["playwright"], null));
        messages.Add(await EnsureServerAsync(codex!, "burp", servers["burp"], null));

        var success = messages.All(x => x.StartsWith("[OK]", StringComparison.Ordinal));
        return new(success, messages);
    }

    // Claude Code receives the same servers through a per-run --mcp-config file instead of a global registration.
    public async Task<McpSetupResult> WriteClaudeConfigAsync(string runDirectory)
    {
        var messages = new List<string>();
        if (ClaudeCli.FindExecutable() is null) messages.Add("Claude Code CLIが見つかりません。");
        // Burp history is optional for exploration. Without a listening Burp MCP server the run continues
        // with Playwright only, and the user is told before it starts.
        var burpReachable = await BurpEndpoints.IsReachableAsync(BurpEndpoints.Mcp, TimeSpan.FromSeconds(2));
        var servers = ResolveServers(messages, burpReachable);
        if (messages.Count > 0) return new(false, messages);
        var path = Path.Combine(runDirectory, ClaudeConfigFileName);
        await File.WriteAllTextAsync(path, BuildClaudeConfig(servers), new System.Text.UTF8Encoding(false));
        messages.Add("[OK] playwright: Claude用の実行設定を作成しました。");
        messages.Add(burpReachable
            ? "[OK] burp: Claude用の実行設定を作成しました。"
            : $"[注意] burp: Burp MCP（{BurpEndpoints.Mcp}）に接続できないため、Burp履歴を使わずに探索します。履歴が必要な場合はBurpのMCP Server拡張を有効にして再実行してください。");
        return new(true, messages);
    }

    public const string ClaudeConfigFileName = "claude-mcp.json";

    internal static bool ClaudeConfigHasBurp(string runDirectory)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(runDirectory, ClaudeConfigFileName)));
            return document.RootElement.GetProperty("mcpServers").TryGetProperty("burp", out _);
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException) { return false; }
    }

    internal static string BuildClaudeConfig(IReadOnlyDictionary<string, IReadOnlyList<string>> servers) => JsonSerializer.Serialize(new
    {
        mcpServers = servers.ToDictionary(x => x.Key, x => new { type = "stdio", command = x.Value[0], args = x.Value.Skip(1).ToArray() })
    }, new JsonSerializerOptions { WriteIndented = true });

    private static Dictionary<string, IReadOnlyList<string>> ResolveServers(List<string> messages, bool includeBurp = true)
    {
        var node = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe");
        var java = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "BurpSuite", "jre", "bin", "java.exe");
        var proxy = Path.Combine(AppContext.BaseDirectory, "tools", "mcp-proxy-all.jar");
        var playwrightOutput = Path.Combine(ScopePilotDataPaths.RootDirectory, "playwright");
        var playwrightCli = Path.Combine(AppContext.BaseDirectory, "tools", "playwright-runtime", "node_modules", "@playwright", "mcp", "cli.js");

        if (!File.Exists(node)) messages.Add($"Node.jsが見つかりません: {node}");
        if (includeBurp && !File.Exists(java)) messages.Add($"BurpのJavaが見つかりません: {java}");
        if (includeBurp && !File.Exists(proxy)) messages.Add($"Burp MCPプロキシが見つかりません: {proxy}");
        if (!File.Exists(playwrightCli)) messages.Add($"Playwright MCP本体が見つかりません: {playwrightCli}");
        if (messages.Count == 0) Directory.CreateDirectory(playwrightOutput);

        var servers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["playwright"] = [node, playwrightCli, "--browser", "msedge", "--proxy-server", BurpEndpoints.Proxy,
                "--ignore-https-errors", "--timeout-action", "15000", "--timeout-navigation", "90000",
                "--timeout-settle", "1000", "--output-dir", playwrightOutput]
        };
        if (includeBurp) servers["burp"] = [java, "-jar", proxy, "--sse-url", BurpEndpoints.Mcp];
        return servers;
    }

    private static async Task<string> EnsureServerAsync(string codex, string name, IReadOnlyList<string> command,
        IReadOnlyDictionary<string, string>? environment)
    {
        var existing = await RunCodexAsync(codex, ["mcp", "get", name, "--json"]);
        if (existing.ExitCode == 0 && MatchesConfiguration(existing.Output, command, environment))
            return $"[OK] {name}: 必要な設定で登録済みです。";

        if (existing.ExitCode == 0)
        {
            var removed = await RunCodexAsync(codex, ["mcp", "remove", name]);
            if (removed.ExitCode != 0) return $"[失敗] {name}: 既存設定を更新できません。{FirstUsefulLine(removed.Error, removed.Output)}";
        }

        var arguments = new List<string> { "mcp", "add", name };
        if (environment is not null)
        {
            foreach (var item in environment)
            {
                arguments.Add("--env");
                arguments.Add($"{item.Key}={item.Value}");
            }
        }
        arguments.Add("--");
        arguments.AddRange(command);
        var added = await RunCodexAsync(codex, arguments);
        if (added.ExitCode == 0) return $"[OK] {name}: Codexへ登録しました。";
        return $"[失敗] {name}: {FirstUsefulLine(added.Error, added.Output)}";
    }

    internal static bool MatchesConfiguration(string json, IReadOnlyList<string> command,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.False) return false;
            var transport = root.GetProperty("transport");
            if (transport.GetProperty("type").GetString() != "stdio" ||
                !string.Equals(transport.GetProperty("command").GetString(), command[0], StringComparison.OrdinalIgnoreCase))
                return false;
            // Compare complete paths and arguments: marker-only checks kept stale portable paths after installation.
            var arguments = transport.GetProperty("args").EnumerateArray().Select(x => x.GetString()).ToArray();
            if (!arguments.SequenceEqual(command.Skip(1), StringComparer.Ordinal)) return false;
            if (environment is not null)
            {
                var env = transport.GetProperty("env");
                foreach (var pair in environment)
                    if (!env.TryGetProperty(pair.Key, out var value) || value.GetString() != pair.Value) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static async Task<ProcessResult> RunCodexAsync(string codex, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = codex,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        startInfo.Environment["CODEX_HOME"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        startInfo.Environment["HOME"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        startInfo.Environment["USERPROFILE"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return new(-1, string.Empty, "Codex CLIを起動できませんでした。");
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            return new(process.ExitCode, output, error);
        }
        catch (Exception ex) { return new(-1, string.Empty, ex.Message); }
    }

    private static string? FindLatest(string root, string fileName)
    {
        if (!Directory.Exists(root)) return null;
        return Directory.GetFiles(root, fileName, SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private static string FirstUsefulLine(params string[] values) => values
        .SelectMany(x => x.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .FirstOrDefault(x => !x.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase)) ?? "不明なエラー";

    private sealed record ProcessResult(int ExitCode, string Output, string Error);
}
