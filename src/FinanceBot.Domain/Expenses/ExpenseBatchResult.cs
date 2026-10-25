namespace FinanceBot.Domain.Expenses;

/// <summary>Only Confirmed proves that the entire batch was committed.</summary>
public abstract record ExpenseBatchResult
{
    public sealed record Confirmed(IReadOnlyList<Expense> Expenses) : ExpenseBatchResult;
    public sealed record NotSaved : ExpenseBatchResult;
    public sealed record Unknown : ExpenseBatchResult;
}
