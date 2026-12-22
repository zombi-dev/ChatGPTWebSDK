using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.OpenAI;

internal static class ApiChatText
{
    internal static SdkException Incomplete() => new(
        "No complete text reply was returned. Check the model and its output limit. Use the low-level client for tools.",
        "api_incomplete");

    private static JsonObject Result(JsonNode? node)
    {
        if (node is not JsonObject data) throw JsonFields.Invalid();
        if (data["error"] != null || data.Text("type") == "error")
            throw new SdkException("The provider reported an API error.", "api_error");
        return data;
    }

    internal static string Response(JsonNode? node)
    {
        var data = Result(node);
        if (data.Text("status") != "completed") throw Incomplete();
        var text = new StringBuilder();
        foreach (var item in data.Rows("output"))
        {
            if (item.Text("type") == "reasoning") continue;
            if (item.Text("type") != "message" || item.Text("role") != "assistant" ||
                item.Text("status") is not (null or "completed")) throw Incomplete();
            foreach (var part in item.Rows("content"))
            {
                if (part.Text("type") != "output_text") throw Incomplete();
                text.Append(part.Required("text"));
            }
        }
        return text.ToString();
    }

    internal static async IAsyncEnumerable<string> ResponseStream(IAsyncEnumerable<ServerSentEvent> frames,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var item in ResponseEvent.Decode(frames, ct: ct).ConfigureAwait(false))
        {
            if (item.Kind == ResponseEventKind.Completed) yield break;
            if (item.IsTerminal || item.Kind is ResponseEventKind.FunctionCall or ResponseEventKind.FunctionArguments
                or ResponseEventKind.McpApproval || item.Type.StartsWith("response.refusal.", StringComparison.Ordinal))
                throw Incomplete();
            if (item.Kind == ResponseEventKind.Text && item.Delta is { Length: > 0 }) yield return item.Delta;
        }
    }

    private static JsonObject Choice(JsonArray choices)
    {
        if (choices.Count != 1 || choices[0] is not JsonObject choice ||
            choice["index"] != null && choice.Number<int>("index") != 0) throw JsonFields.Invalid();
        if (choice["finish_reason"] != null && choice.Text("finish_reason") != "stop") throw Incomplete();
        return choice;
    }

    private static string? Content(JsonNode? part)
    {
        if (part is not JsonObject obj || obj.Text("role") is not (null or "assistant")) throw JsonFields.Invalid();
        if (obj["function_call"] != null || obj["tool_calls"] != null || obj["refusal"] != null) throw Incomplete();
        return obj["content"] == null ? null : obj.Text("content") ?? throw JsonFields.Invalid();
    }

    internal static string Completion(JsonNode? node)
    {
        var choice = Choice(Result(node).Rows("choices"));
        if (choice.Text("finish_reason") != "stop") throw Incomplete();
        return Content(choice["message"]) ?? throw Incomplete();
    }

    internal static async IAsyncEnumerable<string> CompletionStream(IAsyncEnumerable<ServerSentEvent> frames,
        [EnumeratorCancellation] CancellationToken ct)
    {
        string? id = null;
        await foreach (var frame in frames.WithCancellation(ct).ConfigureAwait(false))
        {
            if (frame.Event == "error") throw Incomplete();
            if (string.IsNullOrWhiteSpace(frame.Data)) continue;
            if (frame.Data.Trim() == "[DONE]") yield break;
            var data = Result(JsonFields.Parse(frame.Data));
            if (data.Text("id") is { Length: > 0 } next && (id ??= next) != next)
                throw new SdkException("The completion ID changed during streaming.", "response_mismatch");
            var choices = data.Rows("choices");
            if (choices.Count == 0) continue; // Usage or prompt filter metadata.
            var choice = Choice(choices);
            var stop = choice.Text("finish_reason") == "stop";
            if (choice["delta"] != null || !stop)
            {
                if (Content(choice["delta"]) is { Length: > 0 } text) yield return text;
            }
            if (stop) yield break;
        }
        throw new SdkException("The completion stream ended without a terminal marker.", "response_interrupted");
    }
}
