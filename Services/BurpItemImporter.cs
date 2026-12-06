using System.Xml;
using ScopePilot.Domain;

namespace ScopePilot.Services;

internal static class BurpItemImporter
{
    public static async Task<IReadOnlyList<ObservedRequest>> ImportAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        // Burp includes a DTD describing the export format. No declarations or entities are needed.
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true, DtdProcessing = DtdProcessing.Ignore, XmlResolver = null
        });
        try
        {
            await reader.MoveToContentAsync();
            if (!reader.IsStartElement("items", string.Empty))
                throw new InvalidDataException("BurpのSave itemsで保存したXML（items/item形式）を選択してください。");

            var observations = new List<ObservedRequest>();
            var empty = reader.IsEmptyElement;
            await reader.ReadAsync();
            if (!empty)
            {
                while (await reader.MoveToContentAsync() == XmlNodeType.Element)
                {
                    if (!reader.IsStartElement("item", string.Empty))
                        throw new InvalidDataException("Burp XMLのitems直下に未対応の要素があります。");
                    observations.Add(await ReadItemAsync(reader, observations.Count + 1));
                }
                if (reader.NodeType != XmlNodeType.EndElement)
                    throw new InvalidDataException("Burp XMLのitems要素が不正です。");
                await reader.ReadAsync();
            }
            await reader.MoveToContentAsync();
            return observations;
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"Burp XMLの{ex.LineNumber}行目を読み取れません。BurpのSave itemsで再出力してください。", ex);
        }
    }

    private static async Task<ObservedRequest> ReadItemAsync(XmlReader reader, int number)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var empty = reader.IsEmptyElement;
        await reader.ReadAsync();
        if (!empty)
        {
            while (await reader.MoveToContentAsync() == XmlNodeType.Element)
            {
                if (reader.NamespaceURI.Length == 0 && reader.Name is "url" or "method" or "status" or "mimetype")
                {
                    var name = reader.Name;
                    var value = await reader.ReadElementContentAsStringAsync();
                    if (!fields.TryAdd(name, value))
                        throw new InvalidDataException($"Burp XMLの{number}件目に{name}が重複しています。");
                }
                else
                    await reader.SkipAsync(); // Includes the full HTTP messages, whether plain text or Base64.
            }
            if (reader.NodeType != XmlNodeType.EndElement)
                throw new InvalidDataException($"Burp XMLの{number}件目のitem要素が不正です。");
            await reader.ReadAsync();
        }

        var url = fields.GetValueOrDefault("url", string.Empty);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
            url.Contains('\\') || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
            throw new InvalidDataException($"Burp XMLの{number}件目には有効なHTTP/HTTPS URLが必要です。");
        var method = fields.GetValueOrDefault("method", string.Empty);
        if (method.Length == 0 || method.Any(c => !char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c)))
            throw new InvalidDataException($"Burp XMLの{number}件目のHTTPメソッドが不正です。");

        var status = fields.GetValueOrDefault("status");
        int? statusCode = null;
        if (!string.IsNullOrWhiteSpace(status) && status != "0")
        {
            if (status.Length != 3 || !status.All(char.IsAsciiDigit) || status[0] == '0')
                throw new InvalidDataException($"Burp XMLの{number}件目のHTTPステータスが不正です。");
            statusCode = int.Parse(status, System.Globalization.CultureInfo.InvariantCulture);
        }
        var mime = fields.GetValueOrDefault("mimetype", string.Empty).Trim();
        return new ObservedRequest
        {
            Url = url, Method = method, StatusCode = statusCode, Source = "Burp XML",
            ContentType = mime.ToUpperInvariant() switch
            {
                "HTML" => "text/html", "JSON" => "application/json", "CSS" => "text/css",
                "SCRIPT" => "application/javascript", "XML" => "application/xml",
                "TEXT" => "text/plain", _ => mime
            }
        };
    }
}
