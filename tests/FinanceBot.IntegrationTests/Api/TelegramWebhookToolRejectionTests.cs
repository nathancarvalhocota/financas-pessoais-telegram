using System.Net;
using System.Text.Json.Nodes;
using FinanceBot.Api.Ai;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Fact]
    public async Task Ai_LastCycleAgainstTheOneBeforeIt_UsesHistoricalCyclesAndDeliversPlainText()
    {
        const string answer = "De 15/09 a 14/10/2026 foram R$ 150,00 registrados, contra R$ 100,00 de 15/08 a 14/09. A diferença registrada foi R$ 50,00 (50%). Mercado concentrou a diferença; os registros não permitem inferir motivos pessoais.";
        var gemini = new ScriptedAi();
        gemini.Handler = (call, _, contents, _) =>
        {
            if (call == 1) return Task.FromResult(SearchTurn((ExpenseComparisonTool.Name, JsonNode.Parse("""
                {"current_period":{"kind":"billing_cycle","offset":-1},"previous_period":{"kind":"billing_cycle","offset":-2}}
                """)!.AsObject())));
            Assert.Equal(2, call);
            var result = contents[^1].GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("response");
            Assert.Equal("2026-09-15", result.GetProperty("current").GetProperty("period").GetProperty("requested_start_local").GetString());
            Assert.Equal("2026-08-15", result.GetProperty("previous").GetProperty("period").GetProperty("requested_start_local").GetString());
            Assert.Equal(150, result.GetProperty("current").GetProperty("amount").GetProperty("total").GetDouble());
            Assert.Equal(100, result.GetProperty("previous").GetProperty("amount").GetProperty("total").GetDouble());
            Assert.Equal(50, result.GetProperty("change").GetProperty("percent").GetDouble());
            return Task.FromResult(FinalAi(answer));
        };
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>();
            foreach (var item in new[] { (150.0, "2026-09-20T12:00:00Z"), (100.0, "2026-08-20T12:00:00Z"), (900.0, "2026-10-20T12:00:00Z") })
                context.Expenses.Add(Assert.IsType<ExpenseCreationResult.Success>(
                    Expense.Create(item.Item1, "PRIVATE_DESCRIPTION", Category.Mercado,
                        DateTimeOffset.Parse(item.Item2).UtcDateTime)).Expense);
            await context.SaveChangesAsync();
        }
        using var response = await SendAiAsync(client, 82003, "/ai porque eu gastei mais no ciclo passado do que no ciclo antes dele?",
            DateTimeOffset.Parse("2026-10-24T12:00:00Z").ToUnixTimeSeconds());
        await WaitForAiCompleted(factory, 1);
        Assert.Equal(answer, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        Assert.Equal(2, gemini.Calls.Count);
        Assert.DoesNotContain("PRIVATE_", string.Join("\n", factory.Logs.Entries));
    }

    [Theory]
    [InlineData("expense_comparison", "{\"current_period\":{\"kind\":\"PRIVATE_UNSUPPORTED_PERIOD\"},\"previous_period\":{\"kind\":\"previous_cycle\"}}", "UnsupportedPeriod", "kind")]
    [InlineData("expense_comparison", "{\"current_period\":{\"kind\":\"previous_cycle\",\"offset\":-1},\"previous_period\":{\"kind\":\"previous_cycle\"}}", "InvalidField", "offset")]
    [InlineData("expense_comparison", "{\"PRIVATE_UNKNOWN_FIELD\":\"PRIVATE_VALUE\"}", "InvalidField", null)]
    [InlineData("expense_comparison", "{\"current_period\":{\"kind\":\"previous_cycle\"}}", "MissingComparisonPeriod", "previous_period")]
    public async Task Ai_RejectedArgumentsExplainHowToRephraseAndLogOnlyControlledValidationDetails(
        string name, string json, string code, string? field)
    {
        var gemini = new ScriptedAi { Handler = (_, _, _, _) => Task.FromResult(SearchTurn((name, JsonNode.Parse(json)!.AsObject()))) };
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 82001, "/ai PRIVATE_QUESTION");
        await WaitForAiCompleted(factory, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(gemini.Calls);
        string text = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("parâmetros", text);
        Assert.Contains("/ai Compare", text);
        Assert.DoesNotContain("Não tenho", text);
        var completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Equal(name, completed.Properties["ToolName"]);
        Assert.Equal(code, completed.Properties["ValidationCode"]);
        Assert.Equal(field, completed.Properties["ValidationField"]);
        Assert.Equal("invalid_tool_arguments", completed.Properties["FailureReason"]);
        Assert.DoesNotContain("PRIVATE_", string.Join("\n", factory.Logs.Entries));
    }

    [Fact]
    public async Task Ai_UnsupportedToolExplainsAvailableQueriesWithoutRetryOrLoggingInventedName()
    {
        var gemini = new ScriptedAi { Handler = (_, _, _, _) => Task.FromResult(SearchTurn(("PRIVATE_UNKNOWN_TOOL", new JsonObject()))) };
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 82002, "/ai PRIVATE_QUESTION");
        await WaitForAiCompleted(factory, 1);

        Assert.Single(gemini.Calls);
        string text = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("ferramenta disponível", text);
        Assert.Contains("/ai Quanto gastei", text);
        Assert.Contains("/info", text);
        var completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Equal("tool_unavailable", completed.Properties["FailureReason"]);
        Assert.Equal("unsupported", completed.Properties["ToolName"]);
        Assert.Equal("UnsupportedTool", completed.Properties["ValidationCode"]);
        Assert.DoesNotContain("PRIVATE_", string.Join("\n", factory.Logs.Entries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ai_RejectionGuidanceUsesOnlyRemainingDeadlineAndNeverRegenerates(bool unavailable)
    {
        var clock = new AiClock();
        var gemini = new ScriptedAi
        {
            Handler = (_, _, _, _) =>
            {
                clock.Advance(TimeSpan.FromSeconds(55));
                return Task.FromResult(SearchTurn((unavailable ? "PRIVATE_UNKNOWN_TOOL" : ExpenseComparisonTool.Name,
                    JsonNode.Parse(unavailable ? "{}" : "{\"current_period\":{\"kind\":\"previous_cycle\"}}")!.AsObject())));
            }
        };
        using var factory = AiFactory(gemini, clock);
        var sending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.RecordingTelegramMessageHandler.BeforeResponse = token =>
        {
            sending.SetResult(token);
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 82004, "/ai PRIVATE_QUESTION");
        CancellationToken token = await sending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(6));
        await WaitForAiCompleted(factory, 1);
        Assert.True(token.IsCancellationRequested);
        Assert.Single(gemini.Calls);
        Assert.Equal(unavailable ? AiWorker.UnavailableToolMessage : AiWorker.InvalidArgumentsMessage,
            Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
    }
}
