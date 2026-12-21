using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Codex;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Tests;

public sealed class CodexProtocolTests
{
    [Theory]
    [InlineData("thread.started", CodexEventKind.ThreadStarted)]
    [InlineData("thread/started", CodexEventKind.ThreadStarted)]
    [InlineData("turn.started", CodexEventKind.TurnStarted)]
    [InlineData("turn/started", CodexEventKind.TurnStarted)]
    [InlineData("turn.failed", CodexEventKind.Failed)]
    [InlineData("turn.completed", CodexEventKind.Completed)]
    [InlineData("item/agentMessage/delta", CodexEventKind.TextDelta)]
    [InlineData("item.agent_message.delta", CodexEventKind.TextDelta)]
    [InlineData("item/reasoning/summaryTextDelta", CodexEventKind.ReasoningDelta)]
    [InlineData("item/reasoning/textDelta", CodexEventKind.ReasoningDelta)]
    [InlineData("thread/goal/cleared", CodexEventKind.GoalCleared)]
    [InlineData("thread/tokenUsage/updated", CodexEventKind.Usage)]
    [InlineData("error", CodexEventKind.Error)]
    [InlineData("future/event", CodexEventKind.Unknown)]
    public void DecodeBothProtocolFamilies(string method, CodexEventKind kind)
    {
        var frame = CodexEvent.Parse(JsonSerializer.Serialize(new { method, @params = new { threadId = "t", turnId = "u", delta = "private" } }));
        Assert.Equal(kind, frame.Kind);
        Assert.Equal("t", frame.ThreadId);
        Assert.Equal("u", frame.TurnId);
        Assert.DoesNotContain("private", frame.ToString());
    }

    [Theory]
    [InlineData("mcp_tool_call")]
    [InlineData("mcpToolCall")]
    [InlineData("commandExecution")]
    [InlineData("command_execution")]
    [InlineData("file_change")]
    [InlineData("fileChange")]
    [InlineData("dynamicToolCall")]
    [InlineData("webSearch")]
    [InlineData("web_search")]
    public void ToolItemsAreObservedAndNeverConvertedIntoChatText(string type)
    {
        foreach (var method in new[] { "item.started", "item/started", "item/completed", "item.completed" })
        {
            var parsed = CodexEvent.Parse(JsonSerializer.Serialize(new { method, @params = new { item = new { type, text = "private" } } }));
            Assert.Equal(method.EndsWith("started", StringComparison.Ordinal) ? CodexEventKind.ToolStarted : CodexEventKind.ToolCompleted, parsed.Kind);
            Assert.Null(parsed.Text);
        }
    }

    [Theory]
    [InlineData("active", GoalStatus.Active)]
    [InlineData("paused", GoalStatus.Paused)]
    [InlineData("blocked", GoalStatus.Blocked)]
    [InlineData("usageLimited", GoalStatus.UsageLimited)]
    [InlineData("budgetLimited", GoalStatus.BudgetLimited)]
    [InlineData("complete", GoalStatus.Complete)]
    [InlineData("future", GoalStatus.Unknown)]
    public void GoalNotificationsRetainBudgets(string status, GoalStatus expected)
    {
        var parsed = CodexEvent.Parse(JsonSerializer.Serialize(new { method = "thread/goal/updated", @params = new {
            threadId = "thread", goal = new { threadId = "thread", objective = "private", status, tokenBudget = 200, tokensUsed = 100, timeUsedSeconds = 30 } } }));
        Assert.Equal(expected, parsed.Goal!.Status);
        Assert.Equal(200, parsed.Goal.TokenBudget);
        Assert.Equal(100, parsed.Goal.TokensUsed);
        Assert.DoesNotContain("private", parsed.Goal.ToString());
    }

    [Theory, InlineData("\n"), InlineData("\r"), InlineData("\r\n")]
    public async Task ExecJsonLinesRemainBoundToTheCorrectThread(string separator)
    {
        var json = string.Join(separator,
            """{"type":"thread.started","thread_id":"t1"}""", "",
            """{"type":"item.completed","item":{"id":"a","type":"agent_message","text":"🚀"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":10,"output_tokens":1}}""",
            """{"type":"thread.started","thread_id":"t2"}""", """{"type":"turn.failed"}""");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var events = await CodexEvent.ReadJsonLinesAsync(stream).ToListAsync();
        Assert.Equal("🚀", events[1].Text);
        Assert.Equal(1, events[2].OutputTokens);
        Assert.Equal(10, events[2].InputTokens);
        Assert.Equal(["t1","t1","t1","t2","t2"], events.Select(e => e.ThreadId));
        Assert.True(stream.CanRead);
    }

    private sealed class RpcFixture : IAsyncDisposable
    {
        private readonly Pipe _commands = new(), _responses = new();
        private readonly StreamReader _requests;
        private readonly StreamWriter _answers;
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(10));
        public CancellationToken Token => _deadline.Token;
        public CodexConnection Connection { get; }
        public RpcFixture(int capacity = 10)
        {
            _requests = new(_commands.Reader.AsStream());
            _answers = new(_responses.Writer.AsStream()) { AutoFlush = true };
            Connection = new(new StreamWriter(_commands.Writer.AsStream()), new StreamReader(_responses.Reader.AsStream()),
                new() { EventBufferCapacity = capacity, RequestTimeout = TimeSpan.FromSeconds(5) });
        }
        public async Task<JsonObject> Read(string? method)
        {
            var row = JsonFields.Parse((await _requests.ReadLineAsync(Token))!);
            Assert.Equal(method, row.Text("method"));
            return row;
        }
        public Task Notify(string method, object data) => _answers.WriteLineAsync(JsonSerializer.Serialize(new { method, @params = data }));
        public Task Write(object frame) => _answers.WriteLineAsync(JsonSerializer.Serialize(frame));
        public Task Respond(JsonObject request, object result) => Write(new { id = request["id"], result });
        public async Task<CodexClient> Open()
        {
            var pending = CodexClient.ConnectAsync(Connection, Token);
            var start = await Read("initialize");
            Assert.True(start["params"]!["capabilities"].Number<bool>("experimentalApi"));
            await Respond(start, new { });
            await Read("initialized");
            return await pending;
        }
        public async ValueTask DisposeAsync()
        {
            await Connection.DisposeAsync();
            _deadline.Dispose();
            _requests.Dispose();
            await _answers.DisposeAsync();
        }
    }

    [Fact]
    public async Task RequestsMayCompleteOutOfOrderAndInteractiveCommandsAreDenied()
    {
        await using var peer = new RpcFixture();
        await using var client = await peer.Open();
        var plan = client.GetPlanAsync(peer.Token);
        var usage = client.GetUsageAsync("t", ct:peer.Token);
        var p = await peer.Read("account/read");
        var u = await peer.Read("account/usage/read");
        await peer.Write(new { id = "interactive", method = "item/commandExecution/requestApproval", @params = new {} });
        var denial = await peer.Read(null);
        Assert.Equal(-32601, denial["error"].Number<int>("code"));
        await peer.Respond(u, new { threadUsage = new { threadId = "t", estimatedUsageUsdMicros = 70 } });
        Assert.Equal(UsageSource.Unavailable, (await usage).CostSource);
        await peer.Respond(p, new { account = new { planType = "proLite" } });
        Assert.Equal(AccountPlan.ProLite, await plan);
        var optedIn = client.GetUsageAsync("t", includeEstimates:true, ct:peer.Token);
        await peer.Respond(await peer.Read("account/usage/read"), new { threadUsage = new { threadId = "t", estimatedUsageUsdMicros = 70 } });
        Assert.Equal(UsageSource.Estimated, (await optedIn).CostSource);
    }

    [Fact]
    public async Task ThreadGoalsMcpAndEarlyTurnNotificationsUseOneConnection()
    {
        await using var peer = new RpcFixture();
        await using var client = await peer.Open();
        var open = client.ResumeAsync("t", peer.Token);
        var request = await peer.Read("thread/resume");
        Assert.Equal("read-only", request["params"].Text("sandbox"));
        await peer.Respond(request, new { thread = new { id = "t" } });
        var thread = await open;
        var goal = thread.SetGoalAsync("objective", 200, peer.Token);
        var set = await peer.Read("thread/goal/set");
        Assert.Equal("user", set["params"].Text("origin"));
        var active = new { threadId = "t", objective = "objective", status = "active", tokensUsed = 0, timeUsedSeconds = 0 };
        await peer.Respond(set, new { goal = active });
        Assert.Equal(GoalStatus.Active, (await goal).Status);
        var pause = thread.PauseGoalAsync(ct:peer.Token);
        var paused = await peer.Read("thread/goal/set");
        Assert.Equal("paused", paused["params"].Text("status"));
        await peer.Respond(paused, new { goal = active with { status = "paused" } });
        Assert.Equal(GoalStatus.Paused, (await pause).Status);
        var clear = thread.ClearGoalAsync(peer.Token);
        await peer.Respond(await peer.Read("thread/goal/clear"), new { cleared = true });
        Assert.True(await clear);
        var current = thread.GetGoalAsync(peer.Token);
        await peer.Respond(await peer.Read("thread/goal/get"), new { goal = (string?)null });
        Assert.Null(await current);
        var omitted = thread.GetGoalAsync(peer.Token);
        await peer.Respond(await peer.Read("thread/goal/get"), new { });
        Assert.Null(await omitted);
        var call = thread.CallMcpToolAsync("math","add", new() { ["a"] = 5 },peer.Token);
        var tool = await peer.Read("mcpServer/tool/call");
        Assert.Equal("t", tool["params"].Text("threadId"));
        await peer.Respond(tool, new { content = new[] { new { type = "text", text = "sum" } } });
        Assert.Equal("sum",(await call)["content"]![0].Text("text"));
        var send = thread.SendAsync("test", effort:ReasoningEffort.Low, ct:peer.Token);
        var start = await peer.Read("turn/start");
        Assert.Equal("low", start["params"].Text("effort"));
        await peer.Notify("item/completed", new { threadId = "t", turnId = "u", item = new { type = "agentMessage", text = "answer" } });
        await peer.Notify("item/completed", new { threadId = "t", turnId = "v", item = new { type = "agentMessage", text = "unrelated" } });
        await peer.Respond(start, new { turn = new { id = "u" } });
        await peer.Notify("turn/completed", new { threadId = "t", turn = new { id = "u", status = "completed" } });
        Assert.Equal("answer", await send);
    }

    [Fact]
    public async Task AbandonedTurnInterruptsOnceAndReleasesSubscription()
    {
        await using var peer = new RpcFixture();
        var thread = new CodexThread(peer.Connection, new("t",null,null,false,null));
        var stream = thread.StreamAsync("hello", ct:peer.Token).GetAsyncEnumerator();
        var read = stream.MoveNextAsync();
        await peer.Respond(await peer.Read("turn/start"), new { turn = new { id = "u" } });
        await peer.Notify("item/agentMessage/delta", new { threadId = "t", turnId = "u", delta = "hi" });
        Assert.True(await read);
        Assert.Equal("thread_busy", Assert.Throws<SdkException>(() => peer.Connection.Subscribe("t")).Code);
        var done = stream.DisposeAsync();
        var interrupt = await peer.Read("turn/interrupt");
        Assert.Equal("u", interrupt["params"].Text("turnId"));
        await peer.Respond(interrupt, new {});
        await done;
        peer.Connection.Subscribe("t");
    }

    [Fact]
    public async Task BufferOverflowFailsInsteadOfDroppingNotifications()
    {
        await using var peer = new RpcFixture(1);
        var channel = peer.Connection.Subscribe("t");
        await peer.Notify("thread/goal/cleared", new { threadId = "t" });
        await peer.Notify("thread/goal/cleared", new { threadId = "t" });
        var done = peer.Connection.RequestAsync("barrier", new {}, peer.Token);
        await peer.Respond(await peer.Read("barrier"), new {});
        await done;
        await channel.ReadAsync(peer.Token);
        Assert.Equal("codex_buffer_full", (await Assert.ThrowsAsync<SdkException>(() => channel.Completion)).Code);
    }

    [Fact]
    public async Task UnsupportedRpcErrorsNeverIncludeThePrivateErrorMessage()
    {
        await using var peer = new RpcFixture();
        await using var client = await peer.Open();
        var limits = client.GetLimitsAsync(ct:peer.Token);
        await peer.Write(new { id = (await peer.Read("account/rateLimits/read"))["id"], error = new { code = -32601, message = "private" } });
        var error = await Assert.ThrowsAsync<CodexRpcException>(() => limits);
        Assert.Equal("codex_method_unsupported", error.Code);
        Assert.DoesNotContain("private",error.ToString());
    }
}
