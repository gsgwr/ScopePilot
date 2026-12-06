using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScopePilot.Domain;
using ScopePilot.Services;
using ScopePilot.ViewModels;
using Xunit;

namespace ScopePilot.Tests;

public sealed class ClaudeIntegrationTests
{
    [Fact]
    public void ModelCatalog_ListsCurrentModels_AndFallsBackToTheDefault()
    {
        Assert.Equal(["claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-2", "claude-fable-5-1"], ClaudeModelCatalog.Models.Select(x => x.Id));
        Assert.Equal(["", "low", "medium", "high", "xhigh", "max"], ClaudeModelCatalog.Efforts.Select(x => x.Id));
        Assert.Equal("high", ClaudeModelCatalog.NormalizeEffort("high"));
        Assert.Equal(ClaudeModelCatalog.DefaultEffort, ClaudeModelCatalog.NormalizeEffort("extreme"));
        Assert.Equal(ClaudeModelCatalog.DefaultEffort, ClaudeModelCatalog.NormalizeEffort(null));
        Assert.Equal("claude-opus-5-5", ClaudeModelCatalog.DefaultModel);
        Assert.Equal("claude-sonnet-5-5", ClaudeModelCatalog.Normalize("claude-sonnet-5-5"));
        Assert.Equal(ClaudeModelCatalog.DefaultModel, ClaudeModelCatalog.Normalize("claude-unknown"));
        Assert.Equal(ClaudeModelCatalog.DefaultModel, ClaudeModelCatalog.Normalize(null));
        var settings = new AiModelSettings();
        Assert.Equal(DocumentAiProvider.Codex, settings.ExplorationProvider);
        Assert.Equal(GuidelineAssessmentMode.Rules, settings.GuidelineAssessment);
    }

    [Fact]
    public void RequestEstimation_PassesTheSelectedModelToClaude_AndKeepsCodexUnchanged()
    {
        var claude = ApiDocumentAiRunner.CreateStartInfo("claude.exe", DocumentAiProvider.Claude, "run", "claude-haiku-5-5");
        var args = claude.ArgumentList.ToList();
        Assert.Equal("claude-haiku-5-5", args[args.IndexOf("--model") + 1]);
        Assert.Equal("", args[args.IndexOf("--tools") + 1]);
        var fallback = ApiDocumentAiRunner.CreateStartInfo("claude.exe", DocumentAiProvider.Claude, "run", "not-a-model").ArgumentList.ToList();
        Assert.Equal(ClaudeModelCatalog.DefaultModel, fallback[fallback.IndexOf("--model") + 1]);
        Assert.DoesNotContain("--model", ApiDocumentAiRunner.CreateStartInfo("codex.exe", DocumentAiProvider.Codex, "run", "claude-haiku-5-5").ArgumentList);
    }

    [Fact]
    public void ClaudeRuns_PassTheSelectedEffort_AndAlignTheCliBackgroundModel()
    {
        var claude = ApiDocumentAiRunner.CreateStartInfo("claude.exe", DocumentAiProvider.Claude, "run", "claude-fable-5-2", "high");
        var args = claude.ArgumentList.ToList();
        Assert.Equal("claude-fable-5-2", args[args.IndexOf("--model") + 1]);
        Assert.Equal("high", args[args.IndexOf("--effort") + 1]);
        Assert.Equal("claude-fable-5-2", claude.Environment["ANTHROPIC_DEFAULT_HAIKU_MODEL"]);
        Assert.Equal("high", claude.Environment["CLAUDE_CODE_EFFORT_LEVEL"]);

        // The model default sends no effort and leaves the inherited effort variable alone.
        var unset = ApiDocumentAiRunner.CreateStartInfo("claude.exe", DocumentAiProvider.Claude, "run", "claude-opus-5-5", "");
        Assert.DoesNotContain("--effort", unset.ArgumentList);
        Assert.Equal("claude-opus-5-5", unset.Environment["ANTHROPIC_DEFAULT_HAIKU_MODEL"]);
        Assert.DoesNotContain("--effort", ApiDocumentAiRunner.CreateStartInfo("claude.exe", DocumentAiProvider.Claude, "run", "claude-opus-5-5", "turbo").ArgumentList);
        var codex = ApiDocumentAiRunner.CreateStartInfo("codex.exe", DocumentAiProvider.Codex, "run", "claude-fable-5-2", "high");
        Assert.DoesNotContain("--effort", codex.ArgumentList);
        Assert.False(codex.Environment.ContainsKey("ANTHROPIC_DEFAULT_HAIKU_MODEL"));

        var exploration = ClaudeExplorationRunner.Arguments("run", "{}", "claude-fable-5-2", "xhigh").ToList();
        Assert.Equal("xhigh", exploration[exploration.IndexOf("--effort") + 1]);
        var guideline = ClaudeCli.StructuredArguments("{}", "claude-fable-5-2", "max").ToList();
        Assert.Equal("claude-fable-5-2", guideline[guideline.IndexOf("--model") + 1]);
        Assert.Equal("max", guideline[guideline.IndexOf("--effort") + 1]);
        Assert.Equal("claude-fable-5-2 / effort high", ClaudeModelCatalog.Describe("claude-fable-5-2", "high"));
    }

    [Fact]
    public void Exploration_GivesClaudeTheSameMcpServers_WithBurpLimitedToHistory()
    {
        var args = ClaudeExplorationRunner.Arguments("run", "{}", "claude-sonnet-5-5").ToList();
        Assert.Equal("claude-sonnet-5-5", args[args.IndexOf("--model") + 1]);
        Assert.Equal(Path.Combine("run", McpSetupService.ClaudeConfigFileName), args[args.IndexOf("--mcp-config") + 1]);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Equal("dontAsk", args[args.IndexOf("--permission-mode") + 1]);
        var allowed = args.Skip(args.IndexOf("--allowedTools") + 1).TakeWhile(x => !x.StartsWith("--", StringComparison.Ordinal)).ToArray();
        var denied = args.Skip(args.IndexOf("--disallowedTools") + 1).TakeWhile(x => !x.StartsWith("--", StringComparison.Ordinal)).ToArray();
        Assert.DoesNotContain("mcp__burp", allowed);
        Assert.DoesNotContain("Bash", allowed);
        Assert.Contains("mcp__burp__get_proxy_http_history", allowed);
        Assert.Contains("mcp__playwright__browser_run_code_unsafe", denied);
        Assert.Contains("WebFetch", denied);
        Assert.Contains("codex-result.json", ClaudeExplorationRunner.ClaudePrompt("prompt"));

        var config = JsonDocument.Parse(McpSetupService.BuildClaudeConfig(new Dictionary<string, IReadOnlyList<string>>
        {
            ["burp"] = ["java.exe", "-jar", "proxy.jar"]
        })).RootElement.GetProperty("mcpServers").GetProperty("burp");
        Assert.Equal("java.exe", config.GetProperty("command").GetString());
        Assert.Equal(["-jar", "proxy.jar"], config.GetProperty("args").EnumerateArray().Select(x => x.GetString()));
    }

    [Theory]
    [InlineData(null, "http://127.0.0.1:8080")]
    [InlineData("", "http://127.0.0.1:8080")]
    [InlineData("http://127.0.0.1:18481", "http://127.0.0.1:18481")]
    [InlineData(" http://localhost:18481/ ", "http://localhost:18481")]
    public void BurpEndpoints_DefaultToTheStandardListener_AndAcceptLoopbackPorts(string? configured, string expected) =>
        Assert.Equal(expected, BurpEndpoints.Resolve(configured, BurpEndpoints.DefaultProxy));

    [Theory]
    [InlineData("http://10.0.0.5:8080")]
    [InlineData("https://127.0.0.1:8080")]
    [InlineData("http://127.0.0.1")]
    [InlineData("http://127.0.0.1:8080/path")]
    [InlineData("127.0.0.1:8080")]
    public void BurpEndpoints_RejectNonLoopbackOrIncompleteValues(string configured) =>
        Assert.Throws<InvalidOperationException>(() => BurpEndpoints.Resolve(configured, BurpEndpoints.DefaultProxy));

    [Fact]
    public void ClaudeExploration_WithoutBurpMcp_ToldToContinueWithoutHistory()
    {
        using var temp = new TempDirectory();
        Assert.False(McpSetupService.ClaudeConfigHasBurp(temp.Path));
        File.WriteAllText(Path.Combine(temp.Path, McpSetupService.ClaudeConfigFileName), McpSetupService.BuildClaudeConfig(
            new Dictionary<string, IReadOnlyList<string>> { ["playwright"] = ["node.exe", "cli.js"] }));
        Assert.False(McpSetupService.ClaudeConfigHasBurp(temp.Path));
        File.WriteAllText(Path.Combine(temp.Path, McpSetupService.ClaudeConfigFileName), McpSetupService.BuildClaudeConfig(
            new Dictionary<string, IReadOnlyList<string>> { ["playwright"] = ["node.exe"], ["burp"] = ["java.exe"] }));
        Assert.True(McpSetupService.ClaudeConfigHasBurp(temp.Path));
        Assert.Contains("Burp MCPに接続できない", ClaudeExplorationRunner.ClaudePrompt("prompt", burpAvailable: false));
        Assert.DoesNotContain("Burp MCPに接続できない", ClaudeExplorationRunner.ClaudePrompt("prompt"));
    }

    [Fact]
    public void ExplorationStream_ReportsProgress_AndReturnsOnlyTheFinalStructuredResult()
    {
        var messages = new List<string>();
        var progress = new SyncProgress(messages);
        Assert.Null(ClaudeExplorationRunner.ReportEvent(
            "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"確認中\"},{\"type\":\"tool_use\",\"name\":\"mcp__playwright__browser_navigate\"}]}}", progress));
        var result = ClaudeExplorationRunner.ReportEvent(
            "{\"type\":\"result\",\"is_error\":false,\"structured_output\":{\"status\":\"completed\",\"findings\":[]}}", progress);
        Assert.Equal("completed", JsonDocument.Parse(result!).RootElement.GetProperty("status").GetString());
        Assert.Equal(["確認中", "Claudeツール: mcp__playwright__browser_navigate"], messages);
    }

    [Fact]
    public void Exploration_PermitsOnlyFileTools_SleepAndTheResumeCleanup_AndReportsRefusals()
    {
        var args = ClaudeExplorationRunner.Arguments("run", "{}", "claude-sonnet-5-5").ToList();
        var allowed = args.Skip(args.IndexOf("--allowedTools") + 1).TakeWhile(x => !x.StartsWith("--", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["Bash(sleep *)", "Bash(rm -f resume.signal human-intervention.json)"], allowed.Where(x => x.StartsWith("Bash", StringComparison.Ordinal)));
        var prompt = ClaudeExplorationRunner.ClaudePrompt("prompt");
        Assert.Contains("Writeツール", prompt);
        Assert.Contains(Environment.NewLine + "rm -f resume.signal human-intervention.json", prompt);

        var messages = new List<string>();
        ClaudeExplorationRunner.ReportEvent(
            "{\"type\":\"result\",\"is_error\":false,\"permission_denials\":[{\"tool_name\":\"Bash\"},{\"tool_name\":\"Bash\"}],\"structured_output\":{}}",
            new SyncProgress(messages));
        Assert.Contains("2回試み", Assert.Single(messages));
        Assert.Contains("（Bash）", messages[0]);
    }

    [Fact]
    public void AuthStatus_ReadsOnlyTheLoginFlag_AndExplainsMissingCredentials()
    {
        Assert.Equal((true, "claude.ai"), ClaudeCli.ParseAuthStatus("{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"email\":\"x@example.com\"}"));
        Assert.Equal((null, ""), ClaudeCli.ParseAuthStatus("not json"));
        var missing = new ClaudeAuthStatus("claude.exe", false, "", false);
        Assert.False(missing.Ready);
        Assert.Contains("ANTHROPIC_API_KEY", missing.Describe());
        Assert.True(new ClaudeAuthStatus("claude.exe", false, "", true).Ready);
        Assert.False(new ClaudeAuthStatus(null, true, "claude.ai", true).Ready);
    }

    [Fact]
    public void GuidelineSchema_OffersOnlyEnabledGuidelines()
    {
        var options = new GuidelineSelectionOptions { Ds221 = false, Aisvs = false };
        var keys = JsonDocument.Parse(ClaudeGuidelineAssessor.Schema(options)).RootElement
            .GetProperty("properties").GetProperty("assessments").GetProperty("items").GetProperty("properties")
            .GetProperty("guidelineReferences").GetProperty("items").GetProperty("properties").GetProperty("key").GetProperty("enum")
            .EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("Asvs", keys);
        Assert.DoesNotContain("Ds221", keys);
        Assert.DoesNotContain("Aisvs", keys);
        var prompt = ClaudeGuidelineAssessor.BuildPrompt(options, ClaudeGuidelineAssessor.BuildInput([Candidate("GET /search")]));
        Assert.Contains("\"id\": \"c1\"", prompt);
        Assert.DoesNotContain("key: Ds221", prompt);
    }

    [Theory]
    [InlineData("c9", "Asvs")]
    [InlineData("c1", "Ds221")]
    public void GuidelineResult_RejectsUnknownIdsAndDisabledGuidelines(string id, string key)
    {
        var options = new GuidelineSelectionOptions { Ds221 = false };
        Assert.Throws<InvalidDataException>(() => ClaudeGuidelineAssessor.ParseResult(Result(id, "採用", key), 1, options));
    }

    [Fact]
    public void GuidelineResult_UpdatesBasis_ButKeepsLockedSelections()
    {
        var options = new GuidelineSelectionOptions();
        var free = Candidate("GET /about");
        var locked = Candidate("GET /admin");
        var batch = new[] { free, locked };
        var json = JsonSerializer.Serialize(new
        {
            status = "completed", summary = "ok",
            assessments = new[]
            {
                new { id = "c1", recommendation = "除外候補", category = "静的画面", confidence = "中", reason = "表示のみ", caution = "", guidelineReferences = new[] { new { key = "Wstg", basis = "入力点なし" } } },
                new { id = "c2", recommendation = "除外候補", category = "管理・権限", confidence = "低", reason = "不明", caution = "認可を確認", guidelineReferences = Array.Empty<object>().Select(_ => new { key = "", basis = "" }).ToArray() }
            }
        });
        var result = ClaudeGuidelineAssessor.ParseResult(json, 2, options);
        Assert.Equal(2, ClaudeGuidelineAssessor.Apply(batch, result, options, "claude-opus-5-5", candidate => candidate != locked));
        Assert.False(free.Selected);
        Assert.Equal("除外候補", free.Decision);
        Assert.Equal("OWASP WSTG 4.2（入力点なし）", free.GuidelineBasis);
        Assert.StartsWith("Claude（claude-opus-5-5）の推定", free.Reason);
        Assert.True(locked.Selected);
        Assert.Equal("管理・権限", locked.Category);
        Assert.Equal("認可を確認", locked.DiagnosticCaution);
        Assert.Contains("採否は変更していません", locked.DecisionTrace);
    }

    [Fact]
    public async Task ModelSelections_AreSavedWithTheProject_AndOldProjectsGetDefaults()
    {
        using var temp = new TempDirectory();
        var store = new ProjectStore(temp.Path);
        var model = new MainViewModel(store, () => Task.FromResult(new ClaudeAuthStatus("claude.exe", true, "claude.ai", false)));
        model.ApiProviderIndex = (int)DocumentAiProvider.Claude;
        model.RequestEstimationModel = "claude-haiku-5-5";
        model.ExplorationProviderIndex = (int)DocumentAiProvider.Claude;
        model.ExplorationModel = "claude-sonnet-5-5";
        model.GuidelineAssessmentIndex = (int)GuidelineAssessmentMode.Claude;
        model.GuidelineModel = "claude-fable-5-1";
        model.RequestEstimationEffort = "high";
        model.ExplorationEffort = "xhigh";
        model.GuidelineEffort = "low";
        model.GuidelineEffort = "unknown-effort";
        Assert.Equal("low", model.GuidelineEffort);
        model.GuidelineModel = "unknown-model";
        Assert.Equal("claude-fable-5-1", model.GuidelineModel);
        Assert.True(model.UsesClaude);
        Assert.Equal("Claude", model.ExplorationAiName);

        await model.AiSettingsSaved;
        var saved = (await store.LoadAsync(model.Project.Id))!;
        Assert.Equal("claude-fable-5-1", saved.Ai.GuidelineModel);
        Assert.Equal("high", saved.Ai.RequestEstimationEffort);
        Assert.Equal("xhigh", saved.Ai.ExplorationEffort);
        Assert.Equal("low", saved.Ai.GuidelineEffort);
        Assert.Equal(DocumentAiProvider.Claude, saved.ApiDocument.Provider);
        Assert.Equal("claude-haiku-5-5", saved.Ai.RequestEstimationModel);
        Assert.Equal(DocumentAiProvider.Claude, saved.Ai.ExplorationProvider);
        Assert.Equal("claude-sonnet-5-5", saved.Ai.ExplorationModel);
        Assert.Equal(GuidelineAssessmentMode.Claude, saved.Ai.GuidelineAssessment);

        var legacyPath = Path.Combine(temp.Path, "legacy.json");
        await File.WriteAllTextAsync(legacyPath, "{\"Name\":\"old\"}");
        var legacy = JsonSerializer.Deserialize<EngagementProject>(await File.ReadAllTextAsync(legacyPath))!;
        Assert.Equal(ClaudeModelCatalog.DefaultModel, legacy.Ai.ExplorationModel);
        Assert.Equal(GuidelineAssessmentMode.Rules, legacy.Ai.GuidelineAssessment);
        Assert.Equal(ClaudeModelCatalog.DefaultEffort, legacy.Ai.RequestEstimationEffort);
    }

    [Fact]
    public async Task RunHistory_SkipsGuidelineAssessmentFolders_AndTreatsAClaudeLogWithoutResultAsFailed()
    {
        using var temp = new TempDirectory();
        var projectId = Guid.NewGuid();
        var project = Path.Combine(temp.Path, projectId.ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ClaudeGuidelineAssessor.DirectoryPrefix + "20260101-000000-000"));
        var run = Directory.CreateDirectory(Path.Combine(project, "20260101-000000-000-run")).FullName;
        await File.WriteAllTextAsync(Path.Combine(run, "claude-run.log"), "exit=1");
        var history = await new RunHistoryService(temp.Path).ListAsync(projectId);
        Assert.Equal("failed", Assert.Single(history).Status);
    }

    [Fact]
    public void SettingsPage_ModelListsChangeTheProjectSettings()
    {
        using var temp = new TempDirectory();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            MainWindow? window = null;
            try
            {
                window = new MainWindow(false);
                var model = new MainViewModel(new ProjectStore(temp.Path),
                    () => Task.FromResult(new ClaudeAuthStatus("claude.exe", false, "", false)));
                window.DataContext = model;
                var root = (FrameworkElement)window.Content;
                var size = new Size(1360, 900);
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                ListBox Named(string name) => Descendants<ListBox>(root).Single(x => AutomationProperties.GetName(x) == name);

                Named("クローリングのAI").SelectedIndex = 1;
                Named("クローリングのClaudeモデル").SelectedValue = "claude-sonnet-5-5";
                Named("ガイドライン適合推定の方式").SelectedIndex = 1;
                Named("ガイドライン適合推定のClaudeモデル").SelectedValue = "claude-haiku-5-5";
                Named("リクエスト推定のClaudeモデル").SelectedValue = "claude-fable-5-2";
                Named("リクエスト推定のClaude effort").SelectedValue = "high";
                Named("ガイドライン適合推定のClaude effort").SelectedValue = "medium";
                Assert.Equal("claude-fable-5-2", model.Project.Ai.RequestEstimationModel);
                Assert.Equal("high", model.Project.Ai.RequestEstimationEffort);
                Assert.Equal("medium", model.Project.Ai.GuidelineEffort);
                Assert.Equal(ClaudeModelCatalog.DefaultEffort, Named("クローリングのClaude effort").SelectedValue);
                Assert.Equal(DocumentAiProvider.Claude, model.Project.Ai.ExplorationProvider);
                Assert.Equal("claude-sonnet-5-5", model.Project.Ai.ExplorationModel);
                Assert.Equal(GuidelineAssessmentMode.Claude, model.Project.Ai.GuidelineAssessment);
                Assert.Equal("claude-haiku-5-5", model.Project.Ai.GuidelineModel);
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                Assert.Contains("ANTHROPIC_API_KEY", model.ClaudeStatusText);

                var snapshotDirectory = Environment.GetEnvironmentVariable("SCOPEPILOT_UI_SNAPSHOTS");
                if (!string.IsNullOrWhiteSpace(snapshotDirectory))
                {
                    var group = Descendants<GroupBox>(root).Single(x => Equals(x.Header, "AIとClaudeモデル"));
                    root.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(group.ActualWidth), (int)Math.Ceiling(group.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    // Draw through a brush so the group's offset inside the page does not shift it out of the image.
                    var visual = new DrawingVisual();
                    using (var context = visual.RenderOpen())
                    {
                        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, group.ActualWidth, group.ActualHeight));
                        context.DrawRectangle(new VisualBrush(group), null, new Rect(0, 0, group.ActualWidth, group.ActualHeight));
                    }
                    bitmap.Render(visual);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    Directory.CreateDirectory(snapshotDirectory);
                    using var stream = File.Create(Path.Combine(snapshotDirectory, "settings-ai-models.png"));
                    encoder.Save(stream);
                }
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                window?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "UI check timed out.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void SettingsPage_RefreshingRoleOptionsKeepsTheSelectedRole()
    {
        using var temp = new TempDirectory();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            MainWindow? window = null;
            try
            {
                window = new MainWindow(false);
                var model = new MainViewModel(new ProjectStore(temp.Path),
                    () => Task.FromResult(new ClaudeAuthStatus("claude.exe", false, "", false)));
                window.DataContext = model;
                var root = (FrameworkElement)window.Content;
                var size = new Size(1360, 900);
                root.Measure(size);
                root.Arrange(new Rect(size));
                root.UpdateLayout();
                model.Project.Roles = "一般利用者";
                model.UpdateRoleOptions();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
                var roles = Descendants<ListBox>(root).Single(x => ReferenceEquals(x.ItemsSource, model.RoleOptions));
                roles.SelectedItem = "一般利用者";
                Assert.Equal("一般利用者", model.Project.ActiveRole);

                // Starting a run refreshes the options; a changed role list rebuilds them.
                model.UpdateRoleOptions();
                Assert.Equal("一般利用者", model.Project.ActiveRole);
                model.Project.Roles = "一般利用者\n管理者";
                model.UpdateRoleOptions();
                Assert.Equal(["未認証", "一般利用者", "管理者"], model.RoleOptions);
                Assert.Equal("一般利用者", model.Project.ActiveRole);
                model.Project.Roles = "管理者";
                model.UpdateRoleOptions();
                Assert.Equal("未認証", model.Project.ActiveRole);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                window?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "UI check timed out.");
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }


    private static string Result(string id, string recommendation, string key) => JsonSerializer.Serialize(new
    {
        status = "completed", summary = "ok",
        assessments = new[] { new { id, recommendation, category = "API", confidence = "中", reason = "理由", caution = "", guidelineReferences = new[] { new { key, basis = "観点" } } } }
    });

    private static DiagnosticCandidate Candidate(string pattern) => new()
    {
        Pattern = pattern, Selected = true, Category = "画面・参照API",
        Representative = new ObservedRequest { Method = "GET", Url = "https://example.test" + pattern.Split(' ')[1], StatusCode = 200, ContentType = "text/html" }
    };

    private sealed class SyncProgress(List<string> messages) : IProgress<string>
    {
        public void Report(string value) => messages.Add(value);
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        public TempDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
