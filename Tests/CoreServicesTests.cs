using System.IO;
using System.IO.Compression;
using System.Text.Json;
using ScopePilot.Domain;
using ScopePilot.Services;
using Xunit;

namespace ScopePilot.Tests;

public sealed class CoreServicesTests
{
    [Theory]
    [InlineData("https://example.test/news110328/", "https://example.test/news120702/")]
    [InlineData("https://example.test/posts/2026-09-26", "https://example.test/posts/2025-01-02")]
    [InlineData("https://example.test/items/12345", "https://example.test/items/98765")]
    public void UrlPatterns_GroupCmsGeneratedPages(string left, string right) =>
        Assert.Equal(UrlPatternNormalizer.NormalizeForSelection(left), UrlPatternNormalizer.NormalizeForSelection(right));

    [Fact]
    public void RequestIdentity_PreservesAuthenticationRole()
    {
        var anonymous = new ObservedRequest { Method = "GET", Url = "https://example.test/account", Role = "未認証" };
        var user = new ObservedRequest { Method = "GET", Url = "https://example.test/account", Role = "一般ユーザー" };
        Assert.NotEqual(ObservedRequestIdentity.Build(anonymous), ObservedRequestIdentity.Build(user));
    }

    [Fact]
    public async Task AiInput_ExcludesStaticAssets_AndKeepsStartUrl()
    {
        using var temp = new TempDirectory();
        await WriteEngagementAsync(temp.Path, "未認証");
        await File.WriteAllLinesAsync(Path.Combine(temp.Path, "fast-observed-requests.jsonl"),
        [
            JsonSerializer.Serialize(new { method = "GET", url = "https://example.test/", statusCode = 200, contentType = "text/html", role = "未認証", pageInspected = true, formCount = 0 }),
            JsonSerializer.Serialize(new { method = "GET", url = "https://example.test/app.css", statusCode = 200, contentType = "text/css", role = "未認証" })
        ]);
        var result = await new AiInputBuilder().BuildAsync(temp.Path);
        Assert.True(result.RequiresAi);
        Assert.Equal(1, result.RequestPatternCount);
        Assert.Equal(1, result.StaticExcluded);
    }

    [Fact]
    public async Task AiInput_RequiresAiForAuthenticatedRole_EvenWithoutRequests()
    {
        using var temp = new TempDirectory();
        await WriteEngagementAsync(temp.Path, "一般ユーザー");
        var result = await new AiInputBuilder().BuildAsync(temp.Path);
        Assert.True(result.RequiresAi);
    }

    [Fact]
    public async Task RunHistory_ComparesNewChangedAndMissingPatterns()
    {
        using var temp = new TempDirectory();
        var projectId = Guid.NewGuid();
        var projectRoot = Path.Combine(temp.Path, projectId.ToString("N"));
        var oldRun = Path.Combine(projectRoot, "old");
        var newRun = Path.Combine(projectRoot, "new");
        Directory.CreateDirectory(oldRun); Directory.CreateDirectory(newRun);
        await WriteRunAsync(oldRun,
            new("GET", "https://example.test/a", 200, "text/html"),
            new("GET", "https://example.test/removed", 200, "text/html"));
        await WriteRunAsync(newRun,
            new("GET", "https://example.test/a", 500, "text/html"),
            new("POST", "https://example.test/new", 200, "application/json"));
        Directory.SetLastWriteTimeUtc(oldRun, DateTime.UtcNow.AddMinutes(-2));
        Directory.SetLastWriteTimeUtc(newRun, DateTime.UtcNow);
        var runs = await new RunHistoryService(temp.Path).ListAsync(projectId);
        Assert.Equal(1, runs[0].NewPatternCount);
        Assert.Equal(1, runs[0].ChangedPatternCount);
        Assert.Equal(1, runs[0].MissingPatternCount);
    }

    [Fact]
    public async Task BurpExport_CombinesCandidatesAndWritesChecklist()
    {
        using var temp = new TempDirectory();
        var project = new EngagementProject { Name = "test", AllowedOrigins = "https://example.test" };
        for (var index = 0; index < 21; index++) project.Candidates.Add(Candidate($"https://example.test/api/item-{(char)('a' + index)}"));
        var result = await new BurpScopeExportService(temp.Path).ExportAsync(project);
        Assert.Equal(2, result.CombinedRegexes.Length);
        Assert.True(File.Exists(result.ChecklistPath));
        Assert.Equal(22, File.ReadAllLines(result.ChecklistPath).Length);
    }

    [Fact]
    public async Task Report_ExportsWithoutFindings()
    {
        using var temp = new TempDirectory();
        var project = new EngagementProject { Name = "report", StartUrl = "https://example.test", AllowedOrigins = "https://example.test" };
        project.Candidates.Add(Candidate(project.StartUrl));
        var result = await new FindingReportService(temp.Path).ExportAsync(project);
        Assert.Equal(0, result.FindingCount);
        Assert.Contains("採用した診断対象候補", await File.ReadAllTextAsync(result.HtmlPath));
        Assert.True(File.Exists(result.CandidateChecklistPath));
    }

    [Fact]
    public async Task Report_ListsAdoptedApiDrafts_WithoutSecrets()
    {
        using var temp = new TempDirectory();
        var project = new EngagementProject { Name = "api", Mode = InputMode.ApiDocument, AllowedOrigins = "https://api.example.test" };
        project.ApiDocument.BaseUrl = "https://api.example.test/v1";
        project.ApiRequests.Add(new()
        {
            Selected = true, Method = "GET", Url = "https://api.example.test/v1/orders/ORDER_ID?token=s3cr3t-query&page=2",
            OperationId = "getOrder", Summary = "注文の取得", SourceReference = "#/paths/~1orders~1{id}/get",
            GuidelineReferences = ["OWASP ASVS 5.0（仕様書「required」） 認証を確認"], Role = "一般ユーザー",
            HeadersText = "Authorization: Bearer <TOKEN>\nCookie: session=cookie-secret", Body = "{\"password\":\"body-secret\"}",
            UnresolvedValues = ["Authorization=Bearer <TOKEN>", "orderId=ORDER_ID（仮値）"]
        });
        project.ApiRequests.Add(new()
        {
            Selected = true, Method = "POST", Url = "https://api.example.test/v1/orders", OperationId = "createOrder",
            Body = "{\"status\":\"IN_PROGRESS\"}", UnresolvedValues = []
        });
        project.ApiRequests.Add(new() { Selected = false, Method = "DELETE", Url = "https://api.example.test/v1/orders/1", OperationId = "deleteOrder" });
        var result = await new FindingReportService(temp.Path).ExportAsync(project);
        Assert.Equal(2, result.ApiRequestCount);
        var json = await File.ReadAllTextAsync(result.JsonPath);
        var html = await File.ReadAllTextAsync(result.HtmlPath);
        var tsv = await File.ReadAllLinesAsync(result.ApiRequestChecklistPath!);
        foreach (var text in new[] { json, html, string.Join('\n', tsv) })
        {
            Assert.Contains("getOrder", text);
            Assert.Contains("createOrder", text);
            Assert.DoesNotContain("deleteOrder", text);
            Assert.Contains("token=***", text);
            Assert.Contains("page=2", text);
            foreach (var secret in new[] { "s3cr3t-query", "cookie-secret", "body-secret", "Authorization: Bearer" })
                Assert.DoesNotContain(secret, text);
        }
        using var document = JsonDocument.Parse(json);
        var items = document.RootElement.GetProperty("selectedApiRequests").EnumerateArray().ToArray();
        Assert.Equal("#/paths/~1orders~1{id}/get", items[0].GetProperty("Source").GetString());
        Assert.Contains("OWASP ASVS 5.0", items[0].GetProperty("GuidelineReferences")[0].GetString());
        Assert.True(items[0].GetProperty("UnresolvedRemaining").GetBoolean());
        var remaining = items[0].GetProperty("RemainingPlaceholders").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("<TOKEN>", remaining);
        Assert.Contains("ORDER_ID", remaining);
        // An enum value in the body is not a placeholder unless generation recorded it as one.
        Assert.False(items[1].GetProperty("UnresolvedRemaining").GetBoolean());
        Assert.Contains("採用したAPIリクエスト（下書き）", html);
        Assert.Contains("残っている", html);
        Assert.Contains("APIベースURL", html);
        Assert.StartsWith("Method\tURL\tOperationId", tsv[0]);
        Assert.Equal(3, tsv.Length);

        var web = await new FindingReportService(temp.Path).ExportAsync(new EngagementProject { Name = "web", AllowedOrigins = "https://example.test" });
        Assert.Null(web.ApiRequestChecklistPath);
        Assert.DoesNotContain("採用したAPIリクエスト", await File.ReadAllTextAsync(web.HtmlPath));
    }

    [Fact]
    public async Task WorkSheets_KeepFormulaLikeTextAsText()
    {
        using var temp = new TempDirectory();
        var project = new EngagementProject { Name = "sheets", StartUrl = "https://example.test", AllowedOrigins = "https://example.test" };
        var candidate = Candidate("https://example.test/api/items");
        candidate.Reason = "=1+1";
        candidate.DiagnosticCaution = "@SUM(A1)";
        project.Candidates.Add(candidate);
        var report = await new FindingReportService(temp.Path).ExportAsync(project);
        var reportRow = File.ReadAllLines(report.CandidateChecklistPath)[1];
        Assert.Contains("\t'=1+1\t'@SUM(A1)\t", reportRow);
        var scope = await new BurpScopeExportService(temp.Path).ExportAsync(project);
        Assert.EndsWith("\t'=1+1\t'@SUM(A1)", File.ReadAllLines(scope.ChecklistPath)[1]);
        Assert.Equal("ok", TsvCell.Clean("ok"));
        Assert.Equal("'-1 a b", TsvCell.Clean("-1\ta\nb"));
    }

    [Fact]
    public async Task DataBackup_IncludesProjectAndRunEvidence()
    {
        using var temp = new TempDirectory();
        var id = Guid.NewGuid();
        Directory.CreateDirectory(Path.Combine(temp.Path, "projects"));
        Directory.CreateDirectory(Path.Combine(temp.Path, "runs", id.ToString("N"), "run-1"));
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "projects", $"{id:N}.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "runs", id.ToString("N"), "run-1", "evidence.jsonl"), "{}\n");
        var backup = await new DataManagementService(temp.Path).CreateBackupAsync(id, "test");
        using var archive = ZipFile.OpenRead(backup);
        Assert.Contains(archive.Entries, x => x.FullName == $"projects/{id:N}.json");
        Assert.Contains(archive.Entries, x => x.FullName.EndsWith("evidence.jsonl"));
    }

    private static DiagnosticCandidate Candidate(string url) => new()
    {
        Selected = true,
        Pattern = $"GET {url}",
        Category = "API",
        Reason = "test",
        DiagnosticCaution = "verify",
        Representative = new ObservedRequest { Method = "GET", Url = url, Role = "未認証", StatusCode = 200, ContentType = "application/json" }
    };

    private static async Task WriteEngagementAsync(string directory, string activeRole)
    {
        var payload = new
        {
            StartUrl = "https://example.test/",
            activeRole,
            adoptedCandidatePatterns = Array.Empty<string>(),
            deferredCandidatePatterns = Array.Empty<string>(),
            guidelines = new GuidelineSelectionOptions()
        };
        await File.WriteAllTextAsync(Path.Combine(directory, "engagement.json"), JsonSerializer.Serialize(payload));
    }

    private static async Task WriteRunAsync(string directory, params RequestStub[] requests)
    {
        await File.WriteAllTextAsync(Path.Combine(directory, "engagement.json"), JsonSerializer.Serialize(new { runStartedAt = DateTimeOffset.Now, activeRole = "未認証" }));
        await File.WriteAllLinesAsync(Path.Combine(directory, "fast-observed-requests.jsonl"), requests.Select(x => JsonSerializer.Serialize(new
        {
            method = x.Method, url = x.Url, statusCode = x.Status, contentType = x.ContentType, role = "未認証", formCount = 0
        })));
        await File.WriteAllTextAsync(Path.Combine(directory, "fast-crawl-summary.json"), "{\"status\":\"completed\",\"observedRequestCount\":2}");
    }

    private sealed record RequestStub(string Method, string Url, int Status, string ContentType);

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        public TempDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch { } }
    }
}
