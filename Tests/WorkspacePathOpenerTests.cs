using System.IO;
using ScopePilot.Domain;
using ScopePilot.Services;
using Xunit;

namespace ScopePilot.Tests;

public sealed class WorkspacePathOpenerTests
{
    [Fact]
    public void DataRoot_UsesConfiguredDirectory_AndDefaultsToLocalApplicationData()
    {
        using var temp = new TempDirectory();
        Assert.Equal(Path.GetFullPath(temp.Path), ScopePilotDataPaths.ResolveRoot(temp.Path));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScopePilot"),
            ScopePilotDataPaths.ResolveRoot(null));
    }

    [Fact]
    public void FolderOpening_PassesFullPathWithSpacesAndJapaneseAsOneExplorerArgument()
    {
        using var temp = new TempDirectory();
        var folder = Path.Combine(temp.Path, "API 出力", "api-20261007-143516-739-524e6a853d4140cf9c08d5525dae0530");
        Directory.CreateDirectory(folder);
        var info = WorkspacePathOpener.CreateStartInfo(folder);
        Assert.Equal("explorer.exe", Path.GetFileName(info.FileName));
        Assert.False(info.UseShellExecute);
        Assert.Equal(Path.GetFullPath(folder), Assert.Single(info.ArgumentList));
    }

    [Fact]
    public async Task FilesKeepTheirDefaultApplication_AndMissingFoldersAreReportedBeforeLaunching()
    {
        using var temp = new TempDirectory();
        var file = Path.Combine(temp.Path, "README.txt");
        await File.WriteAllTextAsync(file, "test");
        var info = WorkspacePathOpener.CreateStartInfo(file);
        Assert.True(info.UseShellExecute);
        Assert.Equal(file, info.FileName);
        Assert.Throws<FileNotFoundException>(() => WorkspacePathOpener.CreateStartInfo(Path.Combine(temp.Path, "missing")));
    }

    [Fact]
    public async Task LatestExportRestoration_SeparatesBothModesAndEditionsAndSkipsPartialPackages()
    {
        using var temp = new TempDirectory();
        var project = new EngagementProject { AllowedOrigins = "https://example.test" };
        project.Candidates.Add(new() { Representative = new() { Url = "https://example.test/catalog" }, Selected = true });
        project.ApiRequests.Add(new() { Url = "https://example.test/items", Selected = true });
        var exports = Path.Combine(temp.Path, "exports");
        var apiExporter = new ApiRequestExportService(exports);
        var web = await new BurpScopeExportService(exports).ExportAsync(project);
        var olderApi = await apiExporter.ExportAsync(project);
        var api = await apiExporter.ExportAsync(project);
        Directory.SetLastWriteTimeUtc(olderApi.Directory, DateTime.UtcNow.AddHours(-2));
        project.BurpEdition = BurpEdition.Professional;
        var proWeb = await new BurpProfessionalExportService(exports).ExportAsync(project);
        var proApi = await apiExporter.ExportAsync(project);
        var incompleteApi = await apiExporter.ExportAsync(project);
        File.Delete(Path.Combine(incompleteApi.Directory, BurpProfessionalExportService.ScopeFileName));
        var incompleteWeb = await new BurpProfessionalExportService(exports).ExportAsync(project);
        File.Delete(incompleteWeb.ChecklistPath);
        // Historic Community Web exports predate the combined regex and checklist.
        File.Delete(web.CombinedRegexPath);
        File.Delete(web.ChecklistPath);
        var service = new DataManagementService(temp.Path);
        Assert.Equal(web.Directory, service.FindLatestBurpExportDirectory(project.Id, InputMode.WebExploration));
        Assert.Equal(api.Directory, service.FindLatestBurpExportDirectory(project.Id, InputMode.ApiDocument));
        Assert.Equal(proWeb.Directory, service.FindLatestBurpExportDirectory(project.Id, InputMode.WebExploration, BurpEdition.Professional));
        Assert.Equal(proApi.Directory, service.FindLatestBurpExportDirectory(project.Id, InputMode.ApiDocument, BurpEdition.Professional));
        Assert.Null(service.FindLatestBurpExportDirectory(Guid.NewGuid(), InputMode.ApiDocument));
    }

    private sealed class TempDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ScopePilot.Tests", Guid.NewGuid().ToString("N"));
        public TempDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
