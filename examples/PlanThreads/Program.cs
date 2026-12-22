using ChatGPTWebSdk.Plan;
using ChatGPTWebSdk.Protocol;

// No sign-in or plan usage unless requested. Keep the approval page out of recordings.
if (args is not ["--live"])
{
    Console.WriteLine("Run with --live to send three sample messages using your ChatGPT plan.");
    return args.Length == 0 ? 0 : 2;
}

using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; deadline.Cancel(); };
var ct = deadline.Token;
bool color = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
string Paint(string style, string value) => color ? $"\u001b[{style}m{value}\u001b[0m" : value;

try
{
    var home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(home)) throw new InvalidOperationException();
    var file = Path.Combine(home, "ChatGPTWebSdk", "sdk-plan-registration.json");
    Console.WriteLine("Choose your account in the browser. This demo uses three turns on your ChatGPT plan.");
    using var plan = await ChatGptPlan.SignInAsync("ChatGPT Web SDK", file, ct: ct);
    var models = await plan.GetModelsAsync(ct);
    var model = models.FirstOrDefault(m => m.IsDefault) ?? models.First();

    // Same user and thread name, separate text histories. No persistent store or website chat.
    var regular = plan.Chat("voyage");
    var temporary = plan.Chat("voyage", temporary: true);
    Console.WriteLine($"{Paint("1;36", "ChatGPT Web SDK")}   {Paint("90", "/")}   {Paint("1", "Two threads, one name")}");
    Console.WriteLine(Paint("90", "────────────────────────────────────────────────────────────────────"));
    await TurnAsync(regular,   "Our ship is called Aurora. Reply with the name only.");
    await TurnAsync(temporary, "Our ship is called Vega. Reply with the name only.");
    await TurnAsync(regular,   "What is our ship called? Reply with the name only.");
    return 0;

    async Task TurnAsync(PlanConversation thread, string prompt)
    {
        var label = thread.Temporary ? Paint("1;35", "temporary") : Paint("1;36", "regular  ");
        Console.WriteLine($"\n{label}   {prompt}");
        Console.Write("            " + Paint("90", "↳ "));
        await foreach (var delta in thread.StreamAsync(prompt, model, ct: ct))
        {
            // This example expects short names. Never interpret model output as terminal control codes.
            var text = new string(delta.Where(c => !char.IsControl(c)).ToArray());
            Console.Write(Paint("1;32", text));
        }
        Console.WriteLine();
    }
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Cancelled or timed out.");
    return 1;
}
catch (SdkException e)
{
    Console.Error.WriteLine($"The SDK stopped ({e.Code}).");
    return 1;
}
catch (Exception)
{
    Console.Error.WriteLine("Could not run the demo. Check the local registration and network connection.");
    return 1;
}
