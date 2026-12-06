using System.Text;
using System.Text.Json;
using ScopePilot.Domain;

namespace ScopePilot.Services;

public sealed record BurpScopeExportResult(string Directory, string RegexPath, string CombinedRegexPath, string UrlPath,
    string JsonPath, string ChecklistPath, int SelectedCount, string[] CombinedRegexes);

public sealed class BurpScopeExportService
{
    private readonly string _exportsDirectory;

    public BurpScopeExportService(string? exportsDirectory = null) => _exportsDirectory = exportsDirectory ?? Path.Combine(ScopePilotDataPaths.RootDirectory, "exports");

    public async Task<BurpScopeExportResult> ExportAsync(EngagementProject project)
    {
        var selected = project.Candidates.Where(x => x.Selected).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException("採用された診断対象候補がありません。候補一覧で採用してください。");

        var root = Path.Combine(_exportsDirectory, project.Id.ToString("N"));
        var directory = Path.Combine(root, DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(directory);

        var regexes = selected.Select(BuildScopeRegex).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal).ToArray();
        var combinedRegexes = CombineRegexes(regexes);
        var urls = selected.Select(x => x.Representative.Url).Where(x => Uri.TryCreate(x, UriKind.Absolute, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var regexPath = Path.Combine(directory, "burp-scope-regex.txt");
        var combinedRegexPath = Path.Combine(directory, "burp-scope-combined-regex.txt");
        var urlPath = Path.Combine(directory, "burp-scope-urls.txt");
        var jsonPath = Path.Combine(directory, "burp-scope.json");
        var checklistPath = Path.Combine(directory, "diagnostic-checklist.tsv");

        await File.WriteAllLinesAsync(regexPath, regexes, new UTF8Encoding(false));
        await File.WriteAllLinesAsync(combinedRegexPath, combinedRegexes, new UTF8Encoding(false));
        await File.WriteAllLinesAsync(urlPath, urls, new UTF8Encoding(false));
        await File.WriteAllLinesAsync(checklistPath,
            new[] { "Method\tURL\tScopeRegex\tGeneralizedSegments\tRole\tCategory\tReason\tDiagnosticCaution" }.Concat(selected.Select(x => string.Join('\t',
                Clean(x.Representative.Method), Clean(x.Representative.Url), Clean(BuildScopeRegex(x)), Clean(GeneralizedSegments(x)), Clean(x.Representative.Role), Clean(x.Category), Clean(x.Reason), Clean(x.DiagnosticCaution)))),
            new UTF8Encoding(true));
        var manifest = new
        {
            generatedAt = DateTimeOffset.Now,
            projectId = project.Id,
            projectName = project.Name,
            allowedOrigins = project.AllowedOrigins.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            selectedCandidates = selected.Select(x => new { x.Pattern, x.Category, x.Representative.Url, scopeRegex = BuildScopeRegex(x), generalizedSegments = GeneralizedSegments(x) }).ToArray(),
            deferredCandidatePatterns = project.DeferredCandidatePatterns,
            limitations = new[]
            {
                "Burp Suite Community EditionではScope設定の自動変更を行いません。burp-scope-combined-regex.txtをBurpのTarget > Scopeへ手動登録してください。",
                "Scopeは通信を許可・遮断する機能ではなく、Burpの対象表示・対象機能を絞る設定です。実際の診断範囲は案件の許可Originと照合してください。"
            }
        };
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        await File.WriteAllTextAsync(Path.Combine(directory, "README.txt"),
            "Burp Suite Community Editionへの登録手順\r\n\r\n1. BurpのTarget > Scopeを開きます。\r\n2. Include in scopeのURL欄で、burp-scope-combined-regex.txtの各行をURL regexとして追加します。\r\n3. 対象Originが案件の許可範囲と一致することを確認します。\r\n4. 除外した候補はこのScope出力には含めていません。\r\n5. パスのうち値が入れ替わる区切り（数値、UUID、日付、長い英数字のID、ORDER_ID や <TOKEN> のような仮値）は、その1区切りだけに当たる [^/]+ にしています。同じURL構造の類似URLも範囲に入ります。広げた区切りは diagnostic-checklist.tsv の GeneralizedSegments 列で確認できます。\r\n\r\nScopePilotのBurp連携タブでは、まとめた正規表現を順番にコピーできます。代表URLはburp-scope-urls.txt、診断作業表はdiagnostic-checklist.tsv、証跡と選定理由はburp-scope.jsonを参照してください。\r\n", new UTF8Encoding(false));
        return new(directory, regexPath, combinedRegexPath, urlPath, jsonPath, checklistPath, selected.Length, combinedRegexes);
    }

    // The same segment rule as the Professional scope: segments whose value changes match one segment only.
    private static string BuildScopeRegex(DiagnosticCandidate candidate)
    {
        if (!Uri.TryCreate(candidate.Representative.Url, UriKind.Absolute, out var representative) ||
            representative.Scheme is not ("http" or "https")) return string.Empty;
        var rule = ScopePathPattern.Build(representative);
        return "^" + System.Text.RegularExpressions.Regex.Escape(representative.GetLeftPart(UriPartial.Authority)) + rule.PathRegex + @"(?:\?.*)?$";
    }

    private static string GeneralizedSegments(DiagnosticCandidate candidate) =>
        Uri.TryCreate(candidate.Representative.Url, UriKind.Absolute, out var representative)
            ? ScopePathPattern.Build(representative).GeneralizedDescription : string.Empty;

    private static string[] CombineRegexes(string[] regexes)
    {
        const int chunkSize = 20;
        return regexes.Chunk(chunkSize)
            .Select(chunk => "(?:" + string.Join('|', chunk.Select(x => "(?:" + x + ")")) + ")")
            .ToArray();
    }

    private static string Clean(string value) => TsvCell.Clean(value);
}
