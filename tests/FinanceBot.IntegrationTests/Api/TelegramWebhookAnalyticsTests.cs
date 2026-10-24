using System.Net;
using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Fact]
    public async Task Ai_CombinesCategoriesSeriesAndDistinctAveragesInOneIndependentReadOnlyAnswer()
    {
        const string answer = "De 15 a 24/10/2026 às 09h, parcial: R$ 30,00. Uber: 66,67%; Mercado: 33,33%. " +
            "Semanas de 12 e 19/10, ambas parciais: R$ 10,00 e R$ 20,00. Média diária R$ 3,00 = R$ 30,00 / 10 dias, " +
            "incluindo dias sem registros e hoje parcial. Mercado por dia com registros: R$ 10,00 / 1 dia = R$ 10,00.";
        var gemini = new ScriptedAi();
        gemini.Handler = (call, _, contents, _) =>
        {
            if (call == 1) return Task.FromResult(AnalyticsTurn(
                """{"period":{"kind":"current_cycle"},"group_by":"category"}""",
                """{"period":{"kind":"current_cycle"},"group_by":"week","average":"daily"}"""));
            JsonElement parts = contents[^1].GetProperty("parts");
            if (call == 2)
            {
                Assert.Equal(2, parts.GetArrayLength());
                JsonElement categories = parts[0].GetProperty("functionResponse").GetProperty("response");
                Assert.Equal(30, categories.GetProperty("total").GetDouble());
                Assert.Equal("Uber", categories.GetProperty("groups")[0].GetProperty("category").GetString());
                Assert.Equal("66,67%", categories.GetProperty("groups")[0].GetProperty("participation_formatted").GetString());
                JsonElement series = parts[1].GetProperty("functionResponse").GetProperty("response");
                Assert.Equal(2, series.GetProperty("groups").GetArrayLength());
                Assert.Equal("2026-10-12", series.GetProperty("groups")[0].GetProperty("bucket_start_local").GetString());
                Assert.Equal("2026-10-24T09:00:00-03:00", series.GetProperty("groups")[1].GetProperty("observed_end_local").GetString());
                Assert.All(series.GetProperty("groups").EnumerateArray(), group => Assert.True(group.GetProperty("partial_bucket").GetBoolean()));
                JsonElement average = series.GetProperty("average");
                Assert.Equal(10, average.GetProperty("denominator").GetInt64());
                Assert.Equal("R$ 3,00", average.GetProperty("value_brl").GetString());
                Assert.True(average.GetProperty("today_partial").GetBoolean());
                return Task.FromResult(AnalyticsTurn("""{"period":{"kind":"current_cycle"},"category":"Mercado","average":"active_day"}"""));
            }
            Assert.Equal(3, call);
            JsonElement filtered = parts[0].GetProperty("functionResponse").GetProperty("response");
            Assert.Equal(1, filtered.GetProperty("average").GetProperty("denominator").GetInt64());
            Assert.Equal("R$ 10,00", filtered.GetProperty("average").GetProperty("value_brl").GetString());
            return Task.FromResult(FinalAi(answer));
        };
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        DateTime reference = new(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc);
        using (IServiceScope seed = factory.Services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<FinanceBotDbContext>();
            foreach (var (amount, category, date) in new[] { (10.0, Category.Mercado, reference.AddDays(-8)), (20.0, Category.Uber, reference), (100.0, Category.Uber, reference.AddTicks(1)) })
                context.Expenses.Add(Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(amount, "PRIVATE_ANALYTICS_DESCRIPTION", category, date)).Expense);
            await context.SaveChangesAsync();
        }
        using var accepted = await SendAiAsync(client, 18, "/ai PRIVATE_ANALYTICS_QUESTION", new DateTimeOffset(reference).ToUnixTimeSeconds());
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        await WaitForAiCompleted(factory, 1);
        Assert.Equal(3, gemini.Calls.Count);
        Assert.Equal(answer, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        Assert.DoesNotContain("PRIVATE_ANALYTICS", string.Join("\n", factory.Logs.Entries));
        using IServiceScope verify = factory.Services.CreateScope();
        Assert.Equal(3, await verify.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
    }

    private static GeminiTurn AnalyticsTurn(params string[] arguments)
    {
        GeminiFunctionCall[] calls = arguments.Select((json, index) => new GeminiFunctionCall(FinancialTools.Name,
            JsonDocument.Parse(json).RootElement.Clone(), "analytics-" + index)).ToArray();
        JsonElement content = JsonSerializer.SerializeToElement(new
        {
            role = "model", parts = calls.Select(call => new { functionCall = new { name = call.Name, args = call.Arguments, id = call.Id } }).ToArray()
        });
        return new GeminiTurn(content, calls, null);
    }
}
