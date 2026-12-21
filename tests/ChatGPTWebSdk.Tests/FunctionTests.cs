using System.Text.Json.Nodes;
using ChatGPTWebSdk.OpenAI;

namespace ChatGPTWebSdk.Tests;

public sealed class FunctionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParallelOutputsDoNotResendTheOriginalPrompt(bool conversation)
    {
        var requests = new List<JsonNode>();
        using var http = new HttpClient(new RecordingHandler(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            requests.Add(JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!);
            return FakeWebHandler.Json(new JsonObject { ["id"] = "resp_a" });
        }));
        using var api = new ApiSession("test", http);
        var turn = new ApiTurn("model", "sensitive") { Functions = [new("read", new JsonObject
        {
            ["type"] = "object", ["properties"] = new JsonObject(), ["additionalProperties"] = false, ["required"] = new JsonArray()
        })], Tools = [new("host", new Uri("https://example.org/mcp"))] };
        FunctionOutput[] outputs = [new("call_1", "private"), new("call_2", "ok")];
        if (conversation)
        {
            var chat = api.Chat("conv_a");
            await chat.SendAsync(turn);
            await chat.SubmitToolOutputsAsync(turn, outputs);
        }
        else
        {
            await api.SendAsync(turn);
            await api.SubmitToolOutputsAsync(turn, "resp_a", outputs);
        }
        Assert.Equal(2, requests.Count);
        Assert.Equal("function", requests[0]["tools"]![1]!["type"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(requests[0]["tools"], requests[1]["tools"]));
        Assert.Equal(conversation ? "conv_a" : "resp_a", requests[1][conversation ? "conversation" : "previous_response_id"]!.GetValue<string>());
        Assert.DoesNotContain("sensitive", requests[1].ToJsonString());
        Assert.Equal(2, requests[1]["input"]!.AsArray().Count);
        Assert.Equal("function_call_output", requests[1]["input"]![1]!["type"]!.GetValue<string>());
        Assert.Equal("call_2", requests[1]["input"]![1]!["call_id"]!.GetValue<string>());
        Assert.DoesNotContain("private", outputs[0].ToString());
    }

    [Fact]
    public async Task CancelOnlyTargetsAnExplicitResponseId()
    {
        int attempts = 0;
        using var http = new HttpClient(new RecordingHandler((request, _) =>
        {
            attempts++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/responses/resp_a/cancel", request.RequestUri!.AbsolutePath);
            return Task.FromResult(FakeWebHandler.Json(new JsonObject { ["status"] = "cancelled" }));
        }));
        using var api = new ApiSession("test", http);
        await Assert.ThrowsAsync<ArgumentException>(() => api.CancelAsync("../other"));
        Assert.Equal("cancelled", (await api.CancelAsync("resp_a"))["status"]!.GetValue<string>());
        Assert.Equal(1, attempts);
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("../handler")]
    [InlineData("")]
    public void RejectInvalidDeclarationsAndDuplicateOutputs(string name)
    {
        var request = new ResponseRequest { Input = new JsonArray(), Functions = [new(name, new JsonObject { ["type"] = "object" })] };
        Assert.Throws<ArgumentException>(() => request.ToJson());
        Assert.Throws<ArgumentException>(() => FunctionOutput.Input([new("call", "a"), new("call", "b")]));
    }
}
