using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed partial class FinancialComparisonTests
{
    private static readonly DateTimeOffset Reference = DateTimeOffset.Parse("2026-10-24T12:00:00Z");

    [Fact]
    public async Task DefaultComparison_MatchesElapsedCycleDaysAndLocalTimeIncludingDailyBase()
    {
        var repository = new SummaryRepository(new(3, 150, 0, null, 2), new(2, 100, 0, null, 1));
        JsonElement result = await Compare(repository, """{"normalized_metric":"daily","category":"Mercado","description":"feira","minimum_amount":1,"maximum_amount":100}""");
        Assert.Equal("matched_cycle_days", result.GetProperty("mode").GetString());
        Assert.Equal(new DateTime(2026, 10, 15, 3, 0, 0, DateTimeKind.Utc), repository.Filters[0].StartUtc);
        Assert.Equal(Reference.UtcDateTime, repository.Filters[0].EndUtc);
        Assert.True(repository.Filters[0].IncludeEnd);
        Assert.Equal(new DateTime(2026, 9, 15, 3, 0, 0, DateTimeKind.Utc), repository.Filters[1].StartUtc);
        Assert.Equal(new DateTime(2026, 9, 24, 12, 0, 0, DateTimeKind.Utc), repository.Filters[1].EndUtc);
        Assert.True(repository.Filters[1].IncludeEnd);
        Assert.False(result.GetProperty("overlapping_periods").GetBoolean());
        Assert.All(repository.Filters, filter =>
        {
            Assert.Equal(Category.Mercado, filter.Category);
            Assert.Equal("feira", filter.Description);
            Assert.Equal(1, filter.MinimumAmount);
            Assert.Equal(100, filter.MaximumAmount);
        });
        JsonElement currentPeriod = result.GetProperty("current").GetProperty("period");
        Assert.Equal(225, currentPeriod.GetProperty("elapsed_hours").GetDouble());
        Assert.Equal(10, currentPeriod.GetProperty("observed_calendar_days").GetInt64());
        Assert.True(currentPeriod.GetProperty("today_partial").GetBoolean());
        Assert.Equal(225, result.GetProperty("previous").GetProperty("period").GetProperty("elapsed_hours").GetDouble());
        Assert.False(result.GetProperty("different_durations").GetBoolean());
        Assert.True(result.GetProperty("previous").GetProperty("period").GetProperty("last_day_partial").GetBoolean());
        Assert.False(result.GetProperty("previous").GetProperty("period").GetProperty("today_partial").GetBoolean());
        Assert.Equal(50, result.GetProperty("change").GetProperty("difference").GetDouble());
        Assert.Equal(50, result.GetProperty("change").GetProperty("percent").GetDouble());
        JsonElement normalized = result.GetProperty("normalized");
        Assert.Equal(10, normalized.GetProperty("current").GetProperty("denominator").GetInt64());
        Assert.Equal(10, normalized.GetProperty("previous").GetProperty("denominator").GetInt64());
        Assert.Equal(15, normalized.GetProperty("current").GetProperty("value").GetDouble());
        Assert.Equal(50, normalized.GetProperty("change").GetProperty("percent").GetDouble());
        Assert.Equal(repository.Filters[0], repository.GroupFilters[0]);
        Assert.Equal(repository.Filters[1], repository.GroupFilters[1]);
    }

    [Theory]
    [InlineData("2019-02-16", "2019-02-16", 25, 1)]
    [InlineData("2024-02-01", "2024-02-29", 696, 29)]
    public async Task ExplicitPeriods_RespectCalendarBoundariesLeapYearAndHistoricalOffset(string start, string end, double hours, int days)
    {
        var repository = new SummaryRepository(new(1, 150, 0), new(1, 100, 0));
        string args = JsonSerializer.Serialize(new { current_period = new { kind = "date_range", start, end }, previous_period = new { kind = "last_week" } });
        JsonElement result = await Compare(repository, args);
        Assert.Equal("explicit_periods", result.GetProperty("mode").GetString());
        JsonElement period = result.GetProperty("current").GetProperty("period");
        Assert.Equal(start, period.GetProperty("requested_start_local").GetString());
        Assert.Equal(end, period.GetProperty("requested_end_local_inclusive").GetString());
        Assert.Equal(hours, period.GetProperty("elapsed_hours").GetDouble());
        Assert.Equal(days, period.GetProperty("observed_calendar_days").GetInt64());
        Assert.False(period.GetProperty("today_partial").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("normalized").ValueKind);
        Assert.Equal(50, result.GetProperty("change").GetProperty("percent").GetDouble());
    }

    [Fact]
    public async Task CategoryContributions_IncludeIncreasesReductionsNewAndDisappearingCategoriesFromRawSums()
    {
        var repository = new SummaryRepository(new(3, 150, 0), new(3, 100, 0))
        {
            CurrentGroups = [new(Category.Mercado, null, 1, 120, 0), new(Category.Lazer, null, 1, 10, 0), new(Category.Uber, null, 1, 20, 0)],
            PreviousGroups = [new(Category.Mercado, null, 1, 60, 0), new(Category.Lazer, null, 1, 30, 0), new(Category.Moto, null, 1, 10, 0)]
        };
        JsonElement result = await Compare(repository);
        var contributions = result.GetProperty("contributions").EnumerateArray().ToDictionary(row => row.GetProperty("category").GetString()!);
        Assert.Equal(4, contributions.Count);
        Assert.Equal(60, contributions["Mercado"].GetProperty("change").GetProperty("difference").GetDouble());
        Assert.Equal(-20, contributions["Lazer"].GetProperty("change").GetProperty("difference").GetDouble());
        Assert.Equal(20, contributions["Uber"].GetProperty("contribution_percentage_points").GetDouble());
        Assert.Equal(-10, contributions["Moto"].GetProperty("contribution_percentage_points").GetDouble());
        Assert.Equal("-10,00 p.p.", contributions["Moto"].GetProperty("contribution_formatted").GetString());
        Assert.Equal("current_no_records", contributions["Moto"].GetProperty("change").GetProperty("status").GetString());
        Assert.Equal(-100, contributions["Moto"].GetProperty("change").GetProperty("percent").GetDouble());
        Assert.Equal(JsonValueKind.Null, contributions["Uber"].GetProperty("change").GetProperty("percent").ValueKind);
    }

    [Fact]
    public async Task Calculations_RoundOnlyResultsNotOperandsAndDistinguishVariationFromCurrentRatio()
    {
        var repository = new SummaryRepository(new(1, 0.035, 0), new(1, 0.014, 0))
        {
            CurrentGroups = [new(Category.Mercado, null, 1, 0.035, 0)], PreviousGroups = [new(Category.Mercado, null, 1, 0.014, 0)]
        };
        JsonElement result = await Compare(repository);
        Assert.Equal(0.02, result.GetProperty("change").GetProperty("difference").GetDouble());
        Assert.Equal(150, result.GetProperty("change").GetProperty("percent").GetDouble());
        Assert.Equal("150,00%", result.GetProperty("change").GetProperty("percent_formatted").GetString());
        Assert.Equal(150, result.GetProperty("contributions")[0].GetProperty("contribution_percentage_points").GetDouble());
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "both_periods_no_records")]
    [InlineData(1, 10, 0, 0, "previous_no_records")]
    [InlineData(1, 10, 1, 0, "no_positive_previous_total")]
    [InlineData(1, 10, 1, -5, "no_positive_previous_total")]
    [InlineData(1, double.NaN, 1, 10, "unreliable_legacy_data")]
    [InlineData(1, double.PositiveInfinity, 1, 10, "unreliable_legacy_data")]
    [InlineData(1, double.MaxValue, 1, 0.001, "non_finite_result")]
    public async Task MissingNonPositiveAndNonFiniteBases_HaveExplicitStatesAndNoInventedPercentage(long count, double amount, long previousCount, double previous, string status)
    {
        JsonElement result = await Compare(new SummaryRepository(new(count, amount, 0), new(previousCount, previous, 0)));
        Assert.Equal(status, result.GetProperty("change").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("change").GetProperty("percent").ValueKind);
        Assert.DoesNotContain("NaN", result.GetRawText());
        Assert.DoesNotContain("Infinity", result.GetRawText());
    }

    [Fact]
    public async Task CurrentWithoutRecords_ReportsAbsenceAndMinusHundredPercentOfRecordsWithPositivePreviousBase()
    {
        var repository = new SummaryRepository(new(0, 0, 0), new(1, 10, 0)) { PreviousGroups = [new(Category.Mercado, null, 1, 10, 0)] };
        JsonElement result = await Compare(repository, """{"normalized_metric":"daily"}""");
        Assert.Equal("current_no_records", result.GetProperty("change").GetProperty("status").GetString());
        Assert.Equal(-100, result.GetProperty("change").GetProperty("percent").GetDouble());
        Assert.Equal(-100, result.GetProperty("contributions")[0].GetProperty("contribution_percentage_points").GetDouble());
        Assert.Equal(-100, result.GetProperty("normalized").GetProperty("change").GetProperty("percent").GetDouble());
        Assert.Contains("apenas dos registros", result.GetProperty("interpretation").GetString());
    }

    [Theory]
    [InlineData("per_expense", 3, 2, 50, 50)]
    [InlineData("active_day", 2, 1, 75, 100)]
    public async Task NormalizedMetrics_ExposeRequestedDenominators(string metric, int currentBase, int previousBase, double currentValue, double previousValue)
    {
        var repository = new SummaryRepository(new(3, 150, 0, null, 2), new(2, 100, 0, null, 1));
        JsonElement result = await Compare(repository, JsonSerializer.Serialize(new { normalized_metric = metric }));
        JsonElement normalized = result.GetProperty("normalized");
        Assert.Equal(currentBase, normalized.GetProperty("current").GetProperty("denominator").GetInt64());
        Assert.Equal(previousBase, normalized.GetProperty("previous").GetProperty("denominator").GetInt64());
        Assert.Equal(currentValue, normalized.GetProperty("current").GetProperty("value").GetDouble());
        Assert.Equal(previousValue, normalized.GetProperty("previous").GetProperty("value").GetDouble());
    }

    [Theory]
    [InlineData("""{"current_period":{"kind":"last_week"}}""")]
    [InlineData("""{"previous_period":{"kind":"last_week"}}""")]
    [InlineData("""{"normalized_metric":"hourly"}""")]
    [InlineData("""{"expense_ids":[]}""")]
    [InlineData("""{"expense_ids":[1,1]}""")]
    [InlineData("""{"expense_ids":[0]}""")]
    [InlineData("""{"expense_ids":[1.1]}""")]
    [InlineData("""{"expense_ids":["1"]}""")]
    [InlineData("""{"category":"inventada"}""")]
    [InlineData("""{"minimum_amount":100,"maximum_amount":10}""")]
    [InlineData("""{"sql":"delete from compras"}""")]
    [InlineData("""{"current_period":{"kind":"date_range","start":"2026-10-20","end":"2026-10-10"},"previous_period":{"kind":"last_week"}}""")]
    public async Task InvalidComparison_IsRejectedBeforeAnyRepositoryAccess(string args)
    {
        var repository = new SummaryRepository(new(0, 0, 0), new(0, 0, 0));
        var expenses = new ReadOnlyExpenses();
        var tools = new FinancialTools(repository, expenseRepository: expenses);
        await Assert.ThrowsAsync<InvalidDataException>(() => tools.ExecuteAsync(Call(ExpenseComparisonTool.Name, args), Reference, CancellationToken.None));
        Assert.Empty(repository.Filters);
        Assert.Empty(repository.GroupFilters);
        Assert.Equal(0, expenses.Reads);
    }

    [Fact]
    public async Task SelectedExpenseContributions_AreCalculatedSignedAndReportLimitedCoverageMissingAndOutsideIds()
    {
        var expenses = new ReadOnlyExpenses(MakeExpense(1, 120, "2026-10-20T12:00:00Z"), MakeExpense(2, 60, "2026-09-20T12:00:00Z"),
            MakeExpense(3, 90, "2025-01-01T12:00:00Z"), MakeExpense(4, 25, "2026-10-25T12:00:00Z"));
        var tools = new FinancialTools(new SummaryRepository(new(1, 120, 0), new(1, 60, 0)), expenseRepository: expenses);
        JsonElement result = await tools.ExecuteAsync(Call(ExpenseComparisonTool.Name, """{"expense_ids":[1,2,3,4,99]}"""), Reference, CancellationToken.None);
        JsonElement items = result.GetProperty("selected_expenses");
        Assert.Equal(120, items[0].GetProperty("difference").GetDouble());
        Assert.Equal(200, items[0].GetProperty("contribution_percentage_points").GetDouble());
        Assert.Equal(-60, items[1].GetProperty("difference").GetDouble());
        Assert.Equal(-100, items[1].GetProperty("contribution_percentage_points").GetDouble());
        Assert.Equal("outside_filters_and_periods", items[2].GetProperty("status").GetString());
        Assert.Equal("outside_filters_and_periods", items[3].GetProperty("status").GetString());
        Assert.Equal("not_found", items[4].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, items[4].GetProperty("difference").ValueKind);
        Assert.Contains("selected_ids_only", result.GetProperty("selected_expenses_coverage").GetString());
    }

    [Fact]
    public async Task OverlappingPeriods_CountSameIdInBothWithNetZeroAndDoNotInventCausality()
    {
        var tools = new FinancialTools(new SummaryRepository(new(1, 20, 0), new(1, 20, 0)),
            expenseRepository: new ReadOnlyExpenses(MakeExpense(1, 20, "2026-10-20T12:00:00Z")));
        JsonElement result = await tools.ExecuteAsync(Call(ExpenseComparisonTool.Name, """
            {"current_period":{"kind":"current_cycle"},"previous_period":{"kind":"current_cycle"},"expense_ids":[1]}
            """), Reference, CancellationToken.None);
        Assert.True(result.GetProperty("overlapping_periods").GetBoolean());
        JsonElement item = result.GetProperty("selected_expenses")[0];
        Assert.True(item.GetProperty("matches_current").GetBoolean());
        Assert.True(item.GetProperty("matches_previous").GetBoolean());
        Assert.Equal(0, item.GetProperty("difference").GetDouble());
        Assert.Equal(0, item.GetProperty("contribution_percentage_points").GetDouble());
    }

    [Fact]
    public async Task SelectedIds_ApplyLiteralCategoryAndAmountFiltersAndPreserveLegacyInvalidState()
    {
        Expense otherCategory = MakeExpense(2, 20, "2026-10-20T12:00:00Z");
        typeof(Expense).GetProperty(nameof(Expense.Category))!.SetValue(otherCategory, Category.Uber);
        Expense otherDescription = MakeExpense(3, 20, "2026-10-20T12:00:00Z");
        typeof(Expense).GetProperty(nameof(Expense.Description))!.SetValue(otherDescription, "Feira");
        Expense legacy = MakeExpense(4, 20, "2026-10-20T12:00:00Z");
        typeof(Expense).GetProperty(nameof(Expense.Amount))!.SetValue(legacy, double.NaN);
        var tools = new FinancialTools(new SummaryRepository(new(1, 20, 0), new(1, 30, 0)), expenseRepository:
            new ReadOnlyExpenses(MakeExpense(1, 20, "2026-10-20T12:00:00Z"), otherCategory, otherDescription, legacy,
                MakeExpense(5, 19.99, "2026-10-20T12:00:00Z"), MakeExpense(6, 20.01, "2026-10-20T12:00:00Z")));
        JsonElement result = await tools.ExecuteAsync(Call(ExpenseComparisonTool.Name, """
            {"category":"Mercado","description":"feira","minimum_amount":20,"maximum_amount":20,"expense_ids":[1,2,3,4,5,6]}
            """), Reference, CancellationToken.None);
        JsonElement[] items = result.GetProperty("selected_expenses").EnumerateArray().ToArray();
        Assert.Equal(20, items[0].GetProperty("difference").GetDouble());
        foreach (int index in new[] { 1, 2, 4, 5 })
        {
            Assert.Equal("outside_filters_and_periods", items[index].GetProperty("status").GetString());
            Assert.Equal(0, items[index].GetProperty("difference").GetDouble());
        }
        Assert.Equal("unreliable_legacy_data", items[3].GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, items[3].GetProperty("difference").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[3].GetProperty("contribution_percentage_points").ValueKind);
    }

    [Fact]
    public async Task TooManySelectedIds_AreRejectedBeforeAnyRead()
    {
        var repository = new SummaryRepository(new(0, 0, 0), new(0, 0, 0));
        var expenses = new ReadOnlyExpenses();
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository, expenseRepository: expenses)
            .ExecuteAsync(Call(ExpenseComparisonTool.Name, JsonSerializer.Serialize(new { expense_ids = Enumerable.Range(1, 51) })), Reference, CancellationToken.None));
        Assert.Empty(repository.Filters);
        Assert.Equal(0, expenses.Reads);
    }

    [Theory]
    [InlineData("daily")]
    [InlineData("per_expense")]
    [InlineData("active_day")]
    public async Task EmptyAllHistory_HasNoInventedNormalizationBase(string metric)
    {
        JsonElement result = await Compare(new SummaryRepository(new(0, 0, 0), new(0, 0, 0)), JsonSerializer.Serialize(new
        {
            current_period = new { kind = "all_history" }, previous_period = new { kind = "all_history" }, normalized_metric = metric
        }));
        JsonElement normalized = result.GetProperty("normalized");
        Assert.Equal("no_base", normalized.GetProperty("status").GetString());
        Assert.Equal(0, normalized.GetProperty("current").GetProperty("denominator").GetInt64());
        Assert.Equal(JsonValueKind.Null, normalized.GetProperty("current").GetProperty("value").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("current").GetProperty("period").GetProperty("elapsed_hours").ValueKind);
    }

    [Fact]
    public async Task Scenario_IsExplicitHypothesisOnEntireFilteredSetWithRawOperands()
    {
        var repository = new SummaryRepository(new(5, 0.035, 0), new(0, 0, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call(SavingsScenarioTool.Name, """
            {"period":{"kind":"last_week"},"category":"Mercado","description":"feira","minimum_amount":0.001,"operation":"reduce_filtered_total","reduction_percent":40}
            """), Reference, CancellationToken.None);
        Assert.True(result.GetProperty("hypothetical").GetBoolean());
        Assert.Equal(5, result.GetProperty("count").GetInt64());
        Assert.Equal(0.01, result.GetProperty("savings").GetDouble());
        Assert.Equal(0.02, result.GetProperty("hypothetical_total").GetDouble());
        Assert.Equal("R$ 0,01", result.GetProperty("savings_brl").GetString());
        Assert.Equal("all_matching_records", result.GetProperty("coverage").GetString());
        Assert.Equal(Category.Mercado, Assert.Single(repository.Filters).Category);
        Assert.Empty(repository.GroupFilters);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task Scenario_InvalidPercentageDoesNotQuery(double percent)
    {
        var repository = new SummaryRepository(new(1, 100, 0), new(0, 0, 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository).ExecuteAsync(Call(SavingsScenarioTool.Name,
            JsonSerializer.Serialize(new { period = new { kind = "last_week" }, operation = "reduce_filtered_total", reduction_percent = percent })), Reference, CancellationToken.None));
        Assert.Empty(repository.Filters);
    }

    [Fact]
    public async Task Scenario_PreservesExactAssumedPercentageOnLargeBase()
    {
        JsonElement result = await new FinancialTools(new SummaryRepository(new(1, 1000000, 0), new(0, 0, 0)))
            .ExecuteAsync(Call(SavingsScenarioTool.Name, """{"period":{"kind":"last_week"},"operation":"reduce_filtered_total","reduction_percent":0.333}"""), Reference, CancellationToken.None);
        Assert.Equal("0,333%", result.GetProperty("reduction_percent_formatted").GetString());
        Assert.Equal(3330, result.GetProperty("savings").GetDouble());
        Assert.Equal(996670, result.GetProperty("hypothetical_total").GetDouble());
    }

    [Theory]
    [InlineData(0, 0, 100)]
    [InlineData(100, 100, 0)]
    public async Task Scenario_AllowsControlledBoundaryPercentages(double percent, double savings, double remaining)
    {
        JsonElement result = await new FinancialTools(new SummaryRepository(new(1, 100, 0), new(0, 0, 0))).ExecuteAsync(Call(SavingsScenarioTool.Name,
            JsonSerializer.Serialize(new { period = new { kind = "last_week" }, operation = "reduce_filtered_total", reduction_percent = percent })), Reference, CancellationToken.None);
        Assert.Equal(savings, result.GetProperty("savings").GetDouble());
        Assert.Equal(remaining, result.GetProperty("hypothetical_total").GetDouble());
    }

    [Theory]
    [InlineData("""{"period":{"kind":"last_week"},"operation":"execute","expression":"100-10","reduction_percent":10}""")]
    [InlineData("""{"period":{"kind":"last_week"},"operation":"execute","reduction_percent":10}""")]
    [InlineData("""{"period":{"kind":"last_week"},"operation":"reduce_filtered_total"}""")]
    [InlineData("""{"period":{"kind":"last_week"},"operation":"reduce_filtered_total","reduction_percent":"10"}""")]
    public async Task Scenario_RejectsArbitraryOperationsAndInvalidArgumentsBeforeIo(string args)
    {
        var repository = new SummaryRepository(new(0, 0, 0), new(0, 0, 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository)
            .ExecuteAsync(Call(SavingsScenarioTool.Name, args), Reference, CancellationToken.None));
        Assert.Empty(repository.Filters);
    }

    [Theory]
    [InlineData(0, 0, 0, "no_records")]
    [InlineData(1, 0, 0, "no_positive_base")]
    [InlineData(1, double.NaN, 0, "unreliable_legacy_data")]
    [InlineData(1, 10, 1, "unreliable_legacy_data")]
    public async Task Scenario_RejectsUnreliableAndMissingBasesWithoutInventedSavings(long count, double amount, long invalid, string status)
    {
        JsonElement result = await new FinancialTools(new SummaryRepository(new(count, amount, invalid), new(0, 0, 0)))
            .ExecuteAsync(Call(SavingsScenarioTool.Name, """{"period":{"kind":"last_week"},"operation":"reduce_filtered_total","reduction_percent":10}"""), Reference, CancellationToken.None);
        Assert.Equal(status, result.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("savings").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("hypothetical_total").ValueKind);
    }

    [Fact]
    public async Task Limits_AreOnlyReadAndDistinguishConfiguredFromMissing()
    {
        var limits = new ReadOnlyLimits();
        var tools = new FinancialTools(new SummaryRepository(new(0, 0, 0), new(0, 0, 0)), limitRepository: limits);
        JsonElement result = await tools.ExecuteAsync(Call(CategoryLimitsTool.Name, "{}"), Reference, CancellationToken.None);
        Assert.Equal(CategoryCatalog.GetAll().Count, limits.Reads);
        JsonElement[] items = result.GetProperty("limits").EnumerateArray().ToArray();
        JsonElement configured = Assert.Single(items, item => item.GetProperty("status").GetString() == "ok");
        Assert.Equal("Mercado", configured.GetProperty("category").GetString());
        Assert.Equal("R$ 800,00", configured.GetProperty("amount_brl").GetString());
        Assert.All(items.Where(item => item.GetProperty("category").GetString() != "Mercado"), item =>
        {
            Assert.Equal("not_configured", item.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("amount").ValueKind);
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => tools.ExecuteAsync(Call(CategoryLimitsTool.Name, """{"category":"Mercado","amount":10}"""), Reference, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => tools.ExecuteAsync(Call(CategoryLimitsTool.Name, """{"category":"invalid"}"""), Reference, CancellationToken.None));
        Assert.Equal(CategoryCatalog.GetAll().Count, limits.Reads);
    }

    private static Task<JsonElement> Compare(SummaryRepository repository, string args = "{}") =>
        new FinancialTools(repository).ExecuteAsync(Call(ExpenseComparisonTool.Name, args), Reference, CancellationToken.None);
    private static GeminiFunctionCall Call(string name, string json) => new(name, JsonDocument.Parse(json).RootElement.Clone(), null);
    private static Expense MakeExpense(int id, double amount, string date)
    {
        var expense = Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(amount, "feira", Category.Mercado, DateTimeOffset.Parse(date).UtcDateTime)).Expense;
        typeof(Expense).GetProperty(nameof(Expense.Id))!.SetValue(expense, id);
        return expense;
    }

    private sealed class SummaryRepository(ExpenseSummary current, ExpenseSummary previous) : IExpenseSummaryRepository
    {
        public List<ExpenseSummaryFilter> Filters { get; } = [];
        public List<ExpenseSummaryFilter> GroupFilters { get; } = [];
        public IReadOnlyList<ExpenseSummaryGroup> CurrentGroups { get; init; } = [];
        public IReadOnlyList<ExpenseSummaryGroup> PreviousGroups { get; init; } = [];
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Filters.Add(filter);
            return Task.FromResult(Filters.Count == 1 ? current : previous);
        }
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(ExpenseGrouping.Category, grouping);
            GroupFilters.Add(filter);
            return Task.FromResult(GroupFilters.Count == 1 ? CurrentGroups : PreviousGroups);
        }
    }

    private sealed class ReadOnlyExpenses(params Expense[] expenses) : IExpenseRepository
    {
        public int Reads { get; private set; }
        public Task<Expense?> FindByIdAsync(int expenseId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            return Task.FromResult(expenses.SingleOrDefault(expense => expense.Id == expenseId));
        }
        public Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task AddAsync(Expense expense, CancellationToken cancellationToken) => throw new InvalidOperationException("Writes forbidden");
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) => throw new InvalidOperationException("Writes forbidden");
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime periodStartUtc, DateTime periodEndExclusiveUtc, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ReadOnlyLimits : ICategoryLimitRepository
    {
        public int Reads { get; private set; }
        public Task<CategoryLimit?> GetByCategoryAsync(Category category, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            CategoryLimit? result = category == Category.Mercado ? Assert.IsType<CategoryLimitCreationResult.Success>(CategoryLimit.Create(category, 800)).Limit : null;
            return Task.FromResult(result);
        }
        public Task UpsertAsync(CategoryLimit categoryLimit, CancellationToken cancellationToken) => throw new InvalidOperationException("Writes forbidden");
        public Task DeleteAsync(CategoryLimit categoryLimit, CancellationToken cancellationToken) => throw new InvalidOperationException("Writes forbidden");
    }
}
