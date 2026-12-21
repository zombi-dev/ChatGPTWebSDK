using System.Text.Json;
using ChatGPTWebSdk.Capture;

namespace ChatGPTWebSdk.Tests;

public sealed class CapturePrivacyTests
{
    [Theory]
    [InlineData("messaging/rooms/private-id/messages", "messaging/rooms/{room_id}/messages")]
    [InlineData("tbo/private-id", "tbo/{dot_id}")]
    [InlineData("private-id/unknown", "{unmapped}")]
    [InlineData("f/conversation", "f/conversation")]
    public async Task ReportOnlyContainsKnownTemplates(string path, string expected)
    {
        var entry = new
        {
            request = new { url = "https://chatgpt.com/backend-api/" + path + "?auth=private-token", method = "private-method" },
            response = new { status = 200, content = new { mimeType = "private-type", text = "private-body", encoding = "base64" } }
        };
        using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { log = new { entries = new[] { entry } } }));
        var import = await HarCapture.ImportAsync(stream);
        var row = Assert.Single(import.Report.Entries);
        Assert.Equal("/backend-api/" + expected, row.Path);
        Assert.True(row.HasResponseBody);
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(import.Report));
    }
}
