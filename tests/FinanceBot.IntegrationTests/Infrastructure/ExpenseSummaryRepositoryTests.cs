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
        Assert.Equal(end.AddYears(-10), summary.FirstDateUtc);
        Assert.Equal(2, summary.ActiveDays);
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
        Assert.Contains("min(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DISTINCT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AT TIME ZONE 'America/Sao_Paulo'", sql, StringComparison.OrdinalIgnoreCase);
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

    [Theory]
    [InlineData(ExpenseGrouping.Category)]
    [InlineData(ExpenseGrouping.Day)]
    [InlineData(ExpenseGrouping.Week)]
    [InlineData(ExpenseGrouping.Month)]
    public void ActualGroupedQueries_TranslateToServerAggregatesWithoutConnecting(ExpenseGrouping grouping)
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseNpgsql("Host=unused;Database=unused;Username=unused;Password=unused").Options;
        using var context = new FinanceBotDbContext(options);
        var filter = new ExpenseSummaryFilter(new DateTime(2018, 1, 1, 2, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc), true, Category.Mercado, "literal", 0.1, 30);
        string sql = ExpenseSummaryRepository.CreateGroupQuery(context, filter, grouping).ToQueryString();
        Assert.Contains("GROUP BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sum(", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("count(*)", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("FILTER", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(".data <=", sql);
        Assert.Contains(".data >=", sql);
        Assert.Contains(".descricao LIKE", sql);
        Assert.Contains(".categoria =", sql);
        Assert.DoesNotContain("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("OFFSET", sql, StringComparison.OrdinalIgnoreCase);
        if (grouping != ExpenseGrouping.Category) Assert.Contains("AT TIME ZONE 'America/Sao_Paulo'", sql, StringComparison.OrdinalIgnoreCase);
        if (grouping == ExpenseGrouping.Week) Assert.Contains("dow", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(ExpenseGrouping.Day, 3)]
    [InlineData(ExpenseGrouping.Week, 2)]
    [InlineData(ExpenseGrouping.Month, 2)]
    [InlineData(ExpenseGrouping.Category, 1)]
    public async Task Groups_CoverAllFilteredRecordsInBusinessTimeWithHistoricalOffsets(ExpenseGrouping grouping, int expectedGroups)
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new FinanceBotDbContext(options);
        // Summer offset -02: 01:59 UTC is still Jan 31; a fixed -03 would misplace 02:00.
        DateTime january = new(2018, 2, 1, 1, 59, 0, DateTimeKind.Utc);
        DateTime february = january.AddMinutes(1);
        DateTime monday = new(2018, 2, 5, 2, 0, 0, DateTimeKind.Utc);
        for (int index = 0; index < 1200; index++) context.Expenses.Add(Create(0.1, "matching", Category.Mercado, january));
        context.Expenses.Add(Create(10, "matching", Category.Mercado, february));
        context.Expenses.Add(Create(20, "matching", Category.Mercado, monday));
        context.Expenses.Add(Create(100, "other", Category.Mercado, monday));
        context.Expenses.Add(Create(100, "matching", Category.Uber, monday));
        context.Expenses.Add(Create(100, "matching", Category.Mercado, monday.AddTicks(1)));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var repository = new ExpenseSummaryRepository(context);
        var filter = new ExpenseSummaryFilter(null, monday, true, Category.Mercado, "matching", 0.1, 100);
        var groups = await repository.GroupAsync(filter, grouping, CancellationToken.None);
        Assert.Equal(expectedGroups, groups.Count);
        Assert.Equal(1202, groups.Sum(group => group.Count));
        Assert.Equal(150, groups.Sum(group => group.Total), 8);
        Assert.All(groups, group => Assert.Equal(0, group.InvalidCount));
        ExpenseSummary overall = await repository.SummarizeAsync(filter, CancellationToken.None);
        Assert.Equal(3, overall.ActiveDays);
        Assert.Equal(january, overall.FirstDateUtc);
        Assert.Empty(context.ChangeTracker.Entries());
        if (grouping == ExpenseGrouping.Day)
            Assert.Equal(new[] { new DateTime(2018, 1, 31), new DateTime(2018, 2, 1), new DateTime(2018, 2, 5) }, groups.Select(group => group.LocalStart!.Value).Order());
        if (grouping == ExpenseGrouping.Week)
            Assert.Equal(new[] { new DateTime(2018, 1, 29), new DateTime(2018, 2, 5) }, groups.Select(group => group.LocalStart!.Value).Order());
        if (grouping == ExpenseGrouping.Month)
            Assert.Equal(new[] { new DateTime(2018, 1, 1), new DateTime(2018, 2, 1) }, groups.Select(group => group.LocalStart!.Value).Order());
    }

    [Fact]
    public async Task ActiveDays_UseDistinctBusinessDatesAcrossTwentyFiveHourDayAndInvalidGroupsStayVisible()
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new FinanceBotDbContext(options);
        foreach (DateTime instant in new[] { new DateTime(2019, 2, 17, 1, 30, 0, DateTimeKind.Utc), new DateTime(2019, 2, 17, 2, 30, 0, DateTimeKind.Utc) })
            context.Expenses.Add(Create(10, "legado", Category.Mercado, instant));
        Expense legacy = Create(1, "legado", Category.Mercado, new DateTime(2019, 2, 17, 3, 0, 0, DateTimeKind.Utc));
        context.Expenses.Add(legacy);
        context.Entry(legacy).Property(item => item.Category).CurrentValue = (Category)999;
        context.Entry(legacy).Property(item => item.Description).CurrentValue = " ";
        await context.SaveChangesAsync();
        var repository = new ExpenseSummaryRepository(context);
        var filter = new ExpenseSummaryFilter(null, new DateTime(2019, 2, 18, 3, 0, 0, DateTimeKind.Utc), false);
        var summary = await repository.SummarizeAsync(filter, CancellationToken.None);
        Assert.Equal(2, summary.ActiveDays);
        Assert.Equal(1, summary.InvalidCount);
        var groups = await repository.GroupAsync(filter, ExpenseGrouping.Category, CancellationToken.None);
        Assert.Equal(2, groups.Count);
        Assert.Equal(1, Assert.Single(groups, group => group.Category == (Category)999).InvalidCount);
        var days = await repository.GroupAsync(filter, ExpenseGrouping.Day, CancellationToken.None);
        Assert.Equal(2, Assert.Single(days, group => group.LocalStart == new DateTime(2019, 2, 16)).Count);
    }

    private static Expense Create(double amount, string description, Category category, DateTime date) =>
        Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(amount, description, category, date)).Expense;
}
