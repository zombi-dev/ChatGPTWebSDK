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
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    if (args.FirstOrDefault() == "--api-chat")
    {
        await ApiKeyDemo.RunAsync(args, stop.Token);
        return;
    }
    var authentication = Environment.GetEnvironmentVariable("CHATGPT_WEB_AUTH");
    if (string.IsNullOrWhiteSpace(authentication))
    {
        Console.Error.WriteLine("Configure CHATGPT_WEB_AUTH privately before starting the web example.");
        Environment.ExitCode = 2;
        return;
    }
    var mcpUrl = Environment.GetEnvironmentVariable("CHATGPT_WEB_MCP_URL");
    using var runtime = string.IsNullOrWhiteSpace(mcpUrl)
        ? ChatGPTWeb.Initialize(authentication)
        : ChatGPTWeb.Initialize(authentication, new McpConversationOptions
        {
            Servers = [new() { Label = "example", Endpoint = new Uri(mcpUrl), RequireApproval = true }],
            ApproveToolCall = (call, ct) =>
            {
                if (ct.IsCancellationRequested || Console.IsInputRedirected ||
                    call.ToolName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
                    return ValueTask.FromResult(false);
                Console.Write($"\nAllow {call.ToolName} on the configured server? Type yes to approve. ");
                return ValueTask.FromResult(Console.ReadLine() == "yes" && !ct.IsCancellationRequested);
            }
        });
    await using var web = runtime.Session();
    var models = await web.GetModelsAsync(stop.Token);
    var model = Environment.GetEnvironmentVariable("CHATGPT_WEB_MODEL") ??
        (models.FirstOrDefault(m => m.IsDefault) ?? models.FirstOrDefault())?.Id;
    if (string.IsNullOrWhiteSpace(model)) throw new InvalidOperationException();
    var chat = runtime.CreateClient(threadId: "quick-start").GetChatClient(model);
    Console.WriteLine("Type /exit to leave.");
    while (!stop.IsCancellationRequested)
    {
        Console.Write("You> ");
        var input = Console.ReadLine();
        if (input is null or "/exit") break;
        if (string.IsNullOrWhiteSpace(input)) continue;
        Console.Write("ChatGPT> ");
        await foreach (var update in chat.CompleteChatStreamingAsync(input).WithCancellation(stop.Token))
            foreach (var part in update.ContentUpdate) Console.Write(part.Text);
        Console.WriteLine();
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
catch (Exception ex)
{
    Console.Error.WriteLine($"Request failed ({ex.GetType().Name}). Check authentication, service verification and conversation state before resending.");
    Environment.ExitCode = 1;
}
