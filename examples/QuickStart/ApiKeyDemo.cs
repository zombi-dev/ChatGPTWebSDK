using ChatGPTWebSdk.OpenAI;

namespace QuickStart;

internal static class ApiKeyDemo
{
    public static async Task RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length > 2) throw new ArgumentException("Choose a single API provider.");
        var provider = args.Length == 1 ? "openai" : args[1];
        var (root, prefix) = provider switch
        {
            "openai" => (ApiEndpoints.OpenAI, "OPENAI"),
            "gemini" => (ApiEndpoints.Gemini, "GEMINI"),
            "openrouter" => (ApiEndpoints.OpenRouter, "OPENROUTER"),
            "claude" => (ApiEndpoints.ClaudeCompatibility, "ANTHROPIC"),
            "custom" or "custom-responses" => (new Uri(Required("AI_BASE_URL")), "AI"),
            _ => throw new ArgumentException("Unknown provider. Choose openai, gemini, openrouter, claude, custom or custom-responses.")
        };
        using var api = new ApiSession(Required(prefix + "_API_KEY"), baseUri: root);
        var chat = api.OpenChat(Required(prefix + "_MODEL"), protocol: provider == "custom-responses" ? ApiChatProtocol.Responses : null);
        Console.WriteLine($"API chat via {root.Host} ({chat.Protocol}). Provider charges may apply. Type /clear or /exit.");
        while (!ct.IsCancellationRequested)
        {
            Console.Write("You> ");
            var prompt = await Console.In.ReadLineAsync(ct);
            if (prompt is null or "/exit") break;
            if (string.IsNullOrWhiteSpace(prompt)) continue;
            if (prompt == "/clear") { await chat.ClearAsync(ct); continue; }
            Console.Write("AI> ");
            await foreach (var part in chat.StreamAsync(prompt, ct: ct)) Console.Write(part);
            Console.WriteLine();
        }
    }

    private static string Required(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(value)) return value;
        Console.Error.WriteLine($"Configure {name} privately before starting API chat.");
        throw new InvalidOperationException();
    }
}
