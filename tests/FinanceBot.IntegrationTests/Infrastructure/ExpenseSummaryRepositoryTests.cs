using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using FinanceBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceBot.IntegrationTests.Infrastructure;

public sealed class ExpenseSummaryRepositoryTests
{
    [Fact]
    public async Task Summary_CoversWholeHistoryAndAllFiltersWithInclusiveReferenceAndExclusiveBoundary()
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new FinanceBotDbContext(options);
        DateTime end = new(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc);
        for (int index = 0; index < 1200; index++) context.Expenses.Add(Create(0.1, "Mercado", Category.Mercado, end.AddYears(-10)));
        context.Expenses.Add(Create(5.5, "Mercado", Category.Mercado, end));
        context.Expenses.Add(Create(10, "Outra", Category.Uber, end));
        context.Expenses.Add(Create(11, "Mercado", Category.Mercado, end.AddTicks(1)));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var repository = new ExpenseSummaryRepository(context);
        var filter = new ExpenseSummaryFilter(null, end, true, Category.Mercado, "Mercado", 0, 6);
        ExpenseSummary summary = await repository.SummarizeAsync(filter, CancellationToken.None);
        Assert.Equal(1201, summary.Count);
        Assert.Equal(125.5, summary.Total, 8);
        Assert.Equal(0, summary.InvalidCount);
        Assert.Empty(context.ChangeTracker.Entries());
        Assert.Equal(1200, (await repository.SummarizeAsync(filter with { IncludeEnd = false }, CancellationToken.None)).Count);
        Assert.Equal(new ExpenseSummary(0, 0, 0), await repository.SummarizeAsync(filter with { StartUtc = end.AddDays(1) }, CancellationToken.None));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-20)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.NaN)]
    public async Task Summary_LegacyInvalidAmountsRemainCountedAndNeverBecomeAbsence(double amount)
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new FinanceBotDbContext(options);
        Expense expense = Create(1, "legado", Category.Mercado, DateTime.UtcNow.AddDays(-1));
        context.Expenses.Add(expense);
        context.Entry(expense).Property(item => item.Amount).CurrentValue = amount;
        await context.SaveChangesAsync();
        ExpenseSummary summary = await new ExpenseSummaryRepository(context).SummarizeAsync(new ExpenseSummaryFilter(null, DateTime.UtcNow, true), CancellationToken.None);
        Assert.Equal(1, summary.Count);
        Assert.True(summary.InvalidCount > 0 || !double.IsFinite(summary.Total));
        Assert.Equal(amount, expense.Amount);
    }

    [Fact]
    public void ActualSummaryQuery_TranslatesToPostgreSqlSumCountAndInvalidDetectionWithoutConnecting()
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseNpgsql("Host=unused;Database=unused;Username=unused;Password=unused").Options;
        using var context = new FinanceBotDbContext(options);
        var filter = new ExpenseSummaryFilter(new DateTime(2001, 1, 1, 3, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc), true, Category.Mercado, "literal", 0.1, 30);
        string sql = ExpenseSummaryRepository.CreateQuery(context, filter).ToQueryString();
        Assert.Contains("sum(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("count(*)", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FILTER", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NaN", sql);
        Assert.Contains("Infinity", sql);
        Assert.Contains("<=", sql);
        Assert.Contains(">=", sql);
        Assert.DoesNotContain("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
        string exclusive = ExpenseSummaryRepository.CreateQuery(context, filter with { IncludeEnd = false }).ToQueryString();
        Assert.Contains(".data < ", exclusive);
    }

    private static Expense Create(double amount, string description, Category category, DateTime date) =>
        Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(amount, description, category, date)).Expense;
}
