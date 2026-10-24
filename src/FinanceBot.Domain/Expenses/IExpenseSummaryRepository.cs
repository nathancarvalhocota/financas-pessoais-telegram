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

public sealed record ExpenseSummary(
    long Count, double Total, long InvalidCount, DateTime? FirstDateUtc = null, long ActiveDays = 0);

public enum ExpenseGrouping { Category, Day, Week, Month }

public sealed record ExpenseSummaryGroup(Category? Category, DateTime? LocalStart, long Count, double Total, long InvalidCount);

public interface IExpenseSummaryRepository
{
    Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken);
    Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken);
}
