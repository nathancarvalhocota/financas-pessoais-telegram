using System.Text.Json;

namespace FinanceBot.Api.Ai;

public sealed record GeminiFunctionCall(string Name, JsonElement Arguments, string? Id);

public sealed record GeminiTurn(JsonElement Content, IReadOnlyList<GeminiFunctionCall> Calls, string? Text);

public interface IGeminiClient
{
    Task<GeminiTurn> GenerateAsync(string model, IReadOnlyList<JsonElement> contents, CancellationToken cancellationToken);
}
