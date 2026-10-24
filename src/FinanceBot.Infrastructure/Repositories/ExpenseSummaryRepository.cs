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
        Category[] validCategories = Enum.GetValues<Category>();
        return Filter(context, filter).GroupBy(expense => 1).Select(group => new ExpenseSummary(
            group.LongCount(),
            group.Sum(expense => expense.Amount),
            group.LongCount(expense => expense.Amount <= 0 || expense.Amount == double.NaN
                || expense.Amount == double.PositiveInfinity || expense.Amount == double.NegativeInfinity
                || !validCategories.Contains(expense.Category) || string.IsNullOrWhiteSpace(expense.Description)),
            group.Min(expense => (DateTime?)expense.DateUtc),
            group.Select(expense => TimeZoneInfo.ConvertTimeBySystemTimeZoneId(expense.DateUtc, "America/Sao_Paulo").Date).Distinct().LongCount()));
    }

    public async Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(
        ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken) =>
        await CreateGroupQuery(context, filter, grouping).ToListAsync(cancellationToken);

    internal static IQueryable<ExpenseSummaryGroup> CreateGroupQuery(
        FinanceBotDbContext context, ExpenseSummaryFilter filter, ExpenseGrouping grouping)
    {
        Category[] validCategories = Enum.GetValues<Category>();
        IQueryable<Expense> expenses = Filter(context, filter);
        if (grouping == ExpenseGrouping.Category)
            return expenses.GroupBy(expense => expense.Category).Select(group => new ExpenseSummaryGroup(
                group.Key, null, group.LongCount(), group.Sum(expense => expense.Amount),
                group.LongCount(expense => expense.Amount <= 0 || expense.Amount == double.NaN
                    || expense.Amount == double.PositiveInfinity || expense.Amount == double.NegativeInfinity
                    || !validCategories.Contains(expense.Category) || string.IsNullOrWhiteSpace(expense.Description))));

        var localExpenses = expenses.Select(expense => new
        {
            Expense = expense,
            LocalDate = TimeZoneInfo.ConvertTimeBySystemTimeZoneId(expense.DateUtc, "America/Sao_Paulo").Date
        });
        var buckets = grouping switch
        {
            ExpenseGrouping.Day => localExpenses.Select(item => new { item.Expense, Start = item.LocalDate }),
            ExpenseGrouping.Week => localExpenses.Select(item => new
            {
                item.Expense, Start = item.LocalDate.AddDays(-(((int)item.LocalDate.DayOfWeek + 6) % 7))
            }),
            ExpenseGrouping.Month => localExpenses.Select(item => new { item.Expense, Start = item.LocalDate.AddDays(1 - item.LocalDate.Day) }),
            _ => throw new ArgumentOutOfRangeException(nameof(grouping))
        };
        return buckets.GroupBy(item => item.Start).Select(group => new ExpenseSummaryGroup(
            null, group.Key, group.LongCount(), group.Sum(item => item.Expense.Amount),
            group.LongCount(item => item.Expense.Amount <= 0 || item.Expense.Amount == double.NaN
                || item.Expense.Amount == double.PositiveInfinity || item.Expense.Amount == double.NegativeInfinity
                || !validCategories.Contains(item.Expense.Category) || string.IsNullOrWhiteSpace(item.Expense.Description))));
    }

    internal static IQueryable<Expense> Filter(FinanceBotDbContext context, ExpenseSummaryFilter filter)
    {
        IQueryable<Expense> expenses = context.Expenses.AsNoTracking();
        if (filter.StartUtc is { } start) expenses = expenses.Where(expense => expense.DateUtc >= start);
        expenses = filter.IncludeEnd
            ? expenses.Where(expense => expense.DateUtc <= filter.EndUtc)
            : expenses.Where(expense => expense.DateUtc < filter.EndUtc);
        if (filter.Category is { } category) expenses = expenses.Where(expense => expense.Category == category);
        if (filter.Description is { } description) expenses = expenses.Where(expense => expense.Description.Contains(description));
        // Non-finite values cannot belong to a finite amount range; PostgreSQL orders NaN above finite numbers.
        if (filter.MinimumAmount is not null || filter.MaximumAmount is not null)
            expenses = expenses.Where(expense => expense.Amount >= double.MinValue && expense.Amount <= double.MaxValue);
        if (filter.MinimumAmount is { } minimum) expenses = expenses.Where(expense => expense.Amount >= minimum);
        if (filter.MaximumAmount is { } maximum) expenses = expenses.Where(expense => expense.Amount <= maximum);

        return expenses;
    }
}
