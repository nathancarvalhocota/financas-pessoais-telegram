using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class FinancialAnalyticsTests
{
    [Theory]
    [InlineData("{\"kind\":\"last_week\"}", "2026-10-24T12:00:00Z", 7, false)]
    [InlineData("{\"kind\":\"current_cycle\"}", "2026-10-24T12:00:00Z", 10, true)]
    [InlineData("{\"kind\":\"calendar_month\",\"month\":2,\"year\":2024}", "2026-10-24T12:00:00Z", 29, false)]
    [InlineData("{\"kind\":\"date_range\",\"start\":\"2019-02-16\",\"end\":\"2019-02-17\"}", "2026-10-24T12:00:00Z", 2, false)]
    [InlineData("{\"kind\":\"calendar_month\",\"month\":10}", "2026-10-24T12:00:00Z", 24, true)]
    [InlineData("{\"kind\":\"calendar_month\",\"month\":12}", "2026-10-24T12:00:00Z", 0, false)]
    public async Task DailyAverage_UsesLocalCalendarIncludingEmptyDaysAndTodayWithoutFutureDays(string period, string reference, long days, bool partial)
    {
        var summary = new ExpenseSummary(2, 70, 0, DateTime.Parse("2010-01-01T12:00:00Z").ToUniversalTime(), 1);
        JsonElement result = await Execute(summary, "{\"period\":" + period + ",\"average\":\"daily\"}", reference);
        JsonElement average = result.GetProperty("average");
        Assert.Equal(days, average.GetProperty("denominator").GetInt64());
        Assert.Equal(partial, average.GetProperty("today_partial").GetBoolean());
        Assert.True(average.GetProperty("includes_days_without_records").GetBoolean());
        if (days > 0) Assert.Equal(Math.Round(70.0 / days, 2, MidpointRounding.ToEven), average.GetProperty("value").GetDouble());
        else Assert.Equal("no_base", average.GetProperty("status").GetString());
    }

    [Fact]
    public async Task DailyAllHistory_StartsOnEarliestMatchingLocalDateWithoutArtificialWindow()
    {
        var summary = new ExpenseSummary(2, 10, 0, DateTime.Parse("2000-01-01T01:00:00Z").ToUniversalTime(), 2);
        JsonElement result = await Execute(summary, """{"period":{"kind":"all_history"},"average":"daily"}""");
        JsonElement average = result.GetProperty("average");
        Assert.Equal("1999-12-31", average.GetProperty("start_local").GetString());
        Assert.Equal(new DateOnly(2026, 10, 24).DayNumber - new DateOnly(1999, 12, 31).DayNumber + 1,
            average.GetProperty("denominator").GetInt64());
        Assert.True(average.GetProperty("today_partial").GetBoolean());
    }

    [Theory]
    [InlineData("daily", "last_week", 7, "no_records")]
    [InlineData("daily", "all_history", 0, "no_base")]
    [InlineData("per_expense", "last_week", 0, "no_base")]
    [InlineData("active_day", "last_week", 0, "no_base")]
    public async Task EmptyAverages_DistinguishKnownWindowFromMissingBase(string kind, string period, long denominator, string status)
    {
        JsonElement result = await Execute(new ExpenseSummary(0, 0, 0),
            JsonSerializer.Serialize(new { period = new { kind = period }, average = kind }));
        JsonElement average = result.GetProperty("average");
        Assert.Equal(denominator, average.GetProperty("denominator").GetInt64());
        Assert.Equal(status, average.GetProperty("status").GetString());
        Assert.Equal(denominator > 0 ? JsonValueKind.Number : JsonValueKind.Null, average.GetProperty("value").ValueKind);
    }

    [Theory]
    [InlineData("per_expense", 4, 2.5)]
    [InlineData("active_day", 2, 5)]
    public async Task Averages_ReturnDistinctDenominatorsAndDefinitions(string kind, long denominator, double expected)
    {
        JsonElement result = await Execute(new ExpenseSummary(4, 10.004, 0, DateTime.UtcNow, 2),
            JsonSerializer.Serialize(new { period = new { kind = "last_week" }, average = kind }));
        JsonElement average = result.GetProperty("average");
        Assert.Equal(denominator, average.GetProperty("denominator").GetInt64());
        Assert.Equal(expected, average.GetProperty("value").GetDouble());
        Assert.Equal("R$ 10,00", average.GetProperty("total_brl").GetString());
        Assert.NotEmpty(average.GetProperty("definition").GetString()!);
    }

    [Fact]
    public async Task Categories_SortTiesAndCalculateSharesFromUnroundedSumsAndAverageOverall()
    {
        var repository = new AnalyticsRepository(new ExpenseSummary(3, 0.035, 0, null, 2),
            new(Category.Uber, null, 1, 0.014, 0), new(Category.Mercado, null, 1, 0.014, 0), new(Category.Lazer, null, 1, 0.007, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call("""
            {"period":{"kind":"last_week"},"group_by":"category","average":"per_expense","description":"literal","minimum_amount":0.001}
            """), DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None);
        JsonElement[] groups = result.GetProperty("groups").EnumerateArray().ToArray();
        Assert.Equal(new[] { "Uber", "Mercado", "Lazer" }, groups.Select(group => group.GetProperty("category").GetString()));
        Assert.Equal(40, groups[0].GetProperty("participation_percent").GetDouble());
        Assert.Equal("40,00%", groups[0].GetProperty("participation_formatted").GetString());
        Assert.Equal("R$ 0,01", groups[0].GetProperty("total_brl").GetString());
        Assert.Equal(3, result.GetProperty("average").GetProperty("denominator").GetInt64());
        Assert.Equal("all_matching_records_overall_not_per_bucket", result.GetProperty("average").GetProperty("scope").GetString());
        Assert.Equal(repository.SummaryFilter, repository.GroupFilter);
    }

    [Theory]
    [InlineData(0, 0, "no_positive_total")]
    [InlineData(double.NaN, 0, "unreliable_legacy_data")]
    [InlineData(double.PositiveInfinity, 0, "unreliable_legacy_data")]
    [InlineData(10, 1, "unreliable_legacy_data")]
    public async Task InvalidOrNonPositiveBases_NeverProducePercentagesOrUnreliableAverages(double total, long invalid, string status)
    {
        var repository = new AnalyticsRepository(new ExpenseSummary(1, total, invalid, null, 1), new ExpenseSummaryGroup(Category.Mercado, null, 1, total, invalid));
        var result = await new FinancialTools(repository).ExecuteAsync(Call("""{"period":{"kind":"last_week"},"group_by":"category","average":"per_expense"}"""),
            DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None);
        JsonElement group = result.GetProperty("groups")[0];
        Assert.Equal(status, group.GetProperty("participation_status").GetString());
        Assert.Equal(JsonValueKind.Null, group.GetProperty("participation_percent").ValueKind);
        if (status == "unreliable_legacy_data") Assert.Equal(JsonValueKind.Null, result.GetProperty("average").GetProperty("value").ValueKind);
    }

    [Fact]
    public async Task Series_AreChronologicalAndExposePartialBoundaryCoverageAndEmptyBucketSemantics()
    {
        var repository = new AnalyticsRepository(new ExpenseSummary(2, 20, 0),
            new(null, new DateTime(2026, 10, 19), 1, 10, 0), new(null, new DateTime(2026, 10, 12), 1, 10, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call("""{"period":{"kind":"current_cycle"},"group_by":"week"}"""),
            DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None);
        var groups = result.GetProperty("groups");
        Assert.Equal("2026-10-12", groups[0].GetProperty("bucket_start_local").GetString());
        Assert.Equal("2026-10-18", groups[0].GetProperty("bucket_end_local_inclusive").GetString());
        Assert.Equal("2026-10-15T03:00:00Z", groups[0].GetProperty("observed_start_utc").GetString());
        Assert.True(groups[0].GetProperty("partial_bucket").GetBoolean());
        Assert.True(groups[1].GetProperty("partial_bucket").GetBoolean());
        Assert.Equal("2026-10-24T12:00:00Z", groups[1].GetProperty("observed_end_utc").GetString());
        Assert.Contains("zero registros", result.GetProperty("empty_bucket_semantics").GetString());
    }

    private static Task<JsonElement> Execute(ExpenseSummary summary, string json, string reference = "2026-10-24T12:00:00Z") =>
        new FinancialTools(new AnalyticsRepository(summary)).ExecuteAsync(Call(json), DateTimeOffset.Parse(reference), CancellationToken.None);

    private static GeminiFunctionCall Call(string json) => new(FinancialTools.Name, JsonDocument.Parse(json).RootElement.Clone(), null);

    private sealed class AnalyticsRepository(ExpenseSummary summary, params ExpenseSummaryGroup[] groups) : IExpenseSummaryRepository
    {
        public ExpenseSummaryFilter? SummaryFilter { get; private set; }
        public ExpenseSummaryFilter? GroupFilter { get; private set; }
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken)
        {
            SummaryFilter = filter;
            return Task.FromResult(summary);
        }
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken)
        {
            GroupFilter = filter;
            return Task.FromResult<IReadOnlyList<ExpenseSummaryGroup>>(groups);
        }
    }
}
