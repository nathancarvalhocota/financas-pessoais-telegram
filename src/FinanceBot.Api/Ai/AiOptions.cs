namespace FinanceBot.Api.Ai;

public sealed class AiOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public int TimeoutSeconds { get; set; } = 60;
    public int QueueCapacity { get; set; } = 64;
    public int DeduplicationCapacity { get; set; } = 4096;
    public int DeduplicationMinutes { get; set; } = 10;
}
