using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Expenses;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class HistoricalCycleQueryTests
{
    [Theory]
    [InlineData("2026-10-24T12:00:00Z", -1, "2026-09-15T03:00:00Z", "2026-10-15T03:00:00Z")]
    [InlineData("2026-10-24T12:00:00Z", -2, "2026-08-15T03:00:00Z", "2026-09-15T03:00:00Z")]
    [InlineData("2026-01-02T12:00:00Z", -1, "2025-11-15T03:00:00Z", "2025-12-15T03:00:00Z")]
    [InlineData("2018-12-02T12:00:00Z", -1, "2018-10-15T03:00:00Z", "2018-11-15T02:00:00Z")]
    [InlineData("2026-10-24T12:00:00Z", -240, "2006-10-15T03:00:00Z", "2006-11-15T02:00:00Z")]
    public async Task RelativeCycle_IsResolvedByApplicationUsingMessageReferenceAndHistoricalOffsets(
        string reference, int offset, string start, string end)
    {
        var repository = new RecordingSummary();
        await new FinancialTools(repository).ExecuteAsync(Call(FinancialTools.Name,
            JsonSerializer.Serialize(new { period = new { kind = "billing_cycle", offset } })),
            DateTimeOffset.Parse(reference), CancellationToken.None);
        ExpenseSummaryFilter filter = Assert.Single(repository.Filters);
        Assert.Equal(DateTimeOffset.Parse(start).UtcDateTime, filter.StartUtc);
        Assert.Equal(DateTimeOffset.Parse(end).UtcDateTime, filter.EndUtc);
        Assert.False(filter.IncludeEnd);
    }

    [Fact]
    public async Task Comparison_LastCycleAgainstCycleBeforeIt_UsesTwoCompleteHistoricalCycles()
    {
        var repository = new RecordingSummary();
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call(ExpenseComparisonTool.Name, """
            {"current_period":{"kind":"billing_cycle","offset":-1},"previous_period":{"kind":"billing_cycle","offset":-2}}
            """), DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None);
        Assert.Equal("2026-09-15", result.GetProperty("current").GetProperty("period").GetProperty("requested_start_local").GetString());
        Assert.Equal("2026-08-15", result.GetProperty("previous").GetProperty("period").GetProperty("requested_start_local").GetString());
        Assert.Equal(50, result.GetProperty("change").GetProperty("percent").GetDouble());
        Assert.All(repository.Filters, filter => Assert.False(filter.IncludeEnd));
    }

    [Theory]
    [InlineData("{\"kind\":\"billing_cycle\"}")]
    [InlineData("{\"kind\":\"billing_cycle\",\"offset\":1.5}")]
    [InlineData("{\"kind\":\"billing_cycle\",\"offset\":\"-2\"}")]
    [InlineData("{\"kind\":\"billing_cycle\",\"offset\":2147483647}")]
    [InlineData("{\"kind\":\"billing_cycle\",\"offset\":-2147483648}")]
    [InlineData("{\"kind\":\"billing_cycle\",\"offset\":-1,\"month\":9}")]
    [InlineData("{\"kind\":\"previous_cycle\",\"offset\":-1}")]
    public async Task InvalidCycleArguments_AreRejectedBeforeReadingData(string period)
    {
        var repository = new RecordingSummary();
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository).ExecuteAsync(
            Call(FinancialTools.Name, "{\"period\":" + period + "}"), DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None));
        Assert.Empty(repository.Filters);
    }

    private static GeminiFunctionCall Call(string name, string json) => new(name, JsonDocument.Parse(json).RootElement.Clone(), null);

    private sealed class RecordingSummary : IExpenseSummaryRepository
    {
        public List<ExpenseSummaryFilter> Filters { get; } = [];
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken)
        {
            Filters.Add(filter);
            return Task.FromResult(new ExpenseSummary(1, Filters.Count == 1 ? 150 : 100, 0));
        }
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ExpenseSummaryGroup>>([]);
    }
}
