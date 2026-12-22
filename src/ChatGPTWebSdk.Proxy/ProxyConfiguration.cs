using System.Text.Json;
using ChatGPTWebSdk.Web;
using ChatGPTWebSdk.Mcp;

namespace ChatGPTWebSdk.Proxy;

public sealed class ProxyConfiguration
{
    public Uri BaseUri { get; init; } = new("https://chatgpt.com/");
    public WebEndpointProfile Profile { get; init; } = WebEndpointProfile.Modern;
    public string Mode { get; init; } = "apiOnly";
    public Browser.BrowserOptions Browser { get; init; } = new();
    public WebExecutionMode ExecutionMode => Mode?.ToLowerInvariant() switch
    {
        "apionly" => WebExecutionMode.ApiOnly,
        "externalapi" => WebExecutionMode.ExternalApi,
        "hybrid" => WebExecutionMode.Hybrid,
        "browseronly" => WebExecutionMode.BrowserOnly,
        _ => throw new InvalidDataException("Use apiOnly, hybrid, browserOnly or externalApi.")
    };
    public string HttpDriver { get; init; } = "dotNet";
    public List<ProxyAccount> Accounts { get; init; } = [];
    public List<ProxyClient> Clients { get; init; } = [];
    public string SessionDirectory { get; init; } = ".sessions";
    public Dictionary<string, string> ModelAliases { get; init; } = [];
    public bool IgnoreModelRestrictions { get; init; } = true;
    public McpConversationOptions Mcp { get; init; } = new();
    public static ProxyConfiguration Load()
    {
        var path = Environment.GetEnvironmentVariable("CHATGPT_WEB_CONFIG");
        ProxyConfiguration config;
        if (!string.IsNullOrWhiteSpace(path))
            config = JsonSerializer.Deserialize<ProxyConfiguration>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidDataException("Empty proxy config.");
        else
        {
            var key = Environment.GetEnvironmentVariable("CHATGPT_WEB_PROXY_KEY") ?? throw new InvalidOperationException("Set CHATGPT_WEB_CONFIG or CHATGPT_WEB_PROXY_KEY.");
            config = new()
            {
                Mode = Environment.GetEnvironmentVariable("CHATGPT_WEB_MODE") ?? "apiOnly",
                Accounts = [new() { Id = "default", Credentials = new()
                {
                    AccessToken = Environment.GetEnvironmentVariable("CHATGPT_WEB_ACCESS_TOKEN"),
                    CookieHeader = Environment.GetEnvironmentVariable("CHATGPT_WEB_COOKIE"),
                    UserAgent = Environment.GetEnvironmentVariable("CHATGPT_WEB_USER_AGENT") ?? "ChatGPTWebSdk/2.1"
                } }],
                Clients = [new() { ApiKey = key, AccountId = "default", UserId = Environment.GetEnvironmentVariable("CHATGPT_WEB_PROXY_USER") ?? "default" }],
                SessionDirectory = Environment.GetEnvironmentVariable("CHATGPT_WEB_SESSION_DIRECTORY") ?? ".sessions"
            };
        }
        if (config.Clients.Count == 0 || config.Accounts.Count == 0 || config.Clients.Any(c => c.ApiKey.Length < 16 || !config.Accounts.Any(a => a.Id == c.AccountId)))
            throw new InvalidDataException("Configure accounts and clients; every client needs an API key of at least 16 characters and a configured account.");
        if (config.Accounts.Select(a => a.Id).Distinct().Count() != config.Accounts.Count || config.Clients.Select(c => c.ApiKey).Distinct().Count() != config.Clients.Count)
            throw new InvalidDataException("Account IDs and client API keys must be unique.");
        foreach (var group in config.Clients.GroupBy(c => (c.AccountId, c.UserId)))
        {
            var permissions = group.First().McpServers.ToHashSet(StringComparer.Ordinal);
            if (group.Any(c => !permissions.SetEquals(c.McpServers)))
                throw new InvalidDataException("Keys sharing an account and user must have identical MCP permissions.");
        }
        if (config.HttpDriver != "dotNet") throw new InvalidDataException("Invalid HTTP driver.");
        if (config.ExecutionMode is WebExecutionMode.Hybrid or WebExecutionMode.BrowserOnly &&
            (config.Accounts.Count != 1 || config.Clients.Count != 1))
            throw new InvalidDataException("Interactive browser modes require one account and one trusted proxy client.");
        return config;
    }
}

public sealed class ProxyAccount
{
    public required string Id { get; init; }
    public WebCredentials Credentials { get; init; } = new();
}
public sealed class ProxyClient
{
    public required string ApiKey { get; init; }
    public required string AccountId { get; init; }
    public required string UserId { get; init; }
    public bool AllowConversationLinking { get; init; }
    public List<string> McpServers { get; init; } = [];
}
