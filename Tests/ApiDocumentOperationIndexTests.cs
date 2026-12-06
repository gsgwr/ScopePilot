using System.IO;
using ScopePilot.Domain;
using ScopePilot.Services;
using Xunit;

namespace ScopePilot.Tests;

public sealed class ApiDocumentOperationIndexTests
{
    private const string Document = """
        {"openapi":"3.1.0","paths":{
          "/reports~/{year}-{month}.csv":{"get":{"operationId":"download"}},
          "/café":{"post":{}}}}
        """;
    private const string Source = "#/paths/~1reports~0~1{year}-{month}.csv/get";

    [Fact]
    public void AcceptsDocumentedOperationWithQueryAndEncodedValues()
    {
        var index = ApiDocumentOperationIndex.TryCreate(Document)!;
        Verify(index, "/reports~/2026-12.csv?fields=name", "GET", "download", Source);
        Verify(index, "/caf%C3%A9", "POST", "", "#/paths/~1caf%C3%A9/post");
    }

    [Theory]
    [InlineData("/reports~/2026-12.csv", "PUT", "download", Source)]
    [InlineData("/reports~/2026-12.csv", "GET", "missing", Source)]
    [InlineData("/reports~/2026-12.json", "GET", "download", Source)]
    [InlineData("/reports~/a/b-12.csv", "GET", "download", Source)]
    [InlineData("/reports~/2026-12.csv", "GET", "download", "#/paths/~1unknown/get")]
    public void RejectsOperationsThatDisagreeWithTheCitedDefinition(string path, string method, string id, string source)
    {
        var index = ApiDocumentOperationIndex.TryCreate(Document)!;
        Assert.Throws<InvalidDataException>(() => Verify(index, path, method, id, source));
    }

    [Theory]
    [InlineData("openapi: 3.1.0")]
    [InlineData("""{"openapi":"3.1.0","paths":{"/pets":{"$ref":"other.json"}}}""")]
    [InlineData("""{"item":[],"info":{}}""")]
    public void LeavesOtherFormatsAndReferencedPathItemsToDocumentReview(string content) =>
        Assert.Null(ApiDocumentOperationIndex.TryCreate(content));

    [Fact]
    public void EmptySwaggerPathsCannotSupplyARequest()
    {
        var index = ApiDocumentOperationIndex.TryCreate("""{"swagger":"2.0","paths":{}}""")!;
        Assert.Throws<InvalidDataException>(() => Verify(index, "/pets", "GET", "", "#/paths/~1pets/get"));
    }

    private const string RequiredInputs = """
        {"openapi":"3.0.3","paths":{"/v1/pets":{"parameters":[
          {"in":"query","name":"region","required":true,"schema":{"type":"string"}},
          {"in":"query","name":"verbose","required":true,"schema":{"type":"boolean"}}
        ],"post":{"parameters":[
          {"in":"query","name":"verbose","required":false,"schema":{"type":"boolean"}},
          {"in":"header","name":"X-Version","required":true,"schema":{"type":"string"}}
        ],"requestBody":{"required":true,"content":{"application/json":{"schema":{
          "type":"object","required":["name","id"],"properties":{"name":{"type":"string"},"id":{"type":"string","readOnly":true}}
        }}}}}}}}
        """;

    [Theory]
    [InlineData("/pets?other=eu", "X-Version: 1", "{\"name\":\"Pet\"}", "region")]
    [InlineData("/pets?region=eu", "X-Other: 1", "{\"name\":\"Pet\"}", "X-Version")]
    [InlineData("/pets?region=eu", "X-Version: 1", "", "必須JSON本文")]
    [InlineData("/pets?region=eu", "X-Version: 1\nContent-Type: text/plain", "Pet", "Content-Type")]
    [InlineData("/pets?region=eu", "X-Version: 1", "{\"name\":\"Pet\"}", "Content-Type")]
    [InlineData("/pets?region=eu", "X-Version: 1\nContent-Type: application/json", "{\"other\":\"Pet\"}", "name")]
    public void MissingDocumentedInputsAreReported(string path, string headers, string body, string expected)
    {
        var index = ApiDocumentOperationIndex.TryCreate(RequiredInputs)!;
        var error = Assert.Throws<InvalidDataException>(() => Verify(index, path, "POST", "", "#/paths/~1v1~1pets/post", headers, body));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void AcceptsBasePrefixOverlapAndOperationParameterOverrides()
    {
        var index = ApiDocumentOperationIndex.TryCreate(RequiredInputs)!;
        Verify(index, "/pets?region=eu", "POST", "", "#/paths/~1v1~1pets/post", "x-version: 1\nContent-Type: application/json; charset=utf-8", "{\"name\":\"Pet\"}");
    }

    [Fact]
    public void LeavesReferencedOverridesAndAlternativeBodyEncodingsToReview()
    {
        const string mixed = """
            {"openapi":"3.1.0","paths":{"/pets":{"parameters":[
              {"in":"query","name":"region","required":true,"schema":{"type":"string"}}
            ],"post":{"parameters":[{"$ref":"#/components/parameters/OptionalRegion"}],"requestBody":{
              "required":true,"content":{"application/json":{},"multipart/form-data":{}}}}}}}
            """;
        var index = ApiDocumentOperationIndex.TryCreate(mixed)!;
        Verify(index, "/pets", "POST", "", "#/paths/~1pets/post");
    }

    private static void Verify(ApiDocumentOperationIndex index, string path, string method, string id, string source,
        string headers = "", string body = "") => index.Validate(path, new ApiRequestDraft
    {
        Method = method, Url = "https://api.example.test/v1" + path, OperationId = id, SourceReference = source,
        HeadersText = headers, Body = body
    });
}
