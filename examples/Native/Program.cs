using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Browser;
using ChatGPTWebSdk.Web;
using ChatGPTWebSdk.Codex;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Plan;

using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(args.FirstOrDefault() is "--hybrid" or "--browser" or "--plan" or "--plan-extension" ? 20 : 3));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; deadline.Cancel(); };
var ct = deadline.Token;
try
{
    switch (args.FirstOrDefault() ?? "--check")
    {
        case "--check":
            var share = ChatCode.Parse("https://chatgpt.com/share/example");
            var model = ModelInfo.FromWeb(JsonNode.Parse("""{"models":[{"slug":"example","thinking_efforts":["high"]}]}""")!).Single();
            using (var source = new MemoryStream(Encoding.UTF8.GetBytes("""{"type":"thread.started","thread_id":"sample"}""")))
            {
                int starts = 0;
                await foreach (var change in CodexEvent.ReadJsonLinesAsync(source, ct: ct))
                    if (change.Kind == CodexEventKind.ThreadStarted) starts++;
                if (starts != 1 || share.Kind != ChatKind.Share || model.Resolve(ReasoningEffort.High) != "high")
                    throw new InvalidOperationException();
            }
            Console.WriteLine("Offline check passed.");
            break;
        case "--codex-check":
            await using (var codex = await CodexClient.StartAsync(ct: ct))
            {
                int count = 0;
                await foreach (var entry in codex.ListModelsAsync(ct: ct)) count++;
                if (count == 0) throw new InvalidOperationException();
                Console.WriteLine($"Codex returned {count} models.");
            }
            break;
        case "--discover":
            await using (var web = WebSession.Connect(Required("CHATGPT_WEB_AUTH")))
            {
                var picker = await web.GetModelPickerAsync(ct);
                var projects = await web.ListProjectsAsync(conversationsPerProject: 0, ct: ct);
                var dots = await web.Dots.ListAsync(ct: ct);
                Console.WriteLine($"Merged picker offers {picker.Presets.Count} choices across {picker.Models.Count} models.");
                Console.WriteLine($"First pages contain {projects.Items.Count} projects and {dots.Items.Count} Dots.");
            }
            break;
        case "--dot":
            await using (var web = WebSession.Connect(Required("CHATGPT_WEB_AUTH")))
            {
                var room = await web.Dots.OpenAsync(Required("CHATGPT_DOT_URL"), ct);
                var page = await room.GetPageAsync(ct: ct);
                Console.WriteLine($"Read {page.Items.Count} entries. No changes requested.");
            }
            break;
        case "--plan":
        case "--plan-extension":
            await CheckPlanAsync(args[0] == "--plan-extension", ct);
            break;
        case "--confirm":
            await using (var web = WebSession.Connect(Required("CHATGPT_WEB_AUTH"), WebExecutionMode.Hybrid))
            {
                Console.WriteLine("In a new regular ChatGPT chat, send the following line and wait for the answer.");
                var prompt = "Reply only with SDK-" + Random.Shared.Next(10000, 100000);
                Console.WriteLine(prompt);
                Console.WriteLine("Enter the private chat URL. Do not share it publicly.");
                var code = await Console.In.ReadLineAsync(ct) ?? throw new InvalidOperationException();
                var reply = await web.Chat().ConfirmBrowserTurnAsync(code, prompt, ct: ct);
                if (reply.Text.Trim() != prompt.Split(' ')[^1]) throw new InvalidOperationException();
                Console.WriteLine("Verified the matching completed reply. No remote message was sent by the SDK.");
            }
            break;
        case "--browser":
        case "--hybrid":
            var browser = new BrowserOptions
            {
                ExecutablePath = Environment.GetEnvironmentVariable("CHATGPT_WEB_BROWSER_BINARY"),
                DriverPath = Environment.GetEnvironmentVariable("CHATGPT_WEB_DRIVER") ?? "chromedriver",
                StageChanged = stage => Console.WriteLine($"Browser stage {stage}")
            };
            await using (var web = args[0] == "--browser" ? WebSession.Interactive(browser)
                : WebSession.Connect(Required("CHATGPT_WEB_AUTH"), WebExecutionMode.Hybrid, browser))
            {
                var chat = web.Chat("interactive", new() { TemporaryChat = !Regular(args) });
                var word = "SDK" + Random.Shared.Next(10000, 100000);
                foreach (var prompt in new[] { "Respond with only " + word, "Repeat your previous word exactly." })
                {
                    string? final = null;
                    int updates = 0;
                    await foreach (var item in chat.StreamAsync(prompt, ct))
                    {
                        if (item.Update.Delta.Length > 0) updates++;
                        if (item.Response != null) final = item.Response.Text;
                    }
                    if (final?.Trim() != word) throw new InvalidOperationException();
                    Console.WriteLine($"Confirmed reply with {updates} text updates.");
                }
            }
            break;
        case "--web":
            await using (var web = WebSession.Connect(Required("CHATGPT_WEB_AUTH")))
            {
                var models = await web.GetModelsAsync(ct);
                var selected = models.FirstOrDefault(m => m.IsDefault) ?? models.First();
                var active = web.Chat("example", new() { TemporaryChat = !Regular(args) });
                var reply = await active.SendAsync("Reply with OK.", selected, ct: ct);
                if (reply.Text.Trim() != "OK") throw new InvalidOperationException();
                Console.WriteLine("Confirmed a ChatGPT web reply.");
            }
            break;
        case "--api-chat":
            await QuickStart.ApiKeyDemo.RunAsync(args, ct);
            break;
        case "--api":
            using (var api = new ApiSession(Required("OPENAI_API_KEY")))
            {
                var turn = new ApiTurn(Required("OPENAI_MODEL"), "Give me a one-line greeting.");
                await foreach (var item in api.StreamAsync(turn, ct: ct))
                {
                    if (item.Kind == ResponseEventKind.Text) Console.Write(item.Delta);
                    if (item.IsTerminal && item.Kind != ResponseEventKind.Completed)
                        throw new InvalidOperationException();
                }
                Console.WriteLine();
            }
            break;
        default:
            Console.Error.WriteLine("Choose --check, --codex-check, --discover, --dot, --plan, --plan-extension, --web, --hybrid, --browser, --confirm, --api or --api-chat [openai|gemini|openrouter|claude|custom|custom-responses].");
            return 2;
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex switch
    {
        WebChallengeException e => $"Verification required at {e.Stage} ({string.Join(", ", e.RequiredChallenges)}). No automatic resend.",
        BrowserInteractionException browser => $"Browser stopped at {browser.Stage} ({browser.Code}). {browser.Message}",
        OperationCanceledException => "Cancelled or timed out.",
        SdkException sdk => $"SDK error ({sdk.Code}).",
        _ => $"Example failed ({ex.GetType().Name}). Check configuration and connectivity."
    });
    return 1;
}

static bool Regular(string[] flags)
{
    if (flags.Length == 1) return false;
    if (flags is [_, "--regular"]) return true;
    throw new ArgumentException("Only --regular is supported for a saved web chat.");
}

static async Task CheckPlanAsync(bool extension, CancellationToken ct)
{
    if (extension && (Console.IsOutputRedirected || Console.IsInputRedirected))
    {
        Console.Error.WriteLine("Use a private interactive terminal for pairing.");
        throw new InvalidOperationException();
    }
    var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(local)) throw new InvalidOperationException();
    var file = Path.Combine(local, "ChatGPTWebSdk", "sdk-plan-registration.json");
    Console.WriteLine("Continue with ChatGPT to run three synthetic turns using your plan. Manage access at https://chatgpt.com/settings/usage");
    using var plan = extension
        ? await ChatGptPlan.SignInWithExtensionAsync("ChatGPT Web SDK", file, ShowCode, ct)
        : await ChatGptPlan.SignInAsync("ChatGPT Web SDK", file, ct: ct);
    var models = await plan.GetModelsAsync(ct);
    var selected = models.FirstOrDefault(m => m.IsDefault) ?? models[0];
    Console.WriteLine($"Signed in. Found {models.Count} available models.");
    var regular = plan.Chat("example");
    var temporary = plan.Chat("example", temporary: true);
    var word = "SDK" + Random.Shared.Next(10000, 50000);
    var other = "SDK" + Random.Shared.Next(50000, 100000);
    await ExpectAsync(regular, "Reply with only " + word, word);
    await ExpectAsync(temporary, "Reply with only " + other, other);
    await ExpectAsync(regular, "Repeat the previous word exactly.", word);

    async Task ExpectAsync(PlanConversation thread, string prompt, string expected)
    {
        int updates = 0;
        var reply = new StringBuilder();
        await foreach (var delta in thread.StreamAsync(prompt, selected, ct: ct))
        {
            reply.Append(delta);
            updates++;
        }
        if (reply.ToString().Trim() != expected) throw new InvalidOperationException();
        Console.WriteLine($"Confirmed {(thread.Temporary ? "temporary" : "regular")} local turn with {updates} updates.");
    }

    static void ShowCode(string code)
    {
        // This interactive example needs a private display. Do not send this value to application logs.
        Console.WriteLine("Enter this single-use code in the local extension. Keep it private.");
        Console.WriteLine(code);
    }
}

static string Required(string name)
{
    if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) return value;
    Console.Error.WriteLine($"Configure {name} first.");
    throw new InvalidOperationException();
}
