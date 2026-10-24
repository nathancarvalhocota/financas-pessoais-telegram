using System.Text.Json;
using System.Text.Json.Nodes;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using FinanceBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceBot.IntegrationTests.Infrastructure;

public sealed class ExpenseSearchRepositoryTests
{
    private static readonly DateTime Reference = new(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("date_asc", 1)]
    [InlineData("date_desc", 2)]
    [InlineData("amount_asc", 1)]
    [InlineData("amount_asc", 2)]
    [InlineData("amount_desc", 1)]
    [InlineData("amount_desc", 3)]
    public async Task PagesPreserveRawKeysTiesAndAllLegacyRowsWithoutLossOrDuplicates(string order, int pageSize)
    {
        await using var context = Context();
        double[] amounts = { 12.341, double.NaN, 12.344, double.PositiveInfinity, -1, double.NegativeInfinity, 12.341, 0 };
        var seeded = new List<Expense>();
        for (int index = 0; index < amounts.Length; index++)
            seeded.Add(Seed(context, amounts[index], "legado", Category.Mercado, Reference.AddTicks(-100 + index / 2)));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var tools = Tools(context);
        var arguments = JsonNode.Parse("""{"period":{"kind":"all_history"}}""")!.AsObject();
        arguments["order"] = order;
        arguments["page_size"] = pageSize;
        var received = new List<int>();
        int pages = 0;
        do
        {
            JsonElement result = await Execute(tools, arguments);
            Assert.Equal(amounts.Length, result.GetProperty("matching_count").GetInt64());
            Assert.Equal("matching_records_page", result.GetProperty("coverage").GetString());
            Assert.False(result.TryGetProperty("total", out _));
            JsonElement[] items = result.GetProperty("items").EnumerateArray().ToArray();
            Assert.InRange(items.Length, 1, pageSize);
            foreach (JsonElement item in items)
            {
                int id = item.GetProperty("id").GetInt32();
                received.Add(id);
                Expense source = seeded.Single(expense => expense.Id == id);
                if (double.IsFinite(source.Amount)) Assert.Equal(source.Amount, item.GetProperty("amount").GetDouble());
                else
                {
                    Assert.Equal(JsonValueKind.Null, item.GetProperty("amount").ValueKind);
                    Assert.Equal(JsonValueKind.Null, item.GetProperty("amount_brl").ValueKind);
                    Assert.Equal("non_finite_legacy_amount", item.GetProperty("amount_status").GetString());
                    Assert.Equal("unreliable_legacy_data", result.GetProperty("status").GetString());
                }
            }
            pages++;
            if (!result.GetProperty("has_more").GetBoolean())
            {
                Assert.Equal(JsonValueKind.Null, result.GetProperty("next").ValueKind);
                break;
            }
            arguments["after"] = JsonNode.Parse(result.GetProperty("next").GetRawText());
            Assert.True(pages < 20, "Pagination must advance.");
        } while (true);
        IEnumerable<Expense> expected = order switch
        {
            "date_asc" => seeded.OrderBy(expense => expense.DateUtc).ThenBy(expense => expense.Id),
            "date_desc" => seeded.OrderByDescending(expense => expense.DateUtc).ThenBy(expense => expense.Id),
            "amount_asc" => seeded.OrderBy(expense => double.IsFinite(expense.Amount) ? 0 : 1)
                .ThenBy(expense => double.IsFinite(expense.Amount) ? expense.Amount : 0).ThenBy(expense => expense.Id),
            _ => seeded.OrderBy(expense => double.IsFinite(expense.Amount) ? 0 : 1)
                .ThenByDescending(expense => double.IsFinite(expense.Amount) ? expense.Amount : 0).ThenBy(expense => expense.Id)
        };
        Assert.Equal(expected.Select(expense => expense.Id), received);
        Assert.Equal(amounts.Length, received.Distinct().Count());
        Assert.Empty(context.ChangeTracker.Entries());
        Assert.Equal(amounts.Length, await context.Expenses.CountAsync());
    }

    [Theory]
    [InlineData("minimum_amount")]
    [InlineData("maximum_amount")]
    public async Task FiniteRangeSemanticsAreSharedWithTotalsAndEveryReturnedCursorIsAccepted(string bound)
    {
        await using var context = Context();
        foreach (double amount in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 10, 10, 10 })
            Seed(context, amount, "%_ literal", Category.Mercado, Reference);
        Seed(context, 10, "%_ literal", Category.Uber, Reference);
        Seed(context, 10, "literal", Category.Mercado, Reference);
        Seed(context, 10, "%_ LITERAL", Category.Mercado, Reference);
        Seed(context, 10, "%_ literal", Category.Mercado, Reference.AddTicks(1));
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var args = JsonNode.Parse("""
            {"period":{"kind":"all_history"},"order":"amount_desc","category":"Mercado","description":"%_ literal","page_size":1}
            """)!.AsObject();
        args[bound] = 10;
        var tools = Tools(context);
        var ids = new List<int>();
        for (int index = 0; index < 3; index++)
        {
            JsonElement page = await Execute(tools, args);
            Assert.Equal(3, page.GetProperty("matching_count").GetInt64());
            Assert.Contains("finitas", page.GetProperty("amount_range_semantics").GetString());
            ids.Add(Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
            Assert.Equal(index < 2, page.GetProperty("has_more").GetBoolean());
            if (index < 2) args["after"] = JsonNode.Parse(page.GetProperty("next").GetRawText());
        }
        Assert.Equal(3, ids.Distinct().Count());
        args.Remove("after");
        args.Remove("order");
        args.Remove("page_size");
        JsonElement totals = await tools.ExecuteAsync(new GeminiFunctionCall(FinancialTools.Name,
            JsonSerializer.SerializeToElement(args), null), Reference, CancellationToken.None);
        Assert.Equal(3, totals.GetProperty("count").GetInt64());
        Assert.Equal(30, totals.GetProperty("total").GetDouble());
        Assert.Contains("finitas", totals.GetProperty("amount_range_semantics").GetString());
    }

    [Fact]
    public async Task OldHistoryAndHistoricalUtcBoundariesUseSameLiteralFiltersAndCountAsTotals()
    {
        await using var context = Context();
        DateTime start = new(2019, 2, 16, 2, 0, 0, DateTimeKind.Utc);
        DateTime end = new(2019, 2, 18, 3, 0, 0, DateTimeKind.Utc);
        Seed(context, 3, "literal", Category.Mercado, start.AddTicks(-1));
        Expense first = Seed(context, 3, "literal", Category.Mercado, start);
        Expense last = Seed(context, 5, "literal", Category.Mercado, end.AddTicks(-1));
        Seed(context, 4, "literal", Category.Mercado, end);
        Seed(context, 4, "literal", Category.Uber, start);
        Seed(context, 4, "LITERAL", Category.Mercado, start);
        Seed(context, 6, "literal", Category.Mercado, start);
        await context.SaveChangesAsync();
        var args = JsonNode.Parse("""
            {"period":{"kind":"date_range","start":"2019-02-16","end":"2019-02-17"},"order":"date_asc",
             "category":"Mercado","description":"literal","minimum_amount":3,"maximum_amount":5}
            """)!.AsObject();
        JsonElement result = await Execute(Tools(context), args);
        Assert.Equal(new[] { first.Id, last.Id }, result.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetInt32()));
        Assert.Equal(2, result.GetProperty("matching_count").GetInt64());
        Assert.Equal("all_matching_records", result.GetProperty("coverage").GetString());
        Assert.Equal(start, result.GetProperty("observed_start_utc").GetDateTime());
        Assert.Equal(end, result.GetProperty("observed_end_utc").GetDateTime());
        Assert.False(result.GetProperty("observed_end_inclusive").GetBoolean());
    }

    [Theory]
    [InlineData("order")]
    [InlineData("period")]
    [InlineData("category")]
    [InlineData("description")]
    [InlineData("minimum_amount")]
    [InlineData("maximum_amount")]
    [InlineData("reference")]
    [InlineData("id")]
    [InlineData("date")]
    [InlineData("missing_date")]
    [InlineData("unknown_field")]
    [InlineData("duplicate_field")]
    public async Task CursorChangesAreRejectedBeforeAnyRepositoryCall(string mutation)
    {
        await using var context = Context();
        Seed(context, 5, "literal", Category.Mercado, Reference.AddTicks(-10));
        Seed(context, 5, "literal", Category.Mercado, Reference.AddTicks(-9));
        await context.SaveChangesAsync();
        var args = JsonNode.Parse("""{"period":{"kind":"all_history"},"order":"date_asc","page_size":1}""")!.AsObject();
        JsonElement page = await Execute(Tools(context), args);
        args["after"] = JsonNode.Parse(page.GetProperty("next").GetRawText());
        DateTime reference = Reference;
        switch (mutation)
        {
            case "order": args["order"] = "date_desc"; break;
            case "period": args["period"] = JsonNode.Parse("""{"kind":"current_cycle"}"""); break;
            case "category": args["category"] = "Mercado"; break;
            case "description": args["description"] = "literal"; break;
            case "minimum_amount": args["minimum_amount"] = 0; break;
            case "maximum_amount": args["maximum_amount"] = 10; break;
            case "reference": reference = reference.AddTicks(1); break;
            case "id": args["after"]!["id"] = 0; break;
            case "date": args["after"]!["date_utc"] = Reference.AddDays(1).ToString("O"); break;
            case "missing_date": args["after"]!.AsObject().Remove("date_utc"); break;
            case "unknown_field": args["after"]!["sql"] = "SELECT"; break;
        }
        var never = new NeverSearch();
        var tools = new FinancialTools(new ExpenseSummaryRepository(context), never);
        string json = args.ToJsonString();
        if (mutation == "duplicate_field") json = json.Replace("\"id\":", "\"id\":123,\"id\":", StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => tools.ExecuteAsync(new GeminiFunctionCall(ExpenseSearchTool.Name,
            JsonDocument.Parse(json).RootElement.Clone(), null), reference, CancellationToken.None));
        Assert.False(never.Called);
    }

    [Theory]
    [InlineData(ExpenseSearchOrder.DateAscending, false)]
    [InlineData(ExpenseSearchOrder.DateDescending, false)]
    [InlineData(ExpenseSearchOrder.AmountAscending, false)]
    [InlineData(ExpenseSearchOrder.AmountDescending, false)]
    [InlineData(ExpenseSearchOrder.AmountAscending, true)]
    [InlineData(ExpenseSearchOrder.AmountDescending, true)]
    public void ActualKeysetQueryTranslatesToPostgreSqlWithoutConnection(ExpenseSearchOrder order, bool nonFiniteCursor)
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>()
            .UseNpgsql("Host=unused;Database=unused;Username=unused;Password=unused").Options;
        using var context = new FinanceBotDbContext(options);
        var filter = new ExpenseSummaryFilter(Reference.AddYears(-20), Reference, true, Category.Mercado, "%_\\ literal", 1, 30);
        var cursor = new ExpenseSearchCursor(42, Reference.AddTicks(-10), nonFiniteCursor ? null : 12.341);
        string sql = ExpenseSearchRepository.CreateQuery(context, new ExpenseSearchQuery(filter, order, 2, cursor)).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
        Assert.DoesNotContain("OFFSET", sql);
        Assert.Contains(".id >", sql);
        Assert.Contains(".data <=", sql);
        Assert.Contains(".data >=", sql);
        Assert.Contains(".descricao LIKE", sql);
        Assert.Contains(".categoria =", sql);
        Assert.Contains(".valor >=", sql);
        if (order is ExpenseSearchOrder.AmountAscending or ExpenseSearchOrder.AmountDescending)
        {
            Assert.Contains("CASE", sql);
            Assert.Contains("ELSE 0", sql);
        }
        else Assert.Contains(".data =", sql);
        string exclusive = ExpenseSearchRepository.CreateQuery(context,
            new ExpenseSearchQuery(filter with { IncludeEnd = false }, order, 2)).ToQueryString();
        Assert.Contains(".data <", exclusive);
    }

    private static FinanceBotDbContext Context() => new(new DbContextOptionsBuilder<FinanceBotDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
    private static FinancialTools Tools(FinanceBotDbContext context) => new(new ExpenseSummaryRepository(context), new ExpenseSearchRepository(context));
    private static Task<JsonElement> Execute(FinancialTools tools, JsonObject args) => tools.ExecuteAsync(
        new GeminiFunctionCall(ExpenseSearchTool.Name, JsonSerializer.SerializeToElement(args), null), Reference, CancellationToken.None);
    private static Expense Seed(FinanceBotDbContext context, double amount, string description, Category category, DateTime date)
    {
        Expense expense = Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(1, description, category, date)).Expense;
        context.Expenses.Add(expense);
        context.Entry(expense).Property(item => item.Amount).CurrentValue = amount;
        return expense;
    }
    private sealed class NeverSearch : IExpenseSearchRepository
    {
        public bool Called { get; private set; }
        public Task<ExpenseSearchPage> SearchAsync(ExpenseSearchQuery query, CancellationToken cancellationToken)
        {
            Called = true;
            throw new InvalidOperationException("Invalid continuation reached persistence.");
        }
    }
}
