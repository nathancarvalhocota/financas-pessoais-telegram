using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceBot.Infrastructure.Repositories;

public sealed class ExpenseSearchRepository(FinanceBotDbContext context) : IExpenseSearchRepository
{
    public async Task<ExpenseSearchPage> SearchAsync(ExpenseSearchQuery query, CancellationToken cancellationToken)
    {
        long count = await ExpenseSummaryRepository.Filter(context, query.Filter).LongCountAsync(cancellationToken);
        List<Expense> items = await CreateQuery(context, query).ToListAsync(cancellationToken);
        bool hasMore = items.Count > query.PageSize;
        if (hasMore) items.RemoveAt(items.Count - 1);
        return new ExpenseSearchPage(items, hasMore, count);
    }

    internal static IQueryable<Expense> CreateQuery(FinanceBotDbContext context, ExpenseSearchQuery query)
    {
        IQueryable<Expense> expenses = ExpenseSummaryRepository.Filter(context, query.Filter);
        bool byDate = query.Order is ExpenseSearchOrder.DateAscending or ExpenseSearchOrder.DateDescending;
        bool ascending = query.Order is ExpenseSearchOrder.DateAscending or ExpenseSearchOrder.AmountAscending;
        if (query.After is { } after)
        {
            if (byDate)
            {
                DateTime date = after.DateUtc!.Value;
                expenses = ascending
                    ? expenses.Where(expense => expense.DateUtc > date || expense.DateUtc == date && expense.Id > after.Id)
                    : expenses.Where(expense => expense.DateUtc < date || expense.DateUtc == date && expense.Id > after.Id);
            }
            else if (after.Amount is { } amount)
            {
                expenses = ascending
                    ? expenses.Where(expense => !(expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue)
                        || expense.Amount > amount || expense.Amount == amount && expense.Id > after.Id)
                    : expenses.Where(expense => !(expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue)
                        || expense.Amount < amount || expense.Amount == amount && expense.Id > after.Id);
            }
            else
            {
                expenses = expenses.Where(expense => !(expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue)
                    && expense.Id > after.Id);
            }
        }

        IOrderedQueryable<Expense> ordered;
        if (byDate)
            ordered = ascending ? expenses.OrderBy(expense => expense.DateUtc) : expenses.OrderByDescending(expense => expense.DateUtc);
        else
        {
            // Range checks have the same semantics for NaN on PostgreSQL and .NET.
            var groups = expenses.OrderBy(expense => expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue ? 0 : 1);
            ordered = ascending
                ? groups.ThenBy(expense => expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue ? expense.Amount : 0)
                : groups.ThenByDescending(expense => expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue ? expense.Amount : 0);
        }
        return ordered.ThenBy(expense => expense.Id).Take(query.PageSize + 1);
    }
}
