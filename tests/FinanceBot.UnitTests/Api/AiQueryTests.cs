using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Expenses;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class AiQueryTests
{
    [Theory]
    [InlineData("{\"kind\":\"current_cycle\"}", "2026-10-24T12:00:00Z", "2026-10-15T03:00:00Z", "2026-10-24T12:00:00Z", true)]
    [InlineData("{\"kind\":\"previous_cycle\"}", "2026-01-02T01:00:00Z", "2025-11-15T03:00:00Z", "2025-12-15T03:00:00Z", false)]
    [InlineData("{\"kind\":\"current_cycle\"}", "2026-10-15T02:59:59Z", "2026-09-15T03:00:00Z", "2026-10-15T02:59:59Z", true)]
    [InlineData("{\"kind\":\"calendar_month\",\"month\":2,\"year\":2024}", "2026-10-24T12:00:00Z", "2024-02-01T03:00:00Z", "2024-03-01T03:00:00Z", false)]
    [InlineData("{\"kind\":\"calendar_month\",\"month\":10}", "2026-10-24T12:00:00Z", "2026-10-01T03:00:00Z", "2026-10-24T12:00:00Z", true)]
    [InlineData("{\"kind\":\"calendar_month\",\"month\":12}", "2026-01-01T01:00:00Z", "2025-12-01T03:00:00Z", "2026-01-01T01:00:00Z", true)]
    [InlineData("{\"kind\":\"last_week\"}", "2026-10-24T12:00:00Z", "2026-10-17T03:00:00Z", "2026-10-24T03:00:00Z", false)]
    [InlineData("{\"kind\":\"date_range\",\"start\":\"2019-02-16\",\"end\":\"2019-02-17\"}", "2026-10-24T12:00:00Z", "2019-02-16T02:00:00Z", "2019-02-18T03:00:00Z", false)]
    [InlineData("{\"kind\":\"date_range\",\"start\":\"2018-11-04\",\"end\":\"2018-11-04\"}", "2026-10-24T12:00:00Z", "2018-11-04T03:00:00Z", "2018-11-05T02:00:00Z", false)]
    public async Task Tool_ResolvesBusinessCalendarAndCapturedReference(string period, string reference, string start, string end, bool includeEnd)
    {
        var repository = new SummaryRepository(new ExpenseSummary(2, 12.345, 0));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call("{\"period\":" + period + "}"),
            DateTimeOffset.Parse(reference), CancellationToken.None);
        ExpenseSummaryFilter filter = Assert.Single(repository.Filters);
        Assert.Equal(DateTimeOffset.Parse(start).UtcDateTime, filter.StartUtc);
        Assert.Equal(DateTimeOffset.Parse(end).UtcDateTime, filter.EndUtc);
        Assert.Equal(includeEnd, filter.IncludeEnd);
        Assert.Equal("ok", result.GetProperty("status").GetString());
        Assert.Equal(12.34, result.GetProperty("total").GetDouble());
        Assert.Equal("R$ 12,34", result.GetProperty("total_brl").GetString());
        Assert.Equal("all_matching_records", result.GetProperty("coverage").GetString());
    }

    [Fact]
    public async Task Tool_AllHistoryHasNoArtificialStartAndValidatesFilters()
    {
        var repository = new SummaryRepository(new ExpenseSummary(3000, 350.5, 0));
        var result = await new FinancialTools(repository).ExecuteAsync(Call("""
            {"period":{"kind":"all_history"},"category":"Mercado","description":"texto SQL é dado","minimum_amount":0,"maximum_amount":42.5}
            """), DateTimeOffset.UtcNow, CancellationToken.None);
        var filter = Assert.Single(repository.Filters);
        Assert.Null(filter.StartUtc);
        Assert.Equal("texto SQL é dado", filter.Description);
        Assert.Equal(42.5, filter.MaximumAmount);
        Assert.Equal(3000, result.GetProperty("count").GetInt64());
    }

    [Theory]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"sql\":\"DELETE FROM compras\"}")]
    [InlineData("{\"period\":{\"kind\":\"current_cycle\",\"year\":2025}}")]
    [InlineData("{\"period\":{\"kind\":\"calendar_month\",\"month\":2.5}}")]
    [InlineData("{\"period\":{\"kind\":\"calendar_month\",\"month\":2,\"year\":\"2025\"}}")]
    [InlineData("{\"period\":{\"kind\":\"calendar_month\",\"month\":13}}")]
    [InlineData("{\"period\":{\"kind\":\"date_range\",\"start\":\"2025-02-30\",\"end\":\"2025-03-01\"}}")]
    [InlineData("{\"period\":{\"kind\":\"date_range\",\"start\":\"2025-03-02\",\"end\":\"2025-03-01\"}}")]
    [InlineData("{\"period\":{\"kind\":\"last_week\"},\"minimum_amount\":\"0\"}")]
    [InlineData("{\"period\":{\"kind\":\"last_week\"},\"minimum_amount\":10,\"maximum_amount\":2}")]
    [InlineData("{\"period\":{\"kind\":\"last_week\"},\"category\":\"999\"}")]
    [InlineData("{\"period\":{\"kind\":\"last_week\"},\"description\":null}")]
    [InlineData("{\"period\":{\"kind\":\"last_week\",\"kind\":\"all_history\"}}")]
    [InlineData("{\"period\":{\"kind\":\"unknown\"}}")]
    [InlineData("[]")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"group_by\":\"description\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"group_by\":1}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"average\":\"monthly\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"average\":null}")]
    public async Task Tool_InvalidArgumentsNeverQuery(string json)
    {
        var repository = new SummaryRepository(new ExpenseSummary(0, 0, 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository).ExecuteAsync(Call(json), DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Empty(repository.Filters);
    }

    [Fact]
    public async Task Tool_UnknownOrWritingOperationNeverQueries()
    {
        var repository = new SummaryRepository(new ExpenseSummary(0, 0, 0));
        var call = Call("{\"period\":{\"kind\":\"all_history\"}}") with { Name = "delete_expense" };
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository).ExecuteAsync(call, DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Empty(repository.Filters);
    }

    [Theory]
    [InlineData(0, 0, 0, "no_records")]
    [InlineData(1, 0, 0, "ok")]
    [InlineData(1, 0, 1, "unreliable_legacy_data")]
    [InlineData(1, double.NaN, 0, "unreliable_legacy_data")]
    [InlineData(2, double.PositiveInfinity, 0, "unreliable_legacy_data")]
    public async Task Tool_DistinguishesEmptyZeroAndUnreliable(long count, double total, long invalid, string status)
    {
        var repository = new SummaryRepository(new ExpenseSummary(count, total, invalid));
        JsonElement result = await new FinancialTools(repository).ExecuteAsync(Call("{\"period\":{\"kind\":\"all_history\"}}"), DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(status, result.GetProperty("status").GetString());
        Assert.Equal(count, result.GetProperty("count").GetInt64());
        if (status == "unreliable_legacy_data") Assert.Equal(JsonValueKind.Null, result.GetProperty("total").ValueKind);
    }

    [Fact]
    public async Task Tool_FuturePeriodHasEmptyObservedCoverage()
    {
        var repository = new SummaryRepository(new ExpenseSummary(0, 0, 0));
        var result = await new FinancialTools(repository).ExecuteAsync(Call("{\"period\":{\"kind\":\"calendar_month\",\"month\":12}}"),
            DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None);
        Assert.True(result.GetProperty("observed_empty").GetBoolean());
        Assert.Equal("2026-12-31", result.GetProperty("requested_end_local_inclusive").GetString());
    }

    [Fact]
    public async Task Coordinator_ManySuccessiveCallsKeepExactContentsAndEachAttemptIsIndependent()
    {
        var repository = new SummaryRepository(new ExpenseSummary(1, 20, 0));
        var gemini = new ManyCallsGemini();
        var coordinator = new AiQueryCoordinator(gemini, new FinancialTools(repository));
        DateTimeOffset reference = DateTimeOffset.Parse("2026-10-24T12:00:00Z");
        Assert.Equal("Total R$ 20,00 até 24/10/2026.", await coordinator.AnswerAsync("PRIMEIRA", "gemini-3.8-flash", reference, CancellationToken.None));
        Assert.Equal(30, repository.Filters.Count);
        Assert.All(repository.Filters, filter => Assert.Equal(reference.UtcDateTime, filter.EndUtc));
        gemini.FinishImmediately = true;
        await coordinator.AnswerAsync("SEGUNDA", "gemini-3.6-flash", reference, CancellationToken.None);
        Assert.Single(gemini.LastContents!);
        Assert.DoesNotContain("PRIMEIRA", gemini.LastContents![0].GetRawText());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4096)]
    [InlineData(5000)]
    public async Task Coordinator_RejectsInvalidFinalWithoutRegeneration(int length)
    {
        var gemini = new FinalGemini(new string('é', length));
        var coordinator = new AiQueryCoordinator(gemini, new FinancialTools(new SummaryRepository(new ExpenseSummary(0, 0, 0))));
        await Assert.ThrowsAsync<InvalidDataException>(() => coordinator.AnswerAsync("pergunta", "gemini-3.8-flash", DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal(1, gemini.Calls);
    }

    [Fact]
    public async Task Coordinator_ProviderIgnoringCancellationCannotReturnLateResult()
    {
        using var cancellation = new CancellationTokenSource();
        var gemini = new HangingGemini();
        var coordinator = new AiQueryCoordinator(gemini, new FinancialTools(new SummaryRepository(new ExpenseSummary(0, 0, 0))));
        Task<string> result = coordinator.AnswerAsync("pergunta", "gemini-3.8-flash", DateTimeOffset.UtcNow, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(5)));
        gemini.Completion.SetResult(new GeminiTurn(JsonSerializer.SerializeToElement(new { }), Array.Empty<GeminiFunctionCall>(), "resultado tardio"));
    }

    private static GeminiFunctionCall Call(string json) => new(FinancialTools.Name, JsonDocument.Parse(json).RootElement.Clone(), null);

    private sealed class SummaryRepository(ExpenseSummary result) : IExpenseSummaryRepository
    {
        public List<ExpenseSummaryFilter> Filters { get; } = new();
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken)
        {
            Filters.Add(filter);
            return Task.FromResult(result);
        }
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class ManyCallsGemini : IGeminiClient
    {
        public bool FinishImmediately { get; set; }
        public JsonElement[]? LastContents { get; private set; }
        public Task<GeminiTurn> GenerateAsync(string model, IReadOnlyList<JsonElement> contents, CancellationToken cancellationToken)
        {
            LastContents = contents.ToArray();
            if (FinishImmediately || contents.Count > 60)
                return Task.FromResult(new GeminiTurn(default, Array.Empty<GeminiFunctionCall>(), "Total R$ 20,00 até 24/10/2026."));
            if (contents.Count > 1)
            {
                Assert.Equal("PRESERVE_SIGNATURE", contents[^2].GetProperty("parts")[0].GetProperty("thoughtSignature").GetString());
                Assert.Equal("CALL_ID", contents[^1].GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("id").GetString());
            }
            var call = Call("{\"period\":{\"kind\":\"all_history\"}}") with { Id = "CALL_ID" };
            var content = JsonSerializer.SerializeToElement(new { role = "model", parts = new[] { new { thoughtSignature = "PRESERVE_SIGNATURE", functionCall = new { name = call.Name, args = call.Arguments, id = call.Id } } } });
            return Task.FromResult(new GeminiTurn(content, new[] { call }, null));
        }
    }

    private sealed class FinalGemini(string text) : IGeminiClient
    {
        public int Calls { get; private set; }
        public Task<GeminiTurn> GenerateAsync(string model, IReadOnlyList<JsonElement> contents, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new GeminiTurn(default, Array.Empty<GeminiFunctionCall>(), text));
        }
    }

    private sealed class HangingGemini : IGeminiClient
    {
        public TaskCompletionSource<GeminiTurn> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<GeminiTurn> GenerateAsync(string model, IReadOnlyList<JsonElement> contents, CancellationToken cancellationToken) => Completion.Task;
    }
}
