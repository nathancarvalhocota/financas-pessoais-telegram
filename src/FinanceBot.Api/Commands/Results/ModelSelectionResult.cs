namespace FinanceBot.Api.Commands.Results;

public abstract record ModelSelectionResult
{
    public sealed record Queried(string Model) : ModelSelectionResult;
    public sealed record Updated(string Model) : ModelSelectionResult;
    public sealed record InvalidInput : ModelSelectionResult;
}
