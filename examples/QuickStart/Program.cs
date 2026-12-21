using OpenAI;
using ChatGPTWebSdk.Mcp;
using QuickStart;

if (args.Contains("--smoke-test"))
{
    string? Argument(string name) { var index = Array.IndexOf(args, name); return index >= 0 && index + 1 < args.Length ? args[index + 1] : null; }
    var authenticationPath = Argument("--auth-file");
    var auth = authenticationPath is null ? Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH") : (await File.ReadAllTextAsync(authenticationPath)).Trim();
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
    var report = await SmokeCheck.RunAsync(auth, ct: timeout.Token);
    var output = Argument("--report") ?? "smoke-report.json";
    await File.WriteAllTextAsync(output, report.ToJsonString(new() { WriteIndented = true }));
    Console.WriteLine("Example check: " + report["status"] + " (" + report["code"] + "). Sanitized report: " + output);
    Environment.ExitCode = report["status"]!.GetValue<string>() switch { "passed" => 0, "blocked" => 2, _ => 1 };
    return;
}
var authentication = Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH") ??
    throw new ArgumentException("Set CHATGPT_WEB_AUTH privately before starting the web example.");
var mcpUrl = Environment.GetEnvironmentVariable("CHATGPT_WEB_MCP_URL");
using var runtime = string.IsNullOrWhiteSpace(mcpUrl)
    ? ChatGPTWeb.Initialize(authentication)
    : throw new InvalidOperationException("Register MCP tools and an approval handler explicitly in your application.");
var models = await runtime.CreateClient().GetOpenAIModelClient().GetModelsAsync();
var model = Environment.GetEnvironmentVariable("CHATGPT_WEB_MODEL") ?? models.Value.First().Id;
var chat = runtime.CreateClient(threadId: "quick-start").GetChatClient(model);
Console.WriteLine($"Using web model {model}. Type /exit to leave.");
while (true)
{
    Console.Write("You: ");
    var input = Console.ReadLine();
    if (input is null or "/exit") break;
    Console.Write("ChatGPT: ");
    await foreach (var update in chat.CompleteChatStreamingAsync(input))
        foreach (var part in update.ContentUpdate) Console.Write(part.Text);
    Console.WriteLine();
}
