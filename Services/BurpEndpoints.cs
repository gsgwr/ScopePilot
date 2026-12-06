using System.Net.Sockets;

namespace ScopePilot.Services;

// Where ScopePilot reaches Burp. Defaults match Burp's standard listener and the Burp MCP Server
// extension; a dedicated Burp instance can be selected with environment variables.
public static class BurpEndpoints
{
    public const string ProxyVariable = "SCOPEPILOT_BURP_PROXY";
    public const string McpVariable = "SCOPEPILOT_BURP_MCP_URL";
    public const string DefaultProxy = "http://127.0.0.1:8080";
    public const string DefaultMcp = "http://127.0.0.1:9876";

    public static string Proxy => Resolve(Environment.GetEnvironmentVariable(ProxyVariable), DefaultProxy);
    public static string Mcp => Resolve(Environment.GetEnvironmentVariable(McpVariable), DefaultMcp);

    // Only loopback http endpoints are accepted so a typo cannot send traffic to another host.
    internal static string Resolve(string? configured, string fallback)
    {
        if (string.IsNullOrWhiteSpace(configured)) return fallback;
        if (!Uri.TryCreate(configured.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "http" || !uri.IsLoopback ||
            uri.IsDefaultPort || uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query))
            throw new InvalidOperationException($"Burpの接続先はhttp://127.0.0.1:ポート番号の形式で指定してください: {configured}");
        return uri.GetLeftPart(UriPartial.Authority);
    }

    public static async Task<bool> IsReachableAsync(string endpoint, TimeSpan timeout)
    {
        var uri = new Uri(endpoint);
        try
        {
            using var client = new TcpClient();
            using var cancellation = new CancellationTokenSource(timeout);
            await client.ConnectAsync(uri.Host, uri.Port, cancellation.Token);
            return true;
        }
        catch { return false; }
    }
}
