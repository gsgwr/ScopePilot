using System.IO;
using System.Text.Json;
using ScopePilot.Domain;
using ScopePilot.Services;
using Xunit;

namespace ScopePilot.Tests;

public sealed class BurpItemImportTests
{
    [Fact]
    public async Task Import_ReadsMetadataFromSaveItemsAndSkipsMessages()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE items [
              <!ELEMENT items (item*)>
              <!ATTLIST items burpVersion CDATA "">
              <!ELEMENT request (#PCDATA)>
            ]>
            <items burpVersion="2026.10">
              <item>
                <time>Wed Dec 02 14:39:25 JST 2026</time>
                <url><![CDATA[https://example.test:8443/pets?name=a&active=true]]></url>
                <method>GET</method>
                <request base64="true"><![CDATA[cHJpdmF0ZQ==]]></request>
                <status>200</status>
                <mimetype>JSON</mimetype>
                <response base64="false"><![CDATA[private response]]></response>
                <comment><![CDATA[private annotation]]></comment>
              </item>
              <item><url>https://example.test/pets</url><method>POST</method><status>0</status></item>
            </items>
            """;
        var result = await ImportAsync(xml);
        Assert.Equal(2, result.Count);
        var first = result[0];
        Assert.Equal("https://example.test:8443/pets?name=a&active=true", first.Url);
        Assert.Equal("GET", first.Method);
        Assert.Equal(200, first.StatusCode);
        Assert.Equal("application/json", first.ContentType);
        Assert.Equal("Burp XML", first.Source);
        Assert.False(first.PageInspected);
        Assert.Equal("POST", result[1].Method);
        Assert.Null(result[1].StatusCode);
        var importedData = JsonSerializer.Serialize(result);
        Assert.DoesNotContain("private", importedData);
        Assert.DoesNotContain("cHJpdmF0ZQ==", importedData);
    }

    [Theory]
    [InlineData("<issues/>")]
    [InlineData("<items><item><url>file:///x</url><method>GET</method></item></items>")]
    [InlineData("<items><item><url>https://example.test</url><method>G ET</method></item></items>")]
    [InlineData("<items><item><url>https://example.test</url></item></items>")]
    [InlineData("<items><item/></items>")]
    [InlineData("<items/><items/>")]
    public async Task Import_RejectsUnsupportedOrMalformedMetadata(string xml) =>
        await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(xml));

    [Fact]
    public async Task Import_DoesNotExpandDocumentEntities()
    {
        const string xml = """
            <!DOCTYPE items [<!ENTITY indirectUrl "https://example.test/">]>
            <items><item><url>&indirectUrl;</url><method>GET</method></item></items>
            """;
        await Assert.ThrowsAsync<InvalidDataException>(() => ImportAsync(xml));
    }

    private static async Task<IReadOnlyList<ObservedRequest>> ImportAsync(string xml)
    {
        var path = Path.Combine(Path.GetTempPath(), $"scopepilot-{Guid.NewGuid():N}.xml");
        try
        {
            await File.WriteAllTextAsync(path, xml);
            return await new RequestImporter().ImportAsync(path);
        }
        finally { File.Delete(path); }
    }
}
