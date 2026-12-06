using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ScopePilot.Domain;

namespace ScopePilot.Services;

// Claude runs through the installed Claude Code CLI, the same way Codex runs through its CLI.
// ScopePilot never stores a key: the CLI uses its own login or the ANTHROPIC_API_KEY environment variable.
public sealed record ClaudeAuthStatus(string? Executable, bool? LoggedIn, string AuthMethod, bool ApiKeyConfigured)
{
    public bool CliFound => Executable is not null;
    public bool Ready => CliFound && (LoggedIn == true || ApiKeyConfigured);

    public string Describe()
    {
        if (!CliFound) return "Claude Code CLIが見つかりません。Claude Code（ネイティブ版）をインストールしてください。";
        if (LoggedIn == true) return $"Claude Code CLIを検出しました（認証: {(string.IsNullOrWhiteSpace(AuthMethod) ? "ログイン済み" : AuthMethod)}）。";
        if (ApiKeyConfigured) return "Claude Code CLIを検出しました。環境変数ANTHROPIC_API_KEYが設定されています。";
        return LoggedIn == false
            ? "Claudeの認証が未設定です。claude auth loginでログインするか、環境変数ANTHROPIC_API_KEYを設定してからScopePilotを再起動してください。"
            : "Claudeの認証状態を確認できませんでした。claude auth statusで確認してください。";
    }
}

public sealed record ClaudeCliResult(int ExitCode, bool Cancelled, string Stdout, string Stderr);

public static class ClaudeCli
{
    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";

    public static string? FindExecutable() => ApiDocumentAiRunner.FindExecutable(DocumentAiProvider.Claude);

    // Only reports whether a key exists. The value is never read into logs or UI.
    public static bool IsApiKeyConfigured() => new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine }
        .Any(target => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ApiKeyVariable, target)));

    public static async Task<ClaudeAuthStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var executable = FindExecutable();
        var apiKey = IsApiKeyConfigured();
        if (executable is null) return new(null, null, string.Empty, apiKey);
        try
        {
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
            };
            foreach (var arg in new[] { "auth", "status", "--json" }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null) return new(executable, null, string.Empty, apiKey);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var (loggedIn, method) = ParseAuthStatus(await stdout);
            return new(executable, loggedIn, method, apiKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new(executable, null, string.Empty, apiKey);
        }
    }

    // Reads only the login flag and method name; account details in the output are ignored.
    internal static (bool? LoggedIn, string Method) ParseAuthStatus(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            bool? loggedIn = root.TryGetProperty("loggedIn", out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean() : null;
            var method = root.TryGetProperty("authMethod", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;
            return (loggedIn, method);
        }
        catch (JsonException) { return (null, string.Empty); }
    }

    // Arguments for a tool-less, structured-output call. Nothing in the run can browse, run commands or use MCP.
    internal static IReadOnlyList<string> StructuredArguments(string schema, string model, string? effort = null) =>
    [
        "--safe-mode", "-p", .. ModelArguments(model, effort), "--output-format", "json", "--json-schema", schema,
        "--settings", "{\"disableAllHooks\":true}", "--tools", "", "--strict-mcp-config", "--mcp-config", "{\"mcpServers\":{}}",
        "--no-session-persistence"
    ];

    internal static IReadOnlyList<string> ModelArguments(string? model, string? effort) =>
        ClaudeModelCatalog.NormalizeEffort(effort) is { Length: > 0 } level
            ? ["--model", ClaudeModelCatalog.Normalize(model), "--effort", level]
            : ["--model", ClaudeModelCatalog.Normalize(model)];

    // The CLI runs small background requests (such as the session title) on the model behind its haiku alias.
    // ANTHROPIC_DEFAULT_HAIKU_MODEL points that alias at the selected model so every request in the run uses it.
    // CLAUDE_CODE_EFFORT_LEVEL outranks --effort, so a value inherited from the user's environment is replaced too.
    internal static void ApplyModelEnvironment(ProcessStartInfo info, string? model, string? effort)
    {
        info.Environment["ANTHROPIC_DEFAULT_HAIKU_MODEL"] = ClaudeModelCatalog.Normalize(model);
        if (ClaudeModelCatalog.NormalizeEffort(effort) is { Length: > 0 } level) info.Environment["CLAUDE_CODE_EFFORT_LEVEL"] = level;
    }

    public static async Task<ClaudeCliResult> RunAsync(string executable, IReadOnlyList<string> arguments, string runDirectory,
        string stdin, CancellationToken cancellationToken, string? model = null, string? effort = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = runDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        if (model is not null) ApplyModelEnvironment(info, model, effort);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Claude Code CLIを起動できませんでした。");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        var cancelled = false;
        try
        {
            await process.StandardInput.WriteAsync(stdin.AsMemory(), cancellationToken);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is OperationCanceledException or IOException)
        {
            cancelled = true;
            Kill(process);
            await process.WaitForExitAsync();
        }
        return new(process.ExitCode, cancelled, await stdoutTask, await stderrTask);
    }

    public static string ExtractStructuredOutput(string stdout) => ApiDocumentAiRunner.ExtractClaudeResult(stdout);

    internal static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
