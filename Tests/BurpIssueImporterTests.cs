using System.IO;
using ScopePilot.Domain;
using ScopePilot.Services;
using ScopePilot.ViewModels;
using Xunit;

namespace ScopePilot.Tests;

public sealed class BurpIssueImporterTests
{
    private const string Example = """
        <!DOCTYPE issues [<!ELEMENT issues (issue*)>]>
        <issues><issue><serialNumber>123</serialNumber><name>Example</name>
        <host>https://example.test</host><path><![CDATA[/page]]></path>
        <severity>Information</severity><confidence>Firm</confidence>
        <requestresponse><response>private fixture</response></requestresponse>
        </issue></issues>
        """;

    private static string Issue(string serial, string host, string path, string name, string severity = "<severity>Low</severity>") =>
        $"<issue><serialNumber>{serial}</serialNumber><name>{name}</name><host>{host}</host><path><![CDATA[{path}]]></path>{severity}<confidence>Firm</confidence></issue>";

    [Fact]
    public async Task MapsReportedPathAndOriginalConfidenceToTraceableMetadata()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, Example);
            var result = await BurpIssueImporter.ReadAsync(file, "https://example.test");
            var row = Assert.Single(result.Findings);
            Assert.Empty(result.Excluded);
            Assert.Equal("https://example.test/page", row.AffectedUrls);
            Assert.Equal("Firm", row.Confidence);
            Assert.Contains(Path.GetFileName(file), row.Evidence);
            Assert.Contains("123", row.Evidence);
            Assert.DoesNotContain("private fixture", row.Evidence);
            await File.WriteAllTextAsync(file, "<items/>");
            await Assert.ThrowsAsync<InvalidDataException>(() => BurpIssueImporter.ReadAsync(file, "https://example.test"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task IssuesOutsideTheAllowedOriginsAreExcludedAndListed_WhileOthersAreImported()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "<issues>" +
                Issue("1", "https://example.test", "/inside?q=1", "Inside") +
                Issue("2", "https://other.example.test", "/outside?secret=x", "Other host") +
                Issue("3", "http://example.test", "/plain", "Other scheme") +
                Issue("4", "https://example.test:8443", "/port", "Other port") + "</issues>");
            var result = await BurpIssueImporter.ReadAsync(file, "https://example.test");
            var finding = Assert.Single(result.Findings);
            Assert.Equal("Inside", finding.Title);
            Assert.Equal(3, result.Excluded.Count);
            var other = result.Excluded[0];
            Assert.Equal("https://other.example.test", other.Host);
            Assert.Equal("/outside", other.Path);
            Assert.Equal("Other host", other.Name);
            Assert.Contains(result.Excluded, issue => issue.Host == "http://example.test" && issue.Name == "Other scheme");
            Assert.Contains(result.Excluded, issue => issue.Host == "https://example.test:8443" && issue.Path == "/port");

            // When nothing is in scope, nothing is imported but the file is still read.
            var none = await BurpIssueImporter.ReadAsync(file, "https://another.test");
            Assert.Empty(none.Findings);
            Assert.Equal(4, none.Excluded.Count);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task MalformedIssuesStillStopTheImport_EvenWhenOutsideTheAllowedOrigins()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "<issues>" + Issue("1", "https://example.test", "/inside", "Inside") +
                Issue("2", "https://other.example.test", "/outside", "No severity", severity: "") + "</issues>");
            await Assert.ThrowsAsync<InvalidDataException>(() => BurpIssueImporter.ReadAsync(file, "https://example.test"));
            await File.WriteAllTextAsync(file, "<issues>" + Issue("x", "https://other.example.test", "/outside", "Bad serial") + "</issues>");
            await Assert.ThrowsAsync<InvalidDataException>(() => BurpIssueImporter.ReadAsync(file, "https://example.test"));
            await File.WriteAllTextAsync(file, "<issues><issue>");
            await Assert.ThrowsAnyAsync<Exception>(() => BurpIssueImporter.ReadAsync(file, "https://example.test"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ViewModelShowsExcludedIssues_AndKeepsThemOutOfTheProject()
    {
        var root = Path.Combine(Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        var file = Path.Combine(root, "issues.xml");
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(file, "<issues>" + Issue("1", "https://example.test", "/inside", "Inside") +
                Issue("2", "https://other.example.test", "/outside", "Other host") + "</issues>");
            var model = new MainViewModel(new ProjectStore(Path.Combine(root, "projects")));
            model.Project.AllowedOrigins = "https://example.test";
            model.Project.BurpEdition = BurpEdition.Professional;
            await model.ImportBurpIssuesAsync(file);
            var finding = Assert.Single(model.Project.Findings);
            Assert.Equal("Inside", finding.Title);
            Assert.DoesNotContain(model.Project.Findings, item => item.AffectedUrls.Contains("other.example.test"));
            Assert.DoesNotContain("other.example.test", model.Project.AllowedOrigins);
            Assert.Contains("1件は取り込まずに除外", model.BurpIssueImportNotice);
            Assert.Contains("https://other.example.test/outside  Other host", model.BurpIssueImportNotice);
            Assert.Contains(model.Logs, line => line.Contains("許可Origin外のため除外しました: https://other.example.test/outside  Other host"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
