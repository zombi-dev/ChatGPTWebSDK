using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.OpenAI;
using ChatGPTWebSdk.Protocol;
using ChatGPTWebSdk.Storage;

namespace ChatGPTWebSdk.Plan;

public sealed partial class ChatGptPlan
{
    private readonly InMemoryConversationStore _local = new();
    private readonly InMemoryConversationStore _temporary = new();

    /// <summary>Open a local thread. The Responses API does not create a website conversation.
    /// A temporary thread never reads from or writes to the supplied persistent store.</summary>
    public PlanConversation Chat(string thread = "default", bool temporary = false,
        IConversationStore? store = null, string userId = "default") =>
        new(this, new("plan-" + Binding, userId, thread), temporary ? _temporary : store ?? _local, temporary);

    private async IAsyncEnumerable<ServerSentEvent> FramesAsync(JsonObject body, [EnumeratorCancellation] CancellationToken ct)
    {
        using var response = await RequestAsync(body, ct).ConfigureAwait(false);
        // The plan endpoint can omit Content-Type on a successful SSE response.
        // Never accept explicitly different media, unframed data or EOF as proof of success.
        if (response.Content.Headers.Contains("Content-Type") &&
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            throw new SdkException("Expected an event stream from the Responses API.", "unexpected_content_type");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await foreach (var item in ServerSentEvents.ReadAsync(stream, cancellationToken: ct).ConfigureAwait(false))
        {
            if (item.Data != "[DONE]" && !string.IsNullOrWhiteSpace(item.Data))
            {
                var data = JsonFields.Parse(item.Data);
                if (data.Text("type") is "response.failed" or "error")
                    throw Rejection(data["response"]?["error"].Text("code") ?? data["error"].Text("code") ?? data.Text("code"));
            }
            yield return item;
        }
    }

    internal IAsyncEnumerable<ResponseEvent> GenerateAsync(JsonObject body, CancellationToken ct) =>
        ResponseEvent.Decode(FramesAsync(body, ct), ct: ct);
}

/// <summary>Responses API chat with local text history and no implicit web or billing fallback.</summary>
public sealed class PlanConversation
{
    private readonly ChatGptPlan _plan;
    private readonly IConversationStore _store;
    private readonly ConversationScope _scope;
    public bool Temporary { get; }
    internal PlanConversation(ChatGptPlan plan, ConversationScope scope, IConversationStore store, bool temporary)
        => (_plan, _scope, _store, Temporary) = (plan, scope, store, temporary);

    public Task<string> SendAsync(string prompt, ModelInfo? model = null, ReasoningEffort? effort = null,
        CancellationToken ct = default) => SendAsync(prompt, [], model, effort, ct);

    /// <summary>Attachments apply to this turn only. The saved local context contains the prompt and answer text.</summary>
    public async Task<string> SendAsync(string prompt, IReadOnlyList<PlanAttachment> attachments, ModelInfo? model = null,
        ReasoningEffort? effort = null, CancellationToken ct = default)
    {
        var reply = new StringBuilder();
        await foreach (var delta in StreamAsync(prompt, attachments, model, effort, ct).ConfigureAwait(false)) reply.Append(delta);
        return reply.ToString();
    }

    public IAsyncEnumerable<string> StreamAsync(string prompt, ModelInfo? model = null, ReasoningEffort? effort = null,
        CancellationToken ct = default) => StreamAsync(prompt, [], model, effort, ct);

    /// <summary>Inline files and images are sent directly with the turn. No file ID or local path is transmitted.</summary>
    public async IAsyncEnumerable<string> StreamAsync(string prompt, IReadOnlyList<PlanAttachment> attachments,
        ModelInfo? model = null, ReasoningEffort? effort = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(attachments);
        if (attachments.Count > 8) throw new ArgumentException("At most eight attachments per plan turn.", nameof(attachments));
        var files = attachments.ToArray();
        if (files.Length > 8 || files.Any(f => f is null) || files.Sum(f => (long)f.Bytes.Length) > PlanAttachment.MaxBytes)
            throw new ArgumentException("Provide up to eight attachments totaling at most 8 MiB.", nameof(attachments));
        await using var lease = await _store.AcquireAsync(_scope, ct).ConfigureAwait(false);
        var state = lease.State;
        if (state.Scope != _scope || state.ConversationId != null || state.RequiresReconciliation ||
            state.TemporaryChat != null && state.TemporaryChat != Temporary ||
            state.History.Count != 0 && state.ConversationOrigin != "plan")
            throw new SdkException("Select a separate local thread for this plan.", "plan_history_mismatch");
        if (state.History.Sum(m => (long)m.Text.Length) + prompt.Length > 4 * 1024 * 1024)
            throw new SdkException("Start a new chat to limit the context sent to the plan.", "plan_history_limit");
        if (model == null)
        {
            var models = await _plan.GetModelsAsync(ct).ConfigureAwait(false);
            model = models.FirstOrDefault(m => m.IsDefault) ?? models[0];
        }
        var input = new JsonArray();
        foreach (var message in state.History)
        {
            if (message.Role is not ("user" or "assistant") || message.Content != null)
                throw new SdkException("Cannot send this thread as a local text chat.", "plan_history_mismatch");
            input.Add(new JsonObject { ["role"] = message.Role, ["content"] = message.Text });
        }
        JsonNode content = JsonValue.Create(prompt)!;
        if (files.Length != 0)
        {
            var parts = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = prompt });
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                parts.Add(file.ToPart());
            }
            content = parts;
        }
        input.Add(new JsonObject { ["role"] = "user", ["content"] = content });
        var body = new JsonObject { ["model"] = model.Id, ["input"] = input, ["stream"] = true, ["store"] = false };
        if (model.Resolve(effort) is string level) body["reasoning"] = new JsonObject { ["effort"] = level };
        var text = new StringBuilder();
        await foreach (var item in _plan.GenerateAsync(body, ct).ConfigureAwait(false))
        {
            switch (item.Kind)
            {
                case ResponseEventKind.Text when item.Delta is { Length: > 0 } delta:
                    if (text.Length + delta.Length > 4 * 1024 * 1024)
                        throw new SdkException("Plan reply exceeds the response limit.", "response_too_large");
                    text.Append(delta);
                    yield return delta;
                    break;
                case ResponseEventKind.Completed when text.Length != 0:
                    ct.ThrowIfCancellationRequested();
                    state.TemporaryChat = Temporary;
                    state.ConversationOrigin = "plan";
                    state.History.Add(new(Guid.NewGuid().ToString("N"), "user", prompt));
                    state.History.Add(new(item.ResponseId!, "assistant", text.ToString()));
                    await lease.SaveAsync(ct).ConfigureAwait(false);
                    yield break;
                default:
                    if (item.IsTerminal) throw new SdkException("No completed text response was returned.", "plan_incomplete");
                    break;
            }
        }
        throw new SdkException("The plan stream ended without confirmation.", "response_interrupted");
    }
}
