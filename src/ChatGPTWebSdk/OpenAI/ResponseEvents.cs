using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.OpenAI;

public enum ResponseEventKind
{
    Unknown, Created, Text, FunctionArguments, FunctionCall, McpDiscovery, McpProgress, McpApproval,
    McpResult, File, Completed, Failed, Incomplete, Cancelled
}

/// <summary>Only completed output items expose actionable calls. Argument fragments are never executable.</summary>
public sealed record ResponseEvent(ResponseEventKind Kind, string Type, long? Sequence, string? ResponseId,
    string? ItemId, string? Delta, string? Server, string? Tool, string? Arguments, string? CallId, JsonObject? Item)
{
    public bool IsTerminal => Kind is ResponseEventKind.Completed or ResponseEventKind.Failed or ResponseEventKind.Incomplete or ResponseEventKind.Cancelled;
    public override string ToString() => $"ResponseEvent ({Kind})";

    public static ResponseEvent Parse(string json)
    {
        var data = JsonFields.Parse(json);
        var type = data.Required("type");
        var item = data["item"] as JsonObject;
        var kind = type switch
        {
            "response.created" => ResponseEventKind.Created,
            "response.output_text.delta" => ResponseEventKind.Text,
            "response.function_call_arguments.delta" or "response.mcp_call_arguments.delta" => ResponseEventKind.FunctionArguments,
            "response.mcp_list_tools.in_progress" or "response.mcp_list_tools.completed" or "response.mcp_list_tools.failed" => ResponseEventKind.McpDiscovery,
            "response.mcp_call.in_progress" or "response.mcp_call.completed" or "response.mcp_call.failed" => ResponseEventKind.McpProgress,
            "response.output_item.done" => item.Text("type") switch
            {
                "mcp_approval_request" => ResponseEventKind.McpApproval, "mcp_call" => ResponseEventKind.McpResult,
                "function_call" => ResponseEventKind.FunctionCall, "mcp_list_tools" => ResponseEventKind.McpDiscovery,
                "image_generation_call" or "file_search_call" => ResponseEventKind.File, _ => ResponseEventKind.Unknown
            },
            "response.output_text.annotation.added" when data["annotation"].Text("type") is "file_path" or "container_file_citation" or "file_citation" => ResponseEventKind.File,
            "response.completed" => ResponseEventKind.Completed,
            "error" or "response.failed" => ResponseEventKind.Failed,
            "response.incomplete" => ResponseEventKind.Incomplete,
            "response.cancelled" or "response.canceled" => ResponseEventKind.Cancelled,
            _ => ResponseEventKind.Unknown
        };
        if (kind == ResponseEventKind.Completed && (data["response"].Text("id") is not { Length: > 0 } ||
            data["response"].Text("status") is string status && status != "completed")) throw JsonFields.Invalid();
        return new(kind, type, data.Number<long>("sequence_number"), data["response"].Text("id") ?? data.Text("response_id"),
            item.Text("id") ?? data.Text("item_id"), data.Text("delta"), item.Text("server_label"), item.Text("name"),
            item.Text("arguments"), item.Text("call_id"), item ?? data["annotation"] as JsonObject);
    }

    internal static async IAsyncEnumerable<ResponseEvent> Decode(IAsyncEnumerable<ServerSentEvent> source,
        string? responseId = null, long? after = null, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var frame in source.WithCancellation(ct).ConfigureAwait(false))
        {
            if (frame.Data == "[DONE]") break;
            if (string.IsNullOrWhiteSpace(frame.Data)) continue;
            var item = Parse(frame.Data);
            if (item.ResponseId != null && responseId != null && item.ResponseId != responseId)
                throw new SdkException("The response ID changed during streaming.", "response_mismatch");
            responseId ??= item.ResponseId;
            if (item.Sequence is long sequence)
            {
                if (sequence <= after) continue;
                after = sequence;
            }
            yield return item with { ResponseId = responseId };
            if (item.IsTerminal) yield break;
        }
        throw new SdkException("Response ended without a terminal event. Resume a stored background response or verify its state.", "response_interrupted");
    }
}
