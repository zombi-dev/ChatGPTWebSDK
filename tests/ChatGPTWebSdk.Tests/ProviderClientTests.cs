using System.Runtime.CompilerServices;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Protocol;
using AI = Microsoft.Extensions.AI;

namespace ChatGPTWebSdk.Tests;

public sealed class ProviderClientTests
{
    private sealed class Client : AI.IChatClient
    {
        public bool Disposed { get; private set; }
        public List<AI.ChatMessage[]> Requests { get; } = [];
        public AI.ChatFinishReason? Finish { get; set; } = AI.ChatFinishReason.Stop;
        public AI.ChatOptions? Options { get; private set; }
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() => Disposed = true;

        public Task<AI.ChatResponse> GetResponseAsync(IEnumerable<AI.ChatMessage> messages, AI.ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(messages.ToArray());
            Options = options;
            return Task.FromResult(new AI.ChatResponse(new AI.ChatMessage(AI.ChatRole.Assistant, "answer")) { FinishReason = Finish });
        }

        public async IAsyncEnumerable<AI.ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<AI.ChatMessage> messages,
            AI.ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(messages.ToArray());
            Options = options;
            yield return new(AI.ChatRole.Assistant, [new AI.TextReasoningContent("private")]);
            yield return new(AI.ChatRole.Assistant, "ab");
            yield return new(null, "cd") { FinishReason = Finish };
        }
    }

    [Fact]
    public async Task ProviderClientOwnsTransportAndGetsCleanMultiTurnHistory()
    {
        using var client = new Client();
        var first = ApiChat.FromClient(client, "vendor-model");
        Assert.Null(first.Protocol);
        Assert.Equal(["ab", "cd"], await first.StreamAsync("hello", ReasoningEffort.High).ToListAsync());
        Assert.Equal("vendor-model", client.Options?.ModelId);
        Assert.Equal(AI.ReasoningEffort.High, client.Options?.Reasoning?.Effort);
        Assert.Equal("answer", await first.SendAsync("follow-up"));
        Assert.Equal(["hello", "abcd", "follow-up"], client.Requests[1].Select(m => m.Text));
        Assert.Equal([AI.ChatRole.User, AI.ChatRole.Assistant, AI.ChatRole.User], client.Requests[1].Select(m => m.Role));
        Assert.Null(client.Options!.Reasoning);
        var second = ApiChat.FromClient(client, "vendor-model");
        await second.SendAsync("separate");
        Assert.Single(client.Requests[2]);
        await first.ClearAsync();
        await first.SendAsync("fresh");
        Assert.Single(client.Requests[3]);
        Assert.False(client.Disposed);
    }

    [Theory, InlineData("none"), InlineData("low"), InlineData("medium"), InlineData("high"), InlineData("xhigh")]
    public async Task SupportedEffortsAreMapped(string effort)
    {
        using var client = new Client();
        await ApiChat.FromClient(client, "m").SendAsync("hello", new(effort));
        Assert.Equal(effort == "xhigh" ? "extrahigh" : effort, client.Options?.Reasoning?.Effort?.ToString().ToLowerInvariant());
    }

    [Fact]
    public async Task UnrepresentableEffortsAndCancellationNeverReachTheProvider()
    {
        using var client = new Client();
        var chat = ApiChat.FromClient(client, "m");
        await Assert.ThrowsAsync<ArgumentException>(() => chat.SendAsync("hello", ReasoningEffort.Ultra));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.SendAsync("hello", ct: new(true)));
        Assert.Empty(client.Requests);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task IncompleteResultsCannotBeReplayed(bool stream)
    {
        using var client = new Client { Finish = stream ? null : AI.ChatFinishReason.Length };
        var chat = ApiChat.FromClient(client, "m");
        if (stream)
            await Assert.ThrowsAsync<SdkException>(async () => await chat.StreamAsync("partial").ToListAsync());
        else
            await Assert.ThrowsAsync<SdkException>(() => chat.SendAsync("partial"));
        client.Finish = AI.ChatFinishReason.Stop;
        await chat.SendAsync("fresh");
        Assert.Single(client.Requests[1]);
    }
}
