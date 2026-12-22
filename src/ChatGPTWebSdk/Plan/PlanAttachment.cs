using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ChatGPTWebSdk.Plan;

/// <summary>Inline bytes for one plan request. Pass a leaf filename and keep the bytes unchanged until streaming starts.</summary>
public sealed class PlanAttachment
{
    public string FileName { get; }
    [JsonIgnore] public ReadOnlyMemory<byte> Bytes { get; }
    private readonly string _mime;
    internal const int MaxBytes = 8 * 1024 * 1024;

    public PlanAttachment(string fileName, ReadOnlyMemory<byte> bytes)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255 ||
            fileName.IndexOfAny(['/', '\\', ':']) >= 0 || fileName.Any(char.IsControl))
            throw new ArgumentException("Use a short filename without a path.", nameof(fileName));
        if (bytes.Length is 0 or > MaxBytes)
            throw new ArgumentException("Provide 1 byte to 8 MiB of attachment data.", nameof(bytes));
        _mime = Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            _ => throw new ArgumentException("Use PNG, JPEG, WebP, PDF or plain text.", nameof(fileName))
        };
        FileName = fileName;
        Bytes = bytes;
    }

    internal JsonObject ToPart()
    {
        var uri = $"data:{_mime};base64,{Convert.ToBase64String(Bytes.Span)}";
        return _mime.StartsWith("image/", StringComparison.Ordinal)
            ? new() { ["type"] = "input_image", ["image_url"] = uri }
            : new() { ["type"] = "input_file", ["filename"] = FileName, ["file_data"] = uri };
    }

    public override string ToString() => "PlanAttachment";
}
