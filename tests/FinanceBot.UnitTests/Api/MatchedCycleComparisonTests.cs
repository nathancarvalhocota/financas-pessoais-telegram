using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Expenses;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed partial class FinancialComparisonTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"current_period\":{\"kind\":\"current_cycle\"},\"previous_period\":{\"kind\":\"previous_cycle\"}}")]
    [InlineData("{\"current_period\":{\"kind\":\"billing_cycle\",\"offset\":0},\"previous_period\":{\"kind\":\"billing_cycle\",\"offset\":-1}}")]
    public async Task NamedCycleComparison_AlignsImplicitAndExplicitAliases(string args)
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        JsonElement result = await Compare(repository, args);
        Assert.Equal("matched_cycle_days", result.GetProperty("mode").GetString());
        Assert.Equal(Reference.UtcDateTime, repository.Filters[0].EndUtc);
        Assert.Equal(new DateTime(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc), repository.Filters[1].EndUtc);
        Assert.All(repository.Filters, filter => Assert.True(filter.IncludeEnd));
        Assert.Equal(10, result.GetProperty("alignment").GetProperty("compared_cycle_day").GetInt32());
    }

    [Theory]
    [InlineData("2026-11-03T12:00:00Z", "2026-10-04T12:00:00Z", 20)]
    [InlineData("2026-10-15T03:00:00Z", "2026-09-15T03:00:00Z", 1)]
    [InlineData("2026-10-15T02:59:59Z", "2026-09-14T02:59:59Z", 30)]
    [InlineData("2026-01-02T12:00:00Z", "2025-12-03T12:00:00Z", 19)]
    [InlineData("2026-10-24T12:34:56.1234567Z", "2026-09-24T12:34:56.1234567Z", 10)]
    public async Task MatchedCycleDay_UsesOrdinalFromFifteenthAndPreservesLocalClock(string reference, string previousEnd, int day)
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call(ExpenseComparisonTool.Name, "{}"),
            DateTimeOffset.Parse(reference), CancellationToken.None);
        Assert.Equal(DateTimeOffset.Parse(reference).UtcDateTime, repository.Filters[0].EndUtc);
        Assert.Equal(DateTimeOffset.Parse(previousEnd).UtcDateTime, repository.Filters[1].EndUtc);
        Assert.Equal(day, result.GetProperty("alignment").GetProperty("message_cycle_day").GetInt32());
        Assert.Equal(day, result.GetProperty("current").GetProperty("period").GetProperty("observed_calendar_days").GetInt64());
        Assert.Equal(day, result.GetProperty("previous").GetProperty("period").GetProperty("observed_calendar_days").GetInt64());
    }

    [Theory]
    [InlineData("2026-04-14T12:00:00Z", "2026-04-11T12:00:00Z", "2026-03-14T12:00:00Z", 28)]
    [InlineData("2024-04-14T12:00:00Z", "2024-04-12T12:00:00Z", "2024-03-14T12:00:00Z", 29)]
    public async Task ShorterPreviousCycle_LimitsBothWindowsToCommonDaysAndReportsIt(string reference, string currentEnd, string previousEnd, int days)
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call(ExpenseComparisonTool.Name, "{\"normalized_metric\":\"daily\"}"),
            DateTimeOffset.Parse(reference), CancellationToken.None);
        Assert.Equal(DateTimeOffset.Parse(currentEnd).UtcDateTime, repository.Filters[0].EndUtc);
        Assert.Equal(DateTimeOffset.Parse(previousEnd).UtcDateTime, repository.Filters[1].EndUtc);
        Assert.True(result.GetProperty("alignment").GetProperty("limited_by_shorter_cycle").GetBoolean());
        Assert.Equal(days, result.GetProperty("normalized").GetProperty("current").GetProperty("denominator").GetInt64());
        Assert.Equal(days, result.GetProperty("normalized").GetProperty("previous").GetProperty("denominator").GetInt64());
    }

    [Theory]
    [InlineData("2018-11-04T12:00:00Z", "2018-10-05T13:00:00Z", false)]
    [InlineData("2018-12-05T02:30:00Z", "2018-11-04T03:00:00Z", true)]
    [InlineData("2019-03-17T02:30:00Z", "2019-02-17T01:30:00Z", false)]
    public async Task Alignment_UsesHistoricalOffsetsAndResolvesSkippedOrRepeatedLocalTimes(string reference, string previousEnd, bool adjusted)
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call(ExpenseComparisonTool.Name, "{}"),
            DateTimeOffset.Parse(reference), CancellationToken.None);
        Assert.Equal(DateTimeOffset.Parse(reference).UtcDateTime, repository.Filters[0].EndUtc);
        Assert.Equal(DateTimeOffset.Parse(previousEnd).UtcDateTime, repository.Filters[1].EndUtc);
        Assert.Equal(adjusted, result.GetProperty("alignment").GetProperty("local_time_adjusted").GetBoolean());
    }

    [Fact]
    public async Task FullPeriods_ExplicitlyKeepsTheCompletePreviousCycle()
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        JsonElement result = await Compare(repository, "{\"comparison_mode\":\"full_periods\"}");
        Assert.Equal("full_periods", result.GetProperty("mode").GetString());
        Assert.Equal(new DateTime(2026, 10, 15, 3, 0, 0, DateTimeKind.Utc), repository.Filters[1].EndUtc);
        Assert.False(repository.Filters[1].IncludeEnd);
        Assert.Equal(30, result.GetProperty("previous").GetProperty("period").GetProperty("observed_calendar_days").GetInt64());
    }

    [Fact]
    public async Task ExplicitDateRanges_KeepRequestedCoverageEvenWhenTheyMatchBillingCycles()
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        JsonElement result = await Compare(repository, """
            {"current_period":{"kind":"date_range","start":"2026-10-15","end":"2026-11-14"},
             "previous_period":{"kind":"date_range","start":"2026-09-15","end":"2026-10-14"}}
            """);
        Assert.Equal("explicit_periods", result.GetProperty("mode").GetString());
        Assert.Equal(new DateTime(2026, 10, 15, 3, 0, 0, DateTimeKind.Utc), repository.Filters[1].EndUtc);
        Assert.False(repository.Filters[1].IncludeEnd);
    }

    [Fact]
    public async Task ReversedCycleComparison_AlignsWindowsAndPreservesRequestedDifferenceDirection()
    {
        var repository = new SummaryRepository(new(1, 100, 0), new(1, 150, 0));
        JsonElement result = await Compare(repository, """
            {"current_period":{"kind":"previous_cycle"},"previous_period":{"kind":"current_cycle"}}
            """);
        Assert.Equal(new DateTime(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc), repository.Filters[0].EndUtc);
        Assert.Equal(Reference.UtcDateTime, repository.Filters[1].EndUtc);
        Assert.Equal(-50, result.GetProperty("change").GetProperty("difference").GetDouble());
    }

    [Theory]
    [InlineData("{\"comparison_mode\":\"unknown\"}")]
    [InlineData("{\"comparison_mode\":null}")]
    [InlineData("{\"comparison_mode\":\"matched_cycle_days\",\"current_period\":{\"kind\":\"last_week\"},\"previous_period\":{\"kind\":\"previous_cycle\"}}")]
    public async Task InvalidComparisonModes_DoNotReadFinancialData(string args)
    {
        var repository = new SummaryRepository(new(0, 0, 0), new(0, 0, 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => Compare(repository, args));
        Assert.Empty(repository.Filters);
        Assert.Empty(repository.GroupFilters);
    }

    [Fact]
    public async Task MatchedPeriods_UseSameCutForSelectedExpenseContributions()
    {
        var tools = new FinancialTools(new SummaryRepository(new(1, 150, 0), new(1, 100, 0)), expenseRepository:
            new ReadOnlyExpenses(MakeExpense(1, 30, "2026-09-24T12:00:00Z"), MakeExpense(2, 60, "2026-09-24T12:00:00.0000001Z")));
        JsonElement result = await tools.ExecuteAsync(Call(ExpenseComparisonTool.Name, "{\"expense_ids\":[1,2]}"), Reference, CancellationToken.None);
        Assert.Equal(-30, result.GetProperty("selected_expenses")[0].GetProperty("difference").GetDouble());
        Assert.Equal("outside_filters_and_periods", result.GetProperty("selected_expenses")[1].GetProperty("status").GetString());
    }
}
