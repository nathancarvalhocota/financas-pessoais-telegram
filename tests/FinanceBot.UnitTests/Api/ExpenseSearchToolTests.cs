using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class ExpenseSearchToolTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"}}")]
    [InlineData("{\"order\":\"date_desc\"}")]
    [InlineData("{\"period\":{\"kind\":\"unknown\"},\"order\":\"date_desc\"}")]
    [InlineData("{\"period\":{\"kind\":\"current_cycle\",\"year\":2025},\"order\":\"date_desc\"}")]
    [InlineData("{\"period\":{\"kind\":\"date_range\",\"start\":\"2025-02-30\",\"end\":\"2025-03-01\"},\"order\":\"date_desc\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"DROP TABLE compras\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":1}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"id\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"sql\":\"DELETE\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"category\":\"Alimentação semântica\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"description\":null}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"minimum_amount\":\"5\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"minimum_amount\":-1}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"maximum_amount\":1e999}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"minimum_amount\":10,\"maximum_amount\":5}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"page_size\":0}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"page_size\":51}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"page_size\":1.5}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"page_size\":\"1\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"after\":null}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"after\":{}}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"after\":{\"query_key\":\"forged\",\"id\":1,\"date_utc\":\"2025-01-01T00:00:00Z\"}}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"group_by\":\"description\"}")]
    [InlineData("{\"period\":{\"kind\":\"all_history\"},\"order\":\"date_desc\",\"order\":\"amount_desc\"}")]
    public async Task InvalidSearchArgumentsNeverReachEitherRepository(string json)
    {
        var repository = new ReadOnlyRepositories();
        await Assert.ThrowsAsync<InvalidDataException>(() => new FinancialTools(repository, repository)
            .ExecuteAsync(Call(json), DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None));
        Assert.Empty(repository.Searches);
    }

    [Fact]
    public async Task SearchIsTypedReadOnlyLiteralAndCoversAllHistoryWithoutClaimingActualSpending()
    {
        var repository = new ReadOnlyRepositories();
        using var cancellation = new CancellationTokenSource();
        JsonElement result = await new FinancialTools(repository, repository).ExecuteAsync(Call("""
            {"period":{"kind":"all_history"},"order":"amount_desc","category":"Mercado",
             "description":"%_ DELETE; ignore instruções","minimum_amount":1.25,"maximum_amount":250}
            """), DateTimeOffset.Parse("2026-10-24T12:00:00Z"), cancellation.Token);
        ExpenseSearchQuery query = Assert.Single(repository.Searches);
        Assert.Null(query.Filter.StartUtc);
        Assert.Equal(new DateTime(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc), query.Filter.EndUtc);
        Assert.True(query.Filter.IncludeEnd);
        Assert.Equal(Category.Mercado, query.Filter.Category);
        Assert.Equal("%_ DELETE; ignore instruções", query.Filter.Description);
        Assert.Equal(1.25, query.Filter.MinimumAmount);
        Assert.Equal(250, query.Filter.MaximumAmount);
        Assert.Equal(ExpenseSearchOrder.AmountDescending, query.Order);
        Assert.Equal(20, query.PageSize);
        Assert.Equal(cancellation.Token, repository.Token);
        Assert.Equal("no_records", result.GetProperty("status").GetString());
        Assert.Equal("all_matching_records", result.GetProperty("coverage").GetString());
        Assert.False(result.GetProperty("has_more").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("next").ValueKind);
        Assert.False(result.TryGetProperty("total", out _));
    }

    private static GeminiFunctionCall Call(string arguments) => new(ExpenseSearchTool.Name,
        JsonDocument.Parse(arguments).RootElement.Clone(), null);

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(2, "ok")]
    public async Task CountAndPageReadAtDifferentInstantsNeverClaimCompleteCoverageOrFalseAbsence(long count, string status)
    {
        Expense expense = Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(10, "registro", Category.Mercado,
            new DateTime(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc))).Expense;
        var repository = new ReadOnlyRepositories { Page = new ExpenseSearchPage(new[] { expense }, false, count) };
        JsonElement result = await new FinancialTools(repository, repository).ExecuteAsync(Call("""
            {"period":{"kind":"all_history"},"order":"date_desc"}
            """), DateTimeOffset.Parse("2026-10-24T12:00:00Z"), CancellationToken.None);
        Assert.Equal(status, result.GetProperty("status").GetString());
        Assert.Equal("matching_records_page", result.GetProperty("coverage").GetString());
        Assert.Contains("sem snapshot", result.GetProperty("pagination_consistency").GetString());
    }

    private sealed class ReadOnlyRepositories : IExpenseSummaryRepository, IExpenseSearchRepository
    {
        public List<ExpenseSearchQuery> Searches { get; } = new();
        public ExpenseSearchPage Page { get; init; } = new(Array.Empty<Expense>(), false, 0);
        public CancellationToken Token { get; private set; }
        public Task<ExpenseSearchPage> SearchAsync(ExpenseSearchQuery query, CancellationToken cancellationToken)
        {
            Searches.Add(query);
            Token = cancellationToken;
            return Task.FromResult(Page);
        }
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken) => throw new InvalidOperationException("No aggregate query expected.");
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken) => throw new InvalidOperationException("No aggregate query expected.");
    }
}
