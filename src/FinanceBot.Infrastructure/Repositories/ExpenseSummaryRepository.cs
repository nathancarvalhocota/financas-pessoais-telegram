using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceBot.Infrastructure.Repositories;

public sealed class ExpenseSummaryRepository(FinanceBotDbContext context) : IExpenseSummaryRepository
{
    public async Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken)
    {
        return await CreateQuery(context, filter).SingleOrDefaultAsync(cancellationToken)
            ?? new ExpenseSummary(0, 0, 0);
    }

    internal static IQueryable<ExpenseSummary> CreateQuery(FinanceBotDbContext context, ExpenseSummaryFilter filter)
    {
        IQueryable<Expense> expenses = context.Expenses.AsNoTracking();
        if (filter.StartUtc is { } start) expenses = expenses.Where(expense => expense.DateUtc >= start);
        expenses = filter.IncludeEnd
            ? expenses.Where(expense => expense.DateUtc <= filter.EndUtc)
            : expenses.Where(expense => expense.DateUtc < filter.EndUtc);
        if (filter.Category is { } category) expenses = expenses.Where(expense => expense.Category == category);
        if (filter.Description is { } description) expenses = expenses.Where(expense => expense.Description.Contains(description));
        if (filter.MinimumAmount is { } minimum) expenses = expenses.Where(expense => expense.Amount >= minimum);
        if (filter.MaximumAmount is { } maximum) expenses = expenses.Where(expense => expense.Amount <= maximum);

        Category[] validCategories = Enum.GetValues<Category>();
        return expenses.GroupBy(expense => 1).Select(group => new ExpenseSummary(
            group.LongCount(),
            group.Sum(expense => expense.Amount),
            group.LongCount(expense => expense.Amount <= 0 || expense.Amount == double.NaN
                || expense.Amount == double.PositiveInfinity || expense.Amount == double.NegativeInfinity
                || !validCategories.Contains(expense.Category) || string.IsNullOrWhiteSpace(expense.Description))));
    }
}
