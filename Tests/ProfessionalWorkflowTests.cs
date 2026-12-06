using System.Text.Json;
using System.Text.Json.Serialization;
using ScopePilot.Domain;
using ScopePilot.Services;
using ScopePilot.ViewModels;
using Xunit;

namespace ScopePilot.Tests;

public sealed class ProfessionalWorkflowTests
{
    [Fact]
    public void LegacyAndNewProjectsDefaultToCommunity_AndProfessionalSelectionRoundTrips()
    {
        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        Assert.Equal(BurpEdition.Community, new EngagementProject().BurpEdition);
        var legacy = JsonSerializer.Deserialize<EngagementProject>("""{"Name":"legacy","Mode":"ApiDocument"}""", options)!;
        Assert.Equal(BurpEdition.Community, legacy.BurpEdition);
        legacy.BurpEdition = BurpEdition.Professional;
        var restored = JsonSerializer.Deserialize<EngagementProject>(JsonSerializer.Serialize(legacy, options), options)!;
        Assert.Equal(BurpEdition.Professional, restored.BurpEdition);
        Assert.Equal(InputMode.ApiDocument, restored.Mode);
    }

    [Fact]
    public void ProfessionalWeb_UsesFileReviewAndBlocksDirectBurpCommands()
    {
        var model = new MainViewModel();
        model.SelectedRun = History(InputMode.WebExploration);
        Assert.True(model.StartExplorationCommand.CanExecute(null));
        Assert.True(model.SetupMcpCommand.CanExecute(null));
        Assert.True(model.RetrySelectedRunCommand.CanExecute(null));
        model.BurpEditionIndex = (int)BurpEdition.Professional;
        Assert.False(model.StartExplorationCommand.CanExecute(null));
        Assert.False(model.CheckEnvironmentCommand.CanExecute(null));
        Assert.False(model.SetupMcpCommand.CanExecute(null));
        Assert.False(model.BuildExplorationPackageCommand.CanExecute(null));
        Assert.False(model.RetrySelectedRunCommand.CanExecute(null));
        Assert.True(model.ExportBurpScopeCommand.CanExecute(null));
        Assert.True(model.OpenRunFolderCommand.CanExecute(null));
        model.BurpEditionIndex = (int)BurpEdition.Community;
        Assert.True(model.CheckEnvironmentCommand.CanExecute(null));
        Assert.True(model.RetrySelectedRunCommand.CanExecute(null));
    }

    [Fact]
    public void ProfessionalApi_AllowsDocumentGenerationAndOnlyDocumentRetries()
    {
        var model = new MainViewModel { BurpEditionIndex = (int)BurpEdition.Professional };
        model.SelectedRun = History(InputMode.ApiDocument);
        Assert.True(model.RetrySelectedRunCommand.CanExecute(null));
        model.ProjectModeIndex = (int)InputMode.ApiDocument;
        model.SelectedApiRequest = new() { Url = "https://example.test/pets" };
        Assert.True(model.StartExplorationCommand.CanExecute(null));
        Assert.True(model.CheckEnvironmentCommand.CanExecute(null));
        Assert.True(model.BuildExplorationPackageCommand.CanExecute(null));
        Assert.True(model.RetrySelectedRunCommand.CanExecute(null));
        Assert.False(model.SetupMcpCommand.CanExecute(null));
        Assert.False(model.CopyApiRequestCommand.CanExecute(null));
        model.SelectedRun = History(InputMode.WebExploration);
        Assert.False(model.RetrySelectedRunCommand.CanExecute(null));
        Assert.True(model.OpenRunFolderCommand.CanExecute(null));
    }

    [Fact]
    public void ProfessionalCandidates_RequireExplicitAdoptionAndRestoreReviewedChoices()
    {
        var model = new MainViewModel();
        model.Project.Requests.Add(new() { Method = "GET", Url = "https://example.test/api/profile" });
        model.GenerateCandidatesCommand.Execute(null);
        var initial = Assert.Single(model.Project.Candidates);
        Assert.True(initial.Selected);

        model.BurpEditionIndex = (int)BurpEdition.Professional;
        Assert.False(Assert.Single(model.Project.Candidates).Selected);
        // Recreate the saved decision that a checked review row would produce.
        model.Project.AdoptedCandidatePatterns.Add(initial.Pattern);
        model.Project.ExplicitlyReviewedCandidatePatterns.Add(initial.Pattern);
        model.BurpEditionIndex = (int)BurpEdition.Community;
        model.BurpEditionIndex = (int)BurpEdition.Professional;
        Assert.True(Assert.Single(model.Project.Candidates).Selected);

        model.Project.Requests.Add(new() { Method = "POST", Url = "https://example.test/api/orders" });
        model.GenerateCandidatesCommand.Execute(null);
        Assert.True(Assert.Single(model.Project.Candidates, c => c.Pattern == initial.Pattern).Selected);
        Assert.False(Assert.Single(model.Project.Candidates, c => c.Representative.Method == "POST").Selected);
    }

    private static ExplorationRunSummary History(InputMode mode) =>
        new("run", "history", DateTimeOffset.UnixEpoch, "completed", "完了", 0, 0, 0, 0, string.Empty, string.Empty)
        { Mode = mode };
}
