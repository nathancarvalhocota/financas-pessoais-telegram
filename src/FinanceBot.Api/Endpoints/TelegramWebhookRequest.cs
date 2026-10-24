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
}

public sealed class TelegramChatRequest
{
    [JsonPropertyName("id")]
    public long Id { get; init; }
}
