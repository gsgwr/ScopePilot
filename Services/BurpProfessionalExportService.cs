using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ScopePilot.Domain;

namespace ScopePilot.Services;

public sealed record BurpProfessionalExportResult(string Directory, string ScopePath, string ChecklistPath, int SelectedCount);

public sealed class BurpProfessionalExportService
{
    public const string ScopeFileName = "burp-professional-scope.json";
    public const string ChecklistFileName = "professional-checklist.tsv";
    public static string ScopeImportInstructions => $"""
        Burp Suite ProfessionalへのScope登録

        1. 案件専用のBurpプロジェクトを開きます。既存のプロジェクトに読み込む場合は、現在のInclude・Exclude設定を保存してください。Scopeに連動するLive taskがある場合は一時停止してください。
        2. Settings右上の「Manage global settings」の横にあるメニュー（⋮）→ Project settings → Load project settings で {ScopeFileName} を読み込みます。
        3. Target → Scopeで、プロトコル、ホスト、ポート、パスと既存の除外ルールを確認します。パスの後ろのクエリは任意の値を範囲に含めます。同じパスのクエリ、HTTPメソッド、ロールはScopeで区別できません。個別の対象はチェックリストと照合してください。

        パスのうち値が入れ替わる区切り（数値、UUID、日付、長い英数字のID、ORDER_ID や <TOKEN> のような仮値、波かっこで囲んだパラメーター名）は、その1区切りだけに当たる [^/]+ にしています。ほかの区切り、ホスト、ポートは変えていません。広げた区切りは「パスの区切りを広げたルール」の一覧とチェックリストの GeneralizedSegments 列で確認できます。

        公式資料
        https://portswigger.net/burp/documentation/desktop/settings
        https://portswigger.net/burp/documentation/desktop/tools/target/scope
        """;
    private readonly string _exportsDirectory;
    public BurpProfessionalExportService(string? exportsDirectory = null) =>
        _exportsDirectory = exportsDirectory ?? Path.Combine(ScopePilotDataPaths.RootDirectory, "exports");

    public static string BuildScopeJson(IEnumerable<string> urls, string allowedOrigins) => BuildScope(urls, allowedOrigins).Json;

    // Returns the Burp project settings and, for each input URL in order, the path rule used for it.
    public static (string Json, IReadOnlyList<ScopePathRule> Rules) BuildScope(IEnumerable<string> urls, string allowedOrigins)
    {
        var pathRules = new List<ScopePathRule>();
        var allowed = allowedOrigins.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ApiRequestFormatter.ValidateUrl).ToArray();
        if (allowed.Any(uri => uri.AbsolutePath != "/" || uri.Query.Length > 0))
            throw new InvalidDataException("許可Originにはスキーム・ホスト・ポートを指定してください。");
        var origins = allowed.Select(Origin).ToHashSet();
        var rules = urls.Select(value =>
        {
            var uri = ApiRequestFormatter.ValidateUrl(value);
            var origin = Origin(uri);
            if (!origins.Contains(origin)) throw new InvalidDataException($"許可Originの範囲外です: {uri.GetLeftPart(UriPartial.Authority)}");
            var literalHost = Regex.Escape(origin.Host);
            var hostPattern = uri.HostNameType == UriHostNameType.IPv6 ? $@"(?:\[{literalHost}\]|{literalHost})" : literalHost;
            var pathRule = ScopePathPattern.Build(uri);
            pathRules.Add(pathRule);
            return new
            {
                enabled = true, protocol = origin.Scheme, host = "^" + hostPattern + "$",
                port = "^" + uri.Port.ToString(CultureInfo.InvariantCulture) + "$",
                file = pathRule.FileRegex
            };
        }).ToArray().Distinct().ToArray();
        if (rules.Length == 0) throw new InvalidOperationException("Burp Professionalへ引き渡す候補を採用してください。");
        // Omit exclude to preserve any exclusions the operator has already set.
        return (JsonSerializer.Serialize(new { target = new { scope = new { advanced_mode = true, include = rules } } },
            new JsonSerializerOptions { WriteIndented = true }), pathRules);
    }

    private static (string Scheme, string Host, int Port) Origin(Uri uri) =>
        (uri.Scheme, uri.IdnHost.ToLowerInvariant(), uri.Port);

    public async Task<BurpProfessionalExportResult> ExportAsync(EngagementProject project)
    {
        var selected = project.Candidates.Where(candidate => candidate.Selected).ToArray();
        var urls = selected.Select(candidate => candidate.Representative.Url).ToArray();
        var (scopeJson, pathRules) = BuildScope(urls, project.AllowedOrigins);
        var lines = new List<string> { "Method\tURL\tScopeFile\tGeneralizedSegments\tRole\tCategory\tReason\tGuidelineBasis\tDiagnosticCaution" };
        foreach (var (candidate, rule) in selected.Zip(pathRules))
        {
            var request = candidate.Representative;
            lines.Add(string.Join('\t', new[] { request.Method, request.Url, rule.FileRegex, rule.GeneralizedDescription,
                ObservedRequestIdentity.NormalizeRole(request.Role), candidate.Category,
                candidate.Reason, candidate.GuidelineBasis, candidate.DiagnosticCaution }.Select(TsvCell.Clean)));
        }
        var projectDirectory = Path.Combine(_exportsDirectory, project.Id.ToString("N"));
        var directory = Path.Combine(projectDirectory, $"pro-{DateTimeOffset.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        await File.WriteAllLinesAsync(Path.Combine(directory, ChecklistFileName), lines, new UTF8Encoding(true));
        await File.WriteAllTextAsync(Path.Combine(directory, "README.txt"), $"""
            {ScopeImportInstructions}

            作業表は {ChecklistFileName} です。採用した代表URL、HTTPメソッド、ロール、選定理由と、そのURLに使ったScopeのパスのルール（ScopeFile列）を確認できます。
            同じURL構造（ScopePilotが候補をまとめるときの構造）の類似URLも、このルールで範囲に入ります。

            {DescribeGeneralizedRules(urls, pathRules)}

            案件の禁止操作
            {project.ForbiddenActions}
            """, new UTF8Encoding(false));
        var scopePath = Path.Combine(directory, ScopeFileName);
        await File.WriteAllTextAsync(scopePath + ".tmp", scopeJson, new UTF8Encoding(false));
        File.Move(scopePath + ".tmp", scopePath);
        return new(directory, scopePath, Path.Combine(directory, ChecklistFileName), selected.Length);
    }

    // Lists the rules whose path was widened so the operator can see exactly what the scope covers.
    public static string DescribeGeneralizedRules(IEnumerable<string> urls, IReadOnlyList<ScopePathRule> rules)
    {
        var widened = urls.Zip(rules).Where(pair => pair.Second.GeneralizedSegments.Count > 0)
            .Select(pair => $"- {pair.First}{Environment.NewLine}  file: {pair.Second.FileRegex}{Environment.NewLine}  広げた区切り: {pair.Second.GeneralizedDescription}")
            .Distinct().ToArray();
        return "パスの区切りを広げたルール" + Environment.NewLine +
            (widened.Length == 0 ? "なし（すべてのルールはパスをそのまま使っています）" : string.Join(Environment.NewLine, widened));
    }
}
