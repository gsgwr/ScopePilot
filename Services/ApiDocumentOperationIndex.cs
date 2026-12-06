using System.Text.Json;
using System.Text.RegularExpressions;
using ScopePilot.Domain;

namespace ScopePilot.Services;

internal sealed class ApiDocumentOperationIndex
{
    private sealed record Operation(string Template, string Method, string Id, JsonElement PathParameters, JsonElement Definition);
    private readonly Dictionary<string, Operation> _operations = new(StringComparer.Ordinal);

    public static ApiDocumentOperationIndex? TryCreate(string content)
    {
        if (!content.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (!(root.TryGetProperty("openapi", out var version) && version.ValueKind == JsonValueKind.String &&
                  version.GetString()!.StartsWith("3.", StringComparison.Ordinal)) &&
                !(root.TryGetProperty("swagger", out version) && version.ValueKind == JsonValueKind.String &&
                  version.GetString() == "2.0")) return null;
            if (!root.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object) return null;

            var index = new ApiDocumentOperationIndex();
            // Keep one owned JSON tree so operations can share inherited parameters after parsing.
            foreach (var path in paths.Clone().EnumerateObject())
            {
                if (!path.Name.StartsWith('/')) continue;
                var item = path.Value;
                // A referenced path item may define operations outside this table.
                if (item.ValueKind != JsonValueKind.Object || item.TryGetProperty("$ref", out _) ||
                    item.TryGetProperty("additionalOperations", out _)) return null;
                var pointer = "#/paths/" + path.Name.Replace("~", "~0").Replace("/", "~1") + "/";
                foreach (var operation in item.EnumerateObject())
                {
                    if (operation.Name is not ("get" or "put" or "post" or "delete" or "options" or "head" or "patch" or "trace" or "query")) continue;
                    if (operation.Value.ValueKind != JsonValueKind.Object) return null;
                    var id = operation.Value.TryGetProperty("operationId", out var value) && value.ValueKind == JsonValueKind.String
                        ? value.GetString()! : string.Empty;
                    index._operations[pointer + operation.Name] = new(path.Name, operation.Name, id,
                        Property(item, "parameters"), operation.Value);
                }
            }
            return index;
        }
        catch (JsonException) { return null; }
    }

    public void Validate(string relativePath, ApiRequestDraft draft)
    {
        var sourceReference = draft.SourceReference;
        if (!_operations.TryGetValue(sourceReference, out var operation) &&
            !_operations.TryGetValue(Uri.UnescapeDataString(sourceReference), out operation))
            throw new InvalidDataException($"API仕様のpathsに出典の操作がありません: {sourceReference}");
        if (!draft.Method.Equals(operation.Method, StringComparison.OrdinalIgnoreCase) || draft.OperationId != operation.Id)
            throw new InvalidDataException($"メソッドまたはoperationIdがAPI仕様の出典と一致しません: {sourceReference}");

        var deployed = new Uri(draft.Url, UriKind.Absolute);
        var template = operation.Template.Split('/');
        if (!PathMatches(relativePath.Split('?', 2)[0], template) && !PathMatches(deployed.AbsolutePath, template))
            throw new InvalidDataException($"生成パスがAPI仕様のパステンプレートと一致しません: {operation.Template}");

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in draft.HeadersText.Split('\n'))
        {
            var parts = line.Split(':', 2);
            if (parts.Length == 2) headers[parts[0].Trim()] = parts[1].Trim();
        }
        ValidateRequiredParameters(operation, deployed, headers);
        ValidateJsonBody(Property(operation.Definition, "requestBody"), headers.GetValueOrDefault("Content-Type"), draft.Body);
    }

    private static bool PathMatches(string path, string[] template)
    {
        var segments = path.Split('/');
        return segments.Length == template.Length && segments.Zip(template).All(pair => SegmentMatches(pair.First, pair.Second));
    }

    private static void ValidateRequiredParameters(Operation operation, Uri deployed, Dictionary<string, string> headers)
    {
        var operationParameters = Items(Property(operation.Definition, "parameters")).ToArray();
        var parameters = new Dictionary<(string Location, string Name), JsonElement>();
        // A referenced operation parameter might override an inherited one.
        var inherited = operationParameters.Any(p => Property(p, "$ref").ValueKind == JsonValueKind.String)
            ? [] : Items(operation.PathParameters);
        foreach (var parameter in inherited.Concat(operationParameters))
        {
            var location = StringProperty(parameter, "in");
            var name = StringProperty(parameter, "name");
            if (name is null || location is not ("query" or "header")) continue;
            parameters[(location, location == "header" ? name.ToUpperInvariant() : name)] = parameter;
        }

        var queryNames = deployed.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(field => Uri.UnescapeDataString(field.Split('=', 2)[0].Replace('+', ' '))).ToHashSet(StringComparer.Ordinal);
        foreach (var ((location, name), parameter) in parameters)
        {
            if (Property(parameter, "required").ValueKind != JsonValueKind.True) continue;
            var schema = Property(parameter, "schema");
            var type = StringProperty(schema.ValueKind == JsonValueKind.Undefined ? parameter : schema, "type");
            if (type is not ("string" or "integer" or "number" or "boolean")) continue;
            var style = StringProperty(parameter, "style");
            if (location == "query" && (style is null or "form") && !queryNames.Contains(name))
                throw new InvalidDataException($"API仕様の必須クエリがありません: {name}");
            if (location == "header" && (style is null or "simple") &&
                name is not ("HOST" or "CONTENT-LENGTH" or "TRANSFER-ENCODING" or "AUTHORIZATION" or "CONTENT-TYPE" or "ACCEPT") &&
                !headers.ContainsKey(name))
                throw new InvalidDataException($"API仕様の必須ヘッダーがありません: {StringProperty(parameter, "name")}");
        }
    }

    private static void ValidateJsonBody(JsonElement requestBody, string? contentType, string body)
    {
        var content = Property(requestBody, "content");
        if (content.ValueKind != JsonValueKind.Object) return;
        var media = content.EnumerateObject().ToArray();
        var type = contentType?.Split(';', 2)[0].Trim();
        var onlyJson = media.Length == 1 && IsJsonMediaType(media[0].Name) && !media[0].Name.Contains('*');
        if (onlyJson && (type is not null || !string.IsNullOrWhiteSpace(body)) &&
            !media[0].Name.Equals(type, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"JSON本文のContent-TypeがAPI仕様と一致しません: {media[0].Name}");
        var format = onlyJson ? media[0] : media.FirstOrDefault(item => item.Name.Equals(type, StringComparison.OrdinalIgnoreCase));
        if (format.Value.ValueKind != JsonValueKind.Object || !IsJsonMediaType(format.Name)) return;
        if (string.IsNullOrWhiteSpace(body))
        {
            if (Property(requestBody, "required").ValueKind == JsonValueKind.True)
                throw new InvalidDataException("API仕様の必須JSON本文がありません。");
            return;
        }
        var schema = Property(format.Value, "schema");
        try
        {
            using var document = JsonDocument.Parse(body);
            if (StringProperty(schema, "type") != "object" || IsIndirect(schema)) return;
            var value = document.RootElement;
            if (value.ValueKind == JsonValueKind.Null && Property(schema, "nullable").ValueKind == JsonValueKind.True) return;
            if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("API仕様のJSON本文にはオブジェクトを指定してください。");
            foreach (var required in Items(Property(schema, "required")))
            {
                if (required.ValueKind != JsonValueKind.String) continue;
                var name = required.GetString()!;
                var field = Property(Property(schema, "properties"), name);
                if (field.ValueKind != JsonValueKind.Object || IsIndirect(field) || Property(field, "readOnly").ValueKind == JsonValueKind.True) continue;
                if (!value.TryGetProperty(name, out _)) throw new InvalidDataException($"API仕様のJSON本文に必須項目がありません: {name}");
            }
        }
        catch (JsonException ex) { throw new InvalidDataException("API仕様のJSON本文を読み取れません。", ex); }
    }

    private static bool IsJsonMediaType(string type) =>
        type.Equals("application/json", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase);

    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;
    private static string? StringProperty(JsonElement value, string name) =>
        Property(value, name) is { ValueKind: JsonValueKind.String } field ? field.GetString() : null;
    private static IEnumerable<JsonElement> Items(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    private static bool IsIndirect(JsonElement schema) =>
        new[] { "$ref", "allOf", "oneOf", "anyOf" }.Any(name => Property(schema, name).ValueKind != JsonValueKind.Undefined);

    private static bool SegmentMatches(string segment, string template)
    {
        var value = Uri.UnescapeDataString(segment);
        if (value is "." or "..") return false;
        // Split before decoding so an encoded slash in a parameter stays within its segment.
        var literals = Regex.Split(template, @"\{[^{}]+\}");
        if (literals.Length == 1) return string.Equals(value, Uri.UnescapeDataString(template), StringComparison.Ordinal);
        var pattern = string.Join(".+", literals.Select(text => Regex.Escape(Uri.UnescapeDataString(text))));
        return Regex.IsMatch(value, @"\A" + pattern + @"\z", RegexOptions.NonBacktracking | RegexOptions.Singleline);
    }
}
