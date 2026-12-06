using System.Text.RegularExpressions;

namespace ScopePilot.Services;

// A Burp scope path rule. GeneralizedSegments lists the path segments that were widened to one segment.
public sealed record ScopePathRule(string PathRegex, IReadOnlyList<string> GeneralizedSegments)
{
    // Burp matches the file rule against the path and the query string, so any query is allowed.
    public string FileRegex => "^" + PathRegex + @"(?:\?.*)?$";
    public string GeneralizedDescription => GeneralizedSegments.Count == 0 ? "なし" : string.Join(" / ", GeneralizedSegments);
}

// Builds scope rules from a URL path. Segments whose value changes between requests (the same ones the
// candidate grouping treats as {id}, {guid} or {date}, placeholders and long generated IDs) match exactly
// one path segment; every other segment stays literal. A rule never spans segments or widens the host.
public static partial class ScopePathPattern
{
    public const string AnySegment = "[^/]+";

    public static ScopePathRule Build(Uri url)
    {
        var parts = new List<string>();
        var generalized = new List<string>();
        var segments = url.AbsolutePath.Split('/');
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            if (segment.Length > 0 && IsVariable(segment))
            {
                parts.Add(AnySegment);
                generalized.Add($"{index}番目「{Uri.UnescapeDataString(segment)}」");
            }
            else parts.Add(Regex.Escape(segment));
        }
        return new(string.Join('/', parts), generalized);
    }

    public static bool IsVariable(string rawSegment)
    {
        var value = Uri.UnescapeDataString(rawSegment);
        if (UrlPatternNormalizer.NormalizeSegment(rawSegment).Contains('{')) return true;
        if (Placeholder().IsMatch(value) || UpperSnakePlaceholder().IsMatch(value)) return true;
        return IsGeneratedId(value);
    }

    // Long random IDs such as "cP9hmdRbRgFtW3AHr3ndvP": letters and digits only, with mixed case or many digits.
    private static bool IsGeneratedId(string value)
    {
        if (value.Length < 16 || !value.All(char.IsAsciiLetterOrDigit)) return false;
        var digits = value.Count(char.IsAsciiDigit);
        if (digits < 2 || digits == value.Length) return false;
        return (value.Any(char.IsAsciiLetterUpper) && value.Any(char.IsAsciiLetterLower)) || digits * 4 >= value.Length;
    }

    // <NAME>, {name} and :name forms used by documents and drafts.
    [GeneratedRegex(@"^(?:<[^<>/]+>|\{[^{}/]+\}|:[A-Za-z_][A-Za-z0-9_]*)$")]
    private static partial Regex Placeholder();

    // ORDER_ID, POST_ID_PLACEHOLDER: upper case words joined by underscores.
    [GeneratedRegex(@"^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+$")]
    private static partial Regex UpperSnakePlaceholder();
}
