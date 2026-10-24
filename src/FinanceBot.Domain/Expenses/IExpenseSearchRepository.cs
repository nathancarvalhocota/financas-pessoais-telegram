namespace FinanceBot.Domain.Expenses;

public enum ExpenseSearchOrder { DateAscending, DateDescending, AmountAscending, AmountDescending }

// Amount is the raw finite ordering key. Null places non-finite legacy amounts last.
public sealed record ExpenseSearchCursor(int Id, DateTime? DateUtc = null, double? Amount = null);

public sealed record ExpenseSearchQuery(
    ExpenseSummaryFilter Filter, ExpenseSearchOrder Order, int PageSize, ExpenseSearchCursor? After = null);

public sealed record ExpenseSearchPage(IReadOnlyList<Expense> Items, bool HasMore, long MatchingCount);

public interface IExpenseSearchRepository
{
    Task<ExpenseSearchPage> SearchAsync(ExpenseSearchQuery query, CancellationToken cancellationToken);
}
