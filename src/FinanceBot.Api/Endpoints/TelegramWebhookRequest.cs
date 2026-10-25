using System.Text.Json.Serialization;

namespace FinanceBot.Api.Endpoints;

public sealed class TelegramWebhookRequest
{
    [JsonPropertyName("update_id")]
    public long? UpdateId { get; init; }

    [JsonPropertyName("message")]
    public TelegramMessageRequest? Message { get; init; }
}

public sealed class TelegramMessageRequest
{
    [JsonPropertyName("chat")]
    public TelegramChatRequest? Chat { get; init; }

    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("date")]
    public long? Date { get; init; }

    [JsonPropertyName("caption")]
    public string? Caption { get; init; }

    [JsonPropertyName("photo")]
    public TelegramPhotoRequest[]? Photo { get; init; }

    [JsonPropertyName("document")]
    public TelegramDocumentRequest? Document { get; init; }
}

public sealed class TelegramDocumentRequest
{
    [JsonPropertyName("mime_type")]
    public string? MimeType { get; init; }

    [JsonPropertyName("file_name")]
    public string? FileName { get; init; }
}

public sealed class TelegramPhotoRequest
{
    [JsonPropertyName("file_id")]
    public string FileId { get; init; } = string.Empty;
    [JsonPropertyName("width")]
    public int Width { get; init; }
    [JsonPropertyName("height")]
    public int Height { get; init; }
    [JsonPropertyName("file_size")]
    public long? FileSize { get; init; }
}

public sealed class TelegramChatRequest
{
    [JsonPropertyName("id")]
    public long Id { get; init; }
}
