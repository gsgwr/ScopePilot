using System.IO;
using System.Text.Json;
using ScopePilot.Domain;
using ScopePilot.Services;
using Xunit;

namespace ScopePilot.Tests;

public sealed class BurpProfessionalExportTests
{
    [Fact]
    public async Task SelectedRepresentativePathsBecomeBoundedRulesAndRowsRetainQueryAndMethod()
    {
        var root = Path.Combine(Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new EngagementProject { AllowedOrigins = "https://api.example.test:8443", ForbiddenActions = "通知送信" };
            const string path = "/reports/42/a+b.json";
            project.Candidates.Add(Candidate("GET", path + "?view=small", true));
            project.Candidates.Add(Candidate("POST", path + "?view=large", true));
            project.Candidates.Add(Candidate("GET", "/excluded", false));
            var result = await new BurpProfessionalExportService(root).ExportAsync(project);
            Assert.Equal(2, result.SelectedCount);
            using var config = JsonDocument.Parse(await File.ReadAllTextAsync(result.ScopePath));
            var target = Assert.Single(config.RootElement.EnumerateObject());
            Assert.Equal("target", target.Name);
            var scope = target.Value.GetProperty("scope");
            Assert.True(scope.GetProperty("advanced_mode").GetBoolean());
            Assert.False(scope.TryGetProperty("exclude", out _));
            var rule = Assert.Single(scope.GetProperty("include").EnumerateArray());
            Assert.True(rule.GetProperty("enabled").GetBoolean());
            Assert.Equal("https", rule.GetProperty("protocol").GetString());
            Assert.Equal("^8443$", rule.GetProperty("port").GetString());
            var host = rule.GetProperty("host").GetString()!;
            Assert.Matches(host, "api.example.test");
            Assert.DoesNotMatch(host, "api-example.test");
            var file = rule.GetProperty("file").GetString()!;
            Assert.Matches(file, path);
            // Burp applies the file rule to the path with its query string.
            Assert.Matches(file, path + "?view=small");
            Assert.DoesNotMatch(file, path + "x?view=small");
            // The numeric segment is the one the candidate grouping treats as {id}, so the same structure stays in scope.
            Assert.Matches(file, "/reports/43/a+b.json");
            Assert.DoesNotMatch(file, path + "/child");
            Assert.DoesNotMatch(file, "/reports/42/aaajson");
            Assert.DoesNotMatch(file, "/reports/4/2/a+b.json");
            var rows = await File.ReadAllLinesAsync(result.ChecklistPath);
            Assert.Equal(3, rows.Length);
            Assert.Contains("GeneralizedSegments", rows[0]);
            Assert.Contains("2番目「42」", rows[1]);
            var readme = await File.ReadAllTextAsync(Path.Combine(result.Directory, "README.txt"));
            Assert.Contains("パスの区切りを広げたルール", readme);
            Assert.Contains("2番目「42」", readme);
            Assert.Contains("GET\thttps://api.example.test:8443" + path + "?view=small", rows[1]);
            Assert.Contains("POST\thttps://api.example.test:8443" + path + "?view=large", rows[2]);
            Assert.Contains("通知送信", await File.ReadAllTextAsync(Path.Combine(result.Directory, "README.txt")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static DiagnosticCandidate Candidate(string method, string path, bool selected) => new()
    {
        Selected = selected, Pattern = method + " https://api.example.test:8443/reports/{id}/{value}",
        Representative = new() { Method = method, Url = "https://api.example.test:8443" + path, Role = "担当者" }
    };

    [Fact]
    public async Task ProfessionalApiExportsOnlyAdoptedDraftsAndIncludesScopeAndOperationRestrictions()
    {
        var root = Path.Combine(Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new EngagementProject
            {
                Mode = InputMode.ApiDocument, BurpEdition = BurpEdition.Professional,
                AllowedOrigins = "https://api.example.test:8443", ForbiddenActions = "通知送信"
            };
            project.ApiRequests.Add(new()
            {
                Url = "https://api.example.test:8443/paths/a?view=full", Method = "GET", Selected = true,
                SourceReference = "List API", GuidelineReferences = ["ASVS"]
            });
            project.ApiRequests.Add(new() { Url = "https://outside.example.test/omitted", Selected = false });
            var exporter = new ApiRequestExportService(root);
            var result = await exporter.ExportAsync(project);
            Assert.Equal(1, result.RequestCount);
            var request = Assert.Single(Directory.GetFiles(Path.Combine(result.Directory, "requests")));
            Assert.StartsWith("GET /paths/a?view=full HTTP/1.1", await File.ReadAllTextAsync(request));
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(result.Directory, BurpProfessionalExportService.ScopeFileName)));
            var rule = Assert.Single(json.RootElement.GetProperty("target").GetProperty("scope").GetProperty("include").EnumerateArray());
            Assert.Equal(@"^/paths/a(?:\?.*)?$", rule.GetProperty("file").GetString());
            var manifest = await File.ReadAllTextAsync(Path.Combine(result.Directory, "api-requests.json"));
            Assert.Contains("Professional", manifest);
            Assert.DoesNotContain("omitted", manifest);
            var checklist = await File.ReadAllTextAsync(Path.Combine(result.Directory, "api-request-checklist.tsv"));
            Assert.Contains("ASVS", checklist);
            var guide = await File.ReadAllTextAsync(Path.Combine(result.Directory, "README.txt"));
            Assert.Contains("Paste text from file", guide);
            Assert.Contains("Send to Repeater", guide);
            Assert.Contains("burp-send-requests.cjs", guide);
            Assert.Contains(BurpProfessionalExportService.ScopeFileName, guide);
            Assert.Contains(project.ForbiddenActions, guide);
            project.AllowedOrigins = "https://api.example.test:8443/wrong";
            await Assert.ThrowsAsync<InvalidDataException>(() => exporter.ExportAsync(project));
            Assert.Single(Directory.GetDirectories(Path.Combine(root, project.Id.ToString("N"))));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static string FileRule(string url, string allowed = "https://api.example.test")
    {
        using var config = JsonDocument.Parse(BurpProfessionalExportService.BuildScopeJson([url], allowed));
        return Assert.Single(config.RootElement.GetProperty("target").GetProperty("scope").GetProperty("include").EnumerateArray())
            .GetProperty("file").GetString()!;
    }

    [Theory]
    [InlineData("/v1/orders/ORDER_ID", "/v1/orders/5001", "/v1/orders/5001?expand=items")]
    [InlineData("/v1/posts/POST_ID_PLACEHOLDER/comments", "/v1/posts/cP9hmdRbRgFtW3AHr3ndvP/comments", "/v1/posts/7/comments")]
    [InlineData("/v1/users/42", "/v1/users/77", "/v1/users/abc")]
    [InlineData("/v1/items/3fa85f64-5717-4562-b3fc-2c963f66afa6", "/v1/items/0b9e2c6e-1d2f-4a3b-9c8d-7e6f5a4b3c2d", "/v1/items/x")]
    [InlineData("/v1/videos/cP9hmdRbRgFtW3AHr3ndvP", "/v1/videos/Zx81kLmNoPqRsTuV2", "/v1/videos/1")]
    [InlineData("/v1/tokens/%3CTOKEN%3E", "/v1/tokens/real-value", "/v1/tokens/1")]
    [InlineData("/v1/pets/%7BpetId%7D/photos", "/v1/pets/12/photos", "/v1/pets/cat/photos")]
    public void VariableSegmentsMatchOneSegmentOfRealValues(string draftPath, string realPath, string otherRealPath)
    {
        var file = FileRule("https://api.example.test" + draftPath);
        Assert.Contains(ScopePathPattern.AnySegment, file);
        Assert.Matches(file, realPath);
        Assert.Matches(file, otherRealPath);
        Assert.Matches(file, realPath + "?a=1&b=/x");
        // A widened segment never spans segments, and the literal parts stay fixed.
        Assert.DoesNotMatch(file, realPath + "/extra");
        Assert.DoesNotMatch(file, realPath.Replace("/v1/", "/v2/"));
        var lastSlash = realPath.LastIndexOf('/');
        Assert.DoesNotMatch(file, realPath.Insert(lastSlash, "/nested"));
        Assert.DoesNotMatch(file, "/v1");
        Assert.DoesNotMatch(file, "/v1/other/5001");
        Assert.DoesNotMatch(file, ".*");
    }

    [Theory]
    [InlineData("/identity/api/auth/v4.0/user/login-with-token")]
    [InlineData("/workshop/api/shop/apply_coupon")]
    [InlineData("/community/api/v2/community/posts/recent")]
    [InlineData("/api/Authenticationv2")]
    public void LiteralSegmentsStayLiteral(string path)
    {
        var file = FileRule("https://api.example.test" + path);
        Assert.DoesNotContain(ScopePathPattern.AnySegment, file);
        Assert.Equal("^" + System.Text.RegularExpressions.Regex.Escape(path) + @"(?:\?.*)?$", file);
    }

    [Fact]
    public void WidenedRulesKeepTheHostPortAndAllowedOrigins()
    {
        using var config = JsonDocument.Parse(BurpProfessionalExportService.BuildScopeJson(
            ["https://api.example.test/v1/orders/ORDER_ID", "https://api.example.test/v1/orders/42"], "https://api.example.test"));
        var rule = Assert.Single(config.RootElement.GetProperty("target").GetProperty("scope").GetProperty("include").EnumerateArray());
        Assert.Equal(@"^api\.example\.test$", rule.GetProperty("host").GetString());
        Assert.DoesNotMatch(rule.GetProperty("host").GetString()!, "other.example.test");
        Assert.Equal("^443$", rule.GetProperty("port").GetString());
        Assert.Throws<InvalidDataException>(() => BurpProfessionalExportService.BuildScopeJson(["https://other.example.test/v1/orders/ORDER_ID"], "https://api.example.test"));
    }

    [Fact]
    public async Task ProfessionalApiExportListsWidenedSegments()
    {
        var root = Path.Combine(Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new EngagementProject { Mode = InputMode.ApiDocument, BurpEdition = BurpEdition.Professional, AllowedOrigins = "https://api.example.test" };
            project.ApiRequests.Add(new() { Url = "https://api.example.test/v1/orders/ORDER_ID", Method = "GET", Selected = true });
            project.ApiRequests.Add(new() { Url = "https://api.example.test/v1/orders", Method = "GET", Selected = true });
            var result = await new ApiRequestExportService(root).ExportAsync(project);
            var rows = await File.ReadAllLinesAsync(Path.Combine(result.Directory, "api-request-checklist.tsv"));
            var columns = rows[0].Split('\t');
            Assert.Equal("3番目「ORDER_ID」", rows[1].Split('\t')[Array.IndexOf(columns, "GeneralizedSegments")]);
            Assert.Equal("なし", rows[2].Split('\t')[Array.IndexOf(columns, "GeneralizedSegments")]);
            Assert.Equal(@"^/v1/orders/[^/]+(?:\?.*)?$", rows[1].Split('\t')[Array.IndexOf(columns, "ScopeFile")]);
            var readme = await File.ReadAllTextAsync(Path.Combine(result.Directory, "README.txt"));
            Assert.Contains("3番目「ORDER_ID」", readme);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CommunityRegexUsesTheSameSegmentRule()
    {
        var root = Path.Combine(Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var project = new EngagementProject { AllowedOrigins = "https://example.test" };
            project.Candidates.Add(new() { Selected = true, Pattern = "GET https://example.test/api/items/{id}",
                Representative = new() { Method = "GET", Url = "https://example.test/api/Items/42?view=1" } });
            var result = await new BurpScopeExportService(root).ExportAsync(project);
            var regex = Assert.Single(await File.ReadAllLinesAsync(result.RegexPath));
            Assert.Matches(regex, "https://example.test/api/Items/77");
            Assert.Matches(regex, "https://example.test/api/Items/77?view=2");
            Assert.DoesNotMatch(regex, "https://example.test/api/Items/77/8");
            Assert.DoesNotMatch(regex, "https://other.test/api/Items/77");
            Assert.DoesNotMatch(regex, "https://example.test/api/Other/77");
            Assert.Contains("3番目「42」", (await File.ReadAllLinesAsync(result.ChecklistPath))[1]);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("https://example.test:8443/x", "https://example.test")]
    [InlineData("http://example.test/x", "https://example.test")]
    [InlineData("https://other.example.test/x", "https://example.test")]
    [InlineData("https://example.test/x", "https://example.test/subpath")]
    [InlineData("https://user:pass@example.test/x", "https://example.test")]
    [InlineData("file:///C:/x", "file:///C:/")]
    public void RejectsInvalidOrOutOfScopeTargets(string url, string allowed) =>
        Assert.Throws<InvalidDataException>(() => BurpProfessionalExportService.BuildScopeJson([url], allowed));

    [Fact]
    public void ScopeHonorsDefaultPortAndEmptySelectionFails()
    {
        Assert.Throws<InvalidOperationException>(() => BurpProfessionalExportService.BuildScopeJson([], "https://example.test"));
        using var config = JsonDocument.Parse(BurpProfessionalExportService.BuildScopeJson(["https://example.test/a"], "https://example.test:443"));
        var rule = Assert.Single(config.RootElement.GetProperty("target").GetProperty("scope").GetProperty("include").EnumerateArray());
        Assert.Equal("^443$", rule.GetProperty("port").GetString());
    }
}
