using System.Runtime.CompilerServices;
using System.Text;
using ChatGPTWebSdk.Accounts;
using AI = Microsoft.Extensions.AI;

namespace ChatGPTWebSdk.OpenAI;

public sealed partial class ApiChat
{
    private readonly AI.IChatClient? _provider;

    /// <summary>Start an independent in-memory thread with a caller-owned, authenticated provider client.
    /// The client controls authentication, billing, transport, cancellation and its own errors.</summary>
    public static ApiChat FromClient(AI.IChatClient client, string model)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return new(client, model);
    }

    private ApiChat(AI.IChatClient client, string model) => (_provider, Model) = (client, model);

    private AI.ChatOptions Options(ReasoningEffort? effort) => new()
    {
        ModelId = Model,
        Reasoning = effort == null ? null : new AI.ReasoningOptions
        {
            Effort = effort.Value switch
            {
                "none" => AI.ReasoningEffort.None,
                "low" => AI.ReasoningEffort.Low,
                "medium" => AI.ReasoningEffort.Medium,
                "high" => AI.ReasoningEffort.High,
                "xhigh" => AI.ReasoningEffort.ExtraHigh,
                _ => throw new ArgumentException("The provider adapter cannot represent this reasoning effort.", nameof(effort))
            }
        }
    };

    private static IEnumerable<AI.ChatMessage> Input(ChatMessage[] messages) =>
        messages.Select(m => new AI.ChatMessage(new AI.ChatRole(m.Role), m.Content));

    private static IEnumerable<string> Output(AI.ChatRole? role, IList<AI.AIContent> contents)
    {
        if (role != null && role != AI.ChatRole.Assistant) throw ApiChatText.Incomplete();
        foreach (var item in contents)
        {
            if (item is AI.UsageContent or AI.TextReasoningContent) continue;
            if (item is not AI.TextContent text) throw ApiChatText.Incomplete();
            if (text.Text.Length != 0) yield return text.Text;
        }
    }

    private async Task<string> ProviderReplyAsync(ChatMessage[] messages, ReasoningEffort? effort, CancellationToken ct)
    {
        var result = await _provider!.GetResponseAsync(Input(messages), Options(effort), ct).ConfigureAwait(false);
        if (result.FinishReason != null && result.FinishReason != AI.ChatFinishReason.Stop) throw ApiChatText.Incomplete();
        var text = new StringBuilder();
        foreach (var message in result.Messages)
            foreach (var part in Output(message.Role, message.Contents))
            {
                if (part.Length > MaxCharacters - text.Length) throw TooLarge();
                text.Append(part);
            }
        return text.ToString();
    }

    private async IAsyncEnumerable<string> ProviderStreamAsync(ChatMessage[] messages, ReasoningEffort? effort,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var updates = _provider!.GetStreamingResponseAsync(Input(messages), Options(effort), ct);
        await foreach (var update in updates.WithCancellation(ct).ConfigureAwait(false))
        {
            if (update.FinishReason != null && update.FinishReason != AI.ChatFinishReason.Stop) throw ApiChatText.Incomplete();
            foreach (var part in Output(update.Role, update.Contents)) yield return part;
            if (update.FinishReason == AI.ChatFinishReason.Stop) yield break;
        }
        throw new Protocol.SdkException("The provider stream ended without a Stop finish reason.", "response_interrupted");
    }
}
