using System.Text;
using System.Text.Json;
using ScopePilot.Domain;

namespace ScopePilot.Services;

public sealed record ApiRequestExportResult(string Directory, int RequestCount);

public sealed class ApiRequestExportService
{
    private readonly string _exportsDirectory;
    public ApiRequestExportService(string? exportsDirectory = null) => _exportsDirectory = exportsDirectory ?? Path.Combine(ScopePilotDataPaths.RootDirectory, "exports");

    public async Task<ApiRequestExportResult> ExportAsync(EngagementProject project)
    {
        var selected = project.ApiRequests.Where(x => x.Selected).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("APIリクエスト画面で確認したリクエストを採用してください。");
        // Validate the entire selection before producing an export directory.
        var formatted = selected.Select(draft =>
        {
            ApiRequestFormatter.EnsureAllowed(draft.Url, project.AllowedOrigins);
            return ApiRequestFormatter.Format(draft);
        }).ToArray();
        var professional = project.BurpEdition == BurpEdition.Professional;
        var (scope, pathRules) = professional
            ? BurpProfessionalExportService.BuildScope(selected.Select(x => x.Url), project.AllowedOrigins)
            : ((string?)null, (IReadOnlyList<ScopePathRule>?)null);
        var prefix = professional ? "pro-api" : "api";
        var directory = Path.Combine(_exportsDirectory, project.Id.ToString("N"), $"{prefix}-{DateTimeOffset.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}");
        var manifest = JsonSerializer.Serialize(new
        {
            generatedAt = DateTimeOffset.Now, projectId = project.Id, projectName = project.Name, burpEdition = project.BurpEdition.ToString(),
            requests = selected.Select((draft, i) => new { file = $"requests/{i + 1:D4}.http", request = draft })
        }, new JsonSerializerOptions { WriteIndented = true });
        var requestsDirectory = Path.Combine(directory, "requests");
        System.IO.Directory.CreateDirectory(requestsDirectory);
        for (var i = 0; i < selected.Length; i++)
            await File.WriteAllTextAsync(Path.Combine(requestsDirectory, $"{i + 1:D4}.http"), formatted[i], new UTF8Encoding(false));
        if (scope is not null)
            await File.WriteAllTextAsync(Path.Combine(directory, BurpProfessionalExportService.ScopeFileName), scope, new UTF8Encoding(false));
        static string Clean(string? value) => TsvCell.Clean(value);
        await File.WriteAllLinesAsync(Path.Combine(directory, "api-request-checklist.tsv"),
            new[] { "File\tMethod\tURL\tScopeFile\tGeneralizedSegments\tRole\tOperationId\tSource\tUnresolved\tNotes\tGuidelineReferences\tSourceExcerpt" }.Concat(selected.Select((x, i) => string.Join('\t',
                $"requests/{i + 1:D4}.http", Clean(x.Method), Clean(x.Url),
                Clean(pathRules?[i].FileRegex), Clean(pathRules?[i].GeneralizedDescription), Clean(x.Role), Clean(x.OperationId),
                Clean(x.SourceReference), Clean(string.Join(" / ", x.UnresolvedValues)), Clean(string.Join(" / ", x.Notes)),
                Clean(string.Join(" / ", x.GuidelineReferences)), Clean(x.SourceExcerpt)))), new UTF8Encoding(true));
        var import = professional
            ? "Repeaterのタブ右の ＋ → New HTTP tab で新しいタブを開き、Rawエディターで右クリック → Paste text from file で requests 内の .http を読み込みます。"
            : "requests 内の .http を開き、HTTPテキスト全体をコピーします。Repeaterのタブ右の ＋ → New HTTP tab で新しいタブを開き、Rawエディターへ貼り付けます。";
        var bulk = professional
            ? Environment.NewLine + Environment.NewLine + """
                多数の .http をまとめて取り込む場合は、ScopePilotの tools\burp-send-requests.cjs（Node.jsが必要）で置換値を補完してBurp Proxy経由で送り、Proxy → HTTP history から選んでScanできます。使い方は node burp-send-requests.cjs --help を参照してください。
                """
            : string.Empty;
        var guide = $"""
            Burp Repeaterへの引き渡し

            新しいBurpプロジェクトでは、Repeaterにタブも ＋ もありません。先にProxy → HTTP historyなどの要求を1件右クリック → Send to Repeater でタブを作ってください。

            1. {import}
            2. api-requests.json のURLに合わせて、Repeater右上の Target（鉛筆アイコン）で接続先（Host、Port、Use HTTPS）を設定します。
            3. api-request-checklist.tsv の出典、仮値、ロールを確認します。認証情報と本文を補完し、案件の禁止操作を確認したうえで送信を判断してください。{bulk}

            案件の禁止操作
            {project.ForbiddenActions}
            """;
        if (professional)
            guide += Environment.NewLine + Environment.NewLine + BurpProfessionalExportService.ScopeImportInstructions + Environment.NewLine + Environment.NewLine +
                BurpProfessionalExportService.DescribeGeneralizedRules(selected.Select(x => x.Url), pathRules!);
        await File.WriteAllTextAsync(Path.Combine(directory, "README.txt"), guide, new UTF8Encoding(false));
        // Publish the manifest only after all files needed by this handoff are on disk.
        var manifestPath = Path.Combine(directory, "api-requests.json");
        await File.WriteAllTextAsync(manifestPath + ".tmp", manifest, new UTF8Encoding(false));
        File.Move(manifestPath + ".tmp", manifestPath);
        return new(directory, selected.Length);
    }
}
