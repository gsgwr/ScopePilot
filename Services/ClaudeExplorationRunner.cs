using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ScopePilot.Services;

// Runs the same exploration package as CodexExplorationRunner with Claude Code.
// Claude gets the same Playwright and Burp MCP servers and the same tool restrictions.
public sealed class ClaudeExplorationRunner
{
    public const string ResultFileName = "codex-result.json";
    // The only file removal the shared prompt asks for, after a human resumes the run.
    internal const string ResumeCleanupCommand = "rm -f resume.signal human-intervention.json";
    private static readonly string[] AllowedTools =
    [
        "Read", "Write", "Edit", "Glob", "Grep", "Bash(sleep *)", "Bash(" + ResumeCleanupCommand + ")",
        "mcp__playwright", "mcp__burp__get_proxy_http_history", "mcp__burp__get_proxy_http_history_regex"
    ];
    private static readonly string[] DisallowedTools =
    [
        "WebFetch", "WebSearch",
        "mcp__playwright__browser_run_code_unsafe", "mcp__playwright__browser_file_upload",
        "mcp__playwright__browser_drop", "mcp__playwright__browser_drag"
    ];
    private Process? _process;

    internal static IReadOnlyList<string> Arguments(string runDirectory, string schema, string model, string? effort = null)
    {
        List<string> args =
        [
            "-p", .. ClaudeCli.ModelArguments(model, effort), "--output-format", "stream-json", "--verbose",
            "--json-schema", schema, "--settings", "{\"disableAllHooks\":true}",
            "--strict-mcp-config", "--mcp-config", Path.Combine(runDirectory, McpSetupService.ClaudeConfigFileName),
            "--tools", "Read,Write,Edit,Glob,Grep,Bash", "--permission-mode", "dontAsk", "--no-session-persistence",
            "--allowedTools"
        ];
        args.AddRange(AllowedTools);
        args.Add("--disallowedTools");
        args.AddRange(DisallowedTools);
        return args;
    }

    // prompt.md is shared with Codex; this note maps its file contract onto Claude's structured output.
    internal static string ClaudePrompt(string prompt, bool burpAvailable = true) => prompt + Environment.NewLine + """
        この探索はClaude Codeで実行しています。本文中の「Codex」はあなたを指します。
        codex-result.jsonは自分で書かず、同じ内容を指定のJSONスキーマに沿った最終回答として返してください。ScopePilotが最終回答をcodex-result.jsonへ保存します。
        resume.signalを待つ間は sleep 5 で待機してから確認してください。
        ai-observed-requests.jsonl、exploration-summary.json、human-intervention.jsonなどのファイルは、必ずWriteツールで作成・更新してください。Bashで使えるのは sleep と、再開後に resume.signal と human-intervention.json を消す次のコマンドだけです。
        """ + Environment.NewLine + ResumeCleanupCommand + (burpAvailable ? string.Empty : Environment.NewLine +
        "この実行ではBurp MCPに接続できないため、Burp履歴のツールはありません。Burp履歴は取得せず、Playwrightで得た情報だけで続行し、Burp履歴を使えなかったことをlimitationsに記録してください。");

    public async Task<ExplorationRunResult> RunAsync(string runDirectory, string model, IProgress<string> progress,
        Action<string> interventionDetected, CancellationToken cancellationToken, string? effort = null)
    {
        var claude = ClaudeCli.FindExecutable() ?? throw new FileNotFoundException("Claude Code CLIが見つかりません。環境チェックを実行してください。");
        var burpAvailable = McpSetupService.ClaudeConfigHasBurp(runDirectory);
        var prompt = ClaudePrompt(await File.ReadAllTextAsync(Path.Combine(runDirectory, "prompt.md"), cancellationToken), burpAvailable);
        var schema = await File.ReadAllTextAsync(Path.Combine(runDirectory, "result-schema.json"), cancellationToken);
        var resultPath = Path.Combine(runDirectory, ResultFileName);
        var interventionPath = Path.Combine(runDirectory, "human-intervention.json");
        var startInfo = new ProcessStartInfo(claude)
        {
            WorkingDirectory = runDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        foreach (var argument in Arguments(runDirectory, schema, model, effort)) startInfo.ArgumentList.Add(argument);
        ClaudeCli.ApplyModelEnvironment(startInfo, model, effort);

        await using var logFile = new FileStream(Path.Combine(runDirectory, "claude-run.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        await using var logWriter = new StreamWriter(logFile, new UTF8Encoding(false)) { AutoFlush = true };
        var log = TextWriter.Synchronized(logWriter);
        log.WriteLine($"[{DateTimeOffset.Now:O}] Claude Code CLI start: {claude} requested={ClaudeModelCatalog.Describe(model, effort)}");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Claude Code CLIを起動できませんでした。");
        _process = process;
        progress.Report($"Claude探索ジョブを開始しました（{ClaudeModelCatalog.Describe(model, effort)}、PID {process.Id}）。");
        using var registration = cancellationToken.Register(() => CodexExplorationRunner.TryStop(process));
        string? structured = null;
        var stdout = CodexExplorationRunner.ReadLinesAsync(process.StandardOutput, line =>
        {
            log.WriteLine($"[stdout] {line}");
            structured = ReportEvent(line, progress) ?? structured;
        }, cancellationToken);
        var stderr = CodexExplorationRunner.ReadLinesAsync(process.StandardError, line =>
        {
            log.WriteLine($"[stderr] {line}");
            progress.Report($"Claude: {line}");
        }, cancellationToken);
        var monitor = CodexExplorationRunner.MonitorInterventionAsync(process, interventionPath, progress, interventionDetected, cancellationToken);

        var cancelled = false;
        try
        {
            await process.StandardInput.WriteAsync(prompt.AsMemory(), cancellationToken);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is OperationCanceledException or IOException)
        {
            cancelled = true;
            CodexExplorationRunner.TryStop(process);
            await process.WaitForExitAsync();
        }
        finally { _process = null; }

        await Task.WhenAll(CodexExplorationRunner.IgnoreCancellation(stdout), CodexExplorationRunner.IgnoreCancellation(stderr),
            CodexExplorationRunner.IgnoreCancellation(monitor));
        if (!cancelled && structured is not null)
            await File.WriteAllTextAsync(resultPath, structured, new UTF8Encoding(false));
        log.WriteLine($"[{DateTimeOffset.Now:O}] Claude Code CLI exit: {process.ExitCode}; cancelled={cancelled}; structuredOutput={structured is not null}");
        return new(process.ExitCode, cancelled, File.Exists(interventionPath), resultPath);
    }

    public void Stop()
    {
        if (_process is { HasExited: false } process) CodexExplorationRunner.TryStop(process);
    }

    // Returns the structured result when the line is the final result event.
    internal static string? ReportEvent(string line, IProgress<string> progress)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = root.TryGetProperty("type", out var typeValue) ? typeValue.GetString() : null;
            if (type == "assistant" && root.TryGetProperty("message", out var message) &&
                message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    var blockType = block.TryGetProperty("type", out var b) ? b.GetString() : null;
                    if (blockType == "text" && block.TryGetProperty("text", out var text) && !string.IsNullOrWhiteSpace(text.GetString()))
                        progress.Report(text.GetString()!);
                    else if (blockType == "tool_use" && block.TryGetProperty("name", out var name))
                        progress.Report($"Claudeツール: {name.GetString()}");
                }
            }
            else if (type == "result")
            {
                if (root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True)
                    progress.Report("Claudeエラー: 実行ログ（claude-run.log）を確認してください。");
                if (root.TryGetProperty("permission_denials", out var denials) && denials.ValueKind == JsonValueKind.Array && denials.GetArrayLength() > 0)
                    progress.Report($"Claudeが許可されていない操作を{denials.GetArrayLength()}回試み、ScopePilotの設定で拒否されました（" +
                        string.Join("、", denials.EnumerateArray().Select(x => x.TryGetProperty("tool_name", out var n) ? n.GetString() : null)
                            .Where(x => !string.IsNullOrEmpty(x)).Distinct()) + "）。結果の制約と実行ログ（claude-run.log）を確認してください。");
                if (root.TryGetProperty("structured_output", out var output) && output.ValueKind == JsonValueKind.Object)
                    return output.GetRawText();
            }
        }
        catch (JsonException) { progress.Report(line); }
        return null;
    }
}
