using FinanceBot.Domain.Categories;

namespace FinanceBot.Domain.Expenses;

public sealed record ExpenseSummaryFilter(
    DateTime? StartUtc,
    DateTime EndUtc,
    bool IncludeEnd,
    Category? Category = null,
    string? Description = null,
    double? MinimumAmount = null,
    double? MaximumAmount = null);

public sealed record ExpenseSummary(long Count, double Total, long InvalidCount);

public interface IExpenseSummaryRepository
{
    Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken);
}
