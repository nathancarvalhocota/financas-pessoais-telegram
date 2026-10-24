namespace FinanceBot.Domain.Models;

public static class ModelCatalog
{
    public const string DefaultModel = "gemini-3.8-flash";

    public static IReadOnlyList<string> Models { get; } = Array.AsReadOnly(new[]
    {
        DefaultModel,
        "gemini-3.6-flash",
        "gemini-3.5-flash-lite",
        "gemini-3.1-flash-lite"
    });

    public static bool Contains(string model) => Models.Contains(model, StringComparer.Ordinal);
}
