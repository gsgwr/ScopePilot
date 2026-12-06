using System.Xml;
using System.Xml.Linq;
using ScopePilot.Domain;

namespace ScopePilot.Services;

// An issue outside the engagement's allowed origins is reported back instead of being imported.
public sealed record ExcludedBurpIssue(string Host, string Path, string Name, string SerialNumber);

public sealed record BurpIssueImportResult(IReadOnlyList<DiagnosticFinding> Findings, IReadOnlyList<ExcludedBurpIssue> Excluded);

public static class BurpIssueImporter
{
    public static async Task<BurpIssueImportResult> ReadAsync(string path, string allowedOrigins)
    {
        var allowed = allowedOrigins.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ApiRequestFormatter.ValidateUrl).Select(uri => uri.GetLeftPart(UriPartial.Authority))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true, DtdProcessing = DtdProcessing.Ignore, XmlResolver = null,
            MaxCharactersInDocument = 16 * 1024 * 1024
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, CancellationToken.None);
        if (document.Root?.Name != "issues")
            throw new InvalidDataException("Burpの「Export issue data (XML)」で出力した所見XMLを選択してください。");

        var findings = new List<DiagnosticFinding>();
        var excluded = new List<ExcludedBurpIssue>();
        foreach (var issue in document.Root.Elements())
        {
            if (issue.Name != "issue") throw new InvalidDataException("Burp所見XMLの形式が不正です。");
            var serial = Required(issue, "serialNumber");
            var origin = ApiRequestFormatter.ValidateUrl(Required(issue, "host"));
            var issuePath = Required(issue, "path");
            if (!long.TryParse(serial, out _) || origin.PathAndQuery != "/" ||
                !issuePath.StartsWith('/') || issuePath.StartsWith("//") || issuePath.Contains('\\') || issuePath.Any(char.IsControl))
                throw new InvalidDataException("Burp所見の識別番号または対象URLが不正です。");
            var target = ApiRequestFormatter.ValidateUrl(origin.GetLeftPart(UriPartial.Authority) + issuePath);
            // Every issue must be well formed; only then is an issue outside the allowed origins set aside.
            var (name, severity, confidence) = (Required(issue, "name"), Required(issue, "severity"), Required(issue, "confidence"));
            if (!allowed.Contains(target.GetLeftPart(UriPartial.Authority)))
            {
                excluded.Add(new(target.GetLeftPart(UriPartial.Authority), target.GetLeftPart(UriPartial.Path)[target.GetLeftPart(UriPartial.Authority).Length..], name, serial));
                continue;
            }
            var url = target.GetLeftPart(UriPartial.Path);
            findings.Add(new DiagnosticFinding
            {
                FindingId = $"burp:{origin.GetLeftPart(UriPartial.Authority)}:{serial}",
                Title = name, Severity = severity, Confidence = confidence, Category = "Burp Suite",
                AffectedUrls = url, Status = "要確認",
                Evidence = $"{Path.GetFileName(path)} / issue {serial} / {url}",
                Limitations = "Burpが報告した所見です。検査方法と対象通信は案件の実施記録を参照してください。"
            });
        }
        return new(findings, excluded);
    }

    private static string Required(XElement issue, string name) =>
        issue.Element(name)?.Value.Trim() is { Length: > 0 } value ? value
            : throw new InvalidDataException($"Burp所見XMLに{name}が必要です。");
}
