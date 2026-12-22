using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;

namespace ChatGPTWebSdk.OpenAI;

public sealed partial class ApiSession
{
    private readonly ConcurrentDictionary<(ConversationScope Owner, string Model, ApiChatProtocol Protocol, bool Temporary), ApiChat> _chats = new();

    /// <summary>Open an in-memory text thread. Uses Responses on OpenAI and Chat Completions on other API roots.
    /// This does not create a server conversation or use the tools configured for server-managed turns.</summary>
    public ApiChat OpenChat(string model, string thread = "default", string userId = "default", bool temporary = false,
        ApiChatProtocol? protocol = null) => OpenChat(model, new ConversationScope("api", userId, thread), temporary, protocol);

    internal ApiChat OpenChat(string model, ConversationScope owner, bool temporary, ApiChatProtocol? protocol)
    {
        Check();
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var selected = protocol ?? (_baseUri == ApiEndpoints.OpenAI ? ApiChatProtocol.Responses : ApiChatProtocol.ChatCompletions);
        if (!Enum.IsDefined(selected)) throw new ArgumentOutOfRangeException(nameof(protocol));
        return _chats.GetOrAdd((owner, model, selected, temporary), static (key, session) =>
            new ApiChat(session, key.Model, key.Protocol, key.Temporary), this);
    }
}

/// <summary>A local, serialized text conversation with one model and one API provider.
/// Each request includes the completed turns. Only a fully consumed successful reply extends history.</summary>
public sealed partial class ApiChat
{
    private const int MaxCharacters = 4 * 1024 * 1024;
    private readonly ApiSession? _session;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<ChatMessage> _history = [];
    private int _characters;
    public string Model { get; }
    /// <summary>Null when a caller-supplied IChatClient controls the wire protocol.</summary>
    public ApiChatProtocol? Protocol { get; }
    public bool Temporary { get; }

    internal ApiChat(ApiSession session, string model, ApiChatProtocol protocol, bool temporary) =>
        (_session, Model, Protocol, Temporary) = (session, model, protocol, temporary);

    /// <summary>Forget the local transcript. Provider retention is controlled by the provider.</summary>
    public async Task ClearAsync(CancellationToken ct = default)
    {
        _session?.Check();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { _history.Clear(); _characters = 0; }
        finally { _gate.Release(); }
    }

    public async Task<string> SendAsync(string prompt, ReasoningEffort? effort = null, CancellationToken ct = default)
    {
        var messages = await BeginAsync(prompt, ct).ConfigureAwait(false);
        try
        {
            var text = _session == null
                ? await ProviderReplyAsync(messages, effort, ct).ConfigureAwait(false)
                : Protocol == ApiChatProtocol.Responses
                    ? ApiChatText.Response(await _session.Client.Responses.CreateAsync(Response(messages, effort), ct).ConfigureAwait(false))
                    : ApiChatText.Completion(await _session.Client.Chat.CompleteAsync(Completion(messages, effort), ct).ConfigureAwait(false));
            Commit(prompt, text, ct);
            return text;
        }
        catch (JsonException) { throw JsonFields.Invalid(); }
        finally { _gate.Release(); }
    }

    public async IAsyncEnumerable<string> StreamAsync(string prompt, ReasoningEffort? effort = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var messages = await BeginAsync(prompt, ct).ConfigureAwait(false);
        try
        {
            var deltas = _session == null
                ? ProviderStreamAsync(messages, effort, ct)
                : Protocol == ApiChatProtocol.Responses
                    ? ApiChatText.ResponseStream(_session.Client.Responses.StreamAsync(Response(messages, effort), ct), ct)
                    : ApiChatText.CompletionStream(_session.Client.Chat.StreamAsync(Completion(messages, effort), ct), ct);
            var text = new StringBuilder();
            await foreach (var delta in deltas.ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                if (delta.Length > MaxCharacters - text.Length) throw TooLarge();
                text.Append(delta);
                yield return delta;
            }
            Commit(prompt, text.ToString(), ct);
        }
        finally { _gate.Release(); }
    }

    private async Task<ChatMessage[]> BeginAsync(string prompt, CancellationToken ct)
    {
        _session?.Check();
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _session?.Check();
            if (prompt.Length > MaxCharacters - _characters)
                throw new SdkException("Clear this chat or start a shorter thread.", "api_history_limit");
            return [.. _history, new("user", prompt)];
        }
        catch { _gate.Release(); throw; }
    }

    private void Commit(string prompt, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _session?.Check();
        if (string.IsNullOrWhiteSpace(text)) throw ApiChatText.Incomplete();
        if (text.Length > MaxCharacters) throw TooLarge();
        _history.Add(new("user", prompt));
        _history.Add(new("assistant", text));
        _characters += prompt.Length + text.Length;
    }

    private static SdkException TooLarge() => new("The API reply exceeded the local limit.", "response_too_large");

    private ResponseRequest Response(ChatMessage[] messages, ReasoningEffort? effort) => new()
    {
        Model = Model, Effort = effort, Extra = new() { ["store"] = false },
        // Some Responses servers require the discriminator to parse replayed assistant messages.
        Input = new JsonArray(messages.Select(m => new JsonObject
            { ["type"] = "message", ["role"] = m.Role, ["content"] = m.Content }).ToArray())
    };

    private ChatCompletionRequest Completion(ChatMessage[] messages, ReasoningEffort? effort) => new()
    {
        Model = Model, Messages = messages,
        Extra = effort == null ? new() : new() { ["reasoning_effort"] = effort.Value }
    };
}
