using System.Net;
using System.Net.Http.Json;
using FinanceBot.Api.Endpoints;
using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Theory]
    [InlineData("gemini-3.8-flash")]
    [InlineData("gemini-3.6-flash")]
    [InlineData("gemini-3.5-flash-lite")]
    [InlineData("gemini-3.1-flash-lite")]
    public async Task PostWebhook_ModelSelection_IsGlobalAndSurvivesHostRecreation(string model)
    {
        string database = Guid.NewGuid().ToString();
        var root = new InMemoryDatabaseRoot();
        using (var factory = new FinanceBotApiFactory(998877, 112233) { DatabaseName = database, DatabaseRoot = root })
        {
            using HttpClient client = factory.CreateClient();
            using var query = await SendModelAsync(client, "/model");
            Assert.Equal(HttpStatusCode.OK, query.StatusCode);
            Assert.Equal("Modelo global selecionado: gemini-3.8-flash\n\n" + ModelUsage, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);

            using var change = await SendModelAsync(client, $"/model {model}");
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
            Assert.Equal($"Modelo global alterado para {model}. A seleção é compartilhada por todos os chats autorizados.", factory.RecordingTelegramMessageHandler.SentMessages[^1].Text);

            using var otherChat = await SendModelAsync(client, "/model", 112233);
            Assert.Equal(HttpStatusCode.OK, otherChat.StatusCode);
            Assert.Equal($"Modelo global selecionado: {model}\n\n" + ModelUsage, factory.RecordingTelegramMessageHandler.SentMessages[^1].Text);
            Assert.Equal(112233, factory.RecordingTelegramMessageHandler.SentMessages[^1].ChatId);
        }

        using var recreated = new FinanceBotApiFactory(998877) { DatabaseName = database, DatabaseRoot = root };
        using HttpClient recreatedClient = recreated.CreateClient();
        using var afterRestart = await SendModelAsync(recreatedClient, "/model");
        Assert.Equal(HttpStatusCode.OK, afterRestart.StatusCode);
        Assert.Equal($"Modelo global selecionado: {model}\n\n" + ModelUsage, Assert.Single(recreated.RecordingTelegramMessageHandler.SentMessages).Text);
        using var scope = recreated.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>();
        Assert.Equal(model, Assert.Single(await context.ModelSelections.ToListAsync()).Model);
        Assert.Empty(await context.Expenses.ToListAsync());
        Assert.Empty(await context.CategoryLimits.ToListAsync());
    }

    [Theory]
    [InlineData("/model unknown")]
    [InlineData("/model gemini-3.8-flash extra")]
    [InlineData("/model@FinanceBot")]
    public async Task PostWebhook_InvalidModel_DoesNotReadOrWriteConfiguration(string text)
    {
        var repository = new RejectingModelRepository();
        using var factory = new FinanceBotApiFactory(998877) { ModelRepository = repository };
        using HttpClient client = factory.CreateClient();
        using var response = await SendModelAsync(client, text);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(ModelUsage, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        Assert.Equal(0, repository.Accesses);
    }

    [Theory]
    [InlineData("/model", "missing", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("/model gemini-3.6-flash", "wrong", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("/model", "multiple", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("/model", "valid", 112233, HttpStatusCode.OK)]
    [InlineData("/model gemini-3.6-flash", "valid", 112233, HttpStatusCode.OK)]
    public async Task PostWebhook_ModelAuthenticationAndAuthorization_PrecedeConfigurationAccess(
        string text, string authentication, long chatId, HttpStatusCode expected)
    {
        var repository = new RejectingModelRepository();
        using var factory = new FinanceBotApiFactory(998877) { ModelRepository = repository };
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Remove("X-Telegram-Bot-Api-Secret-Token");
        if (authentication == "valid") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", FinanceBotApiFactory.Secret);
        if (authentication == "wrong") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", "wrong");
        if (authentication == "multiple") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", new[] { FinanceBotApiFactory.Secret, FinanceBotApiFactory.Secret });
        using var response = await SendModelAsync(client, text, chatId);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(0, repository.Accesses);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
    }

    [Fact]
    public async Task PostWebhook_FailedModelSave_DoesNotSendFalseConfirmationOrLogExceptionContents()
    {
        var repository = new RejectingModelRepository();
        using var factory = new FinanceBotApiFactory(998877) { ModelRepository = repository };
        using HttpClient client = factory.CreateClient();

        await Assert.ThrowsAsync<InvalidOperationException>(() => SendModelAsync(client, "/model gemini-3.6-flash"));

        Assert.Equal(1, repository.Accesses);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        Assert.DoesNotContain("MODEL_EXCEPTION_PRIVATE", string.Join("\n", factory.Logs.Entries));
    }

    [Fact]
    public async Task PostWebhook_InfoAndLogs_RecognizeModelWithoutLoggingArguments()
    {
        using var factory = new FinanceBotApiFactory(998877);
        using HttpClient client = factory.CreateClient();
        using var help = await SendModelAsync(client, "/info");
        string info = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("/model [<modelo>]", info);
        foreach (string model in ModelCatalog.Models) Assert.Contains(model, info);
        Assert.Contains("categoria na legenda", info);
        Assert.Contains("gravação incerta", info);
        Assert.Contains("/listar", info);
        using var invalid = await SendModelAsync(client, "/model MODEL_ARGUMENT_PRIVATE");
        var completed = factory.Logs.Events.Last(log => log.EventId.Name == "TelegramWebhookCompleted");
        Assert.Equal("/model", completed.Properties["Command"]);
        Assert.DoesNotContain("MODEL_ARGUMENT_PRIVATE", string.Join("\n", factory.Logs.Entries));
    }

    private const string ModelUsage = "Uso correto: /model ou /model <modelo>\n\nModelos disponíveis:\n" +
        "gemini-3.8-flash\ngemini-3.6-flash\ngemini-3.5-flash-lite\ngemini-3.1-flash-lite";

    private static Task<HttpResponseMessage> SendModelAsync(HttpClient client, string text, long chatId = 998877) =>
        client.PostAsJsonAsync("/telegram/webhook", new TelegramWebhookRequest
        {
            Message = new TelegramMessageRequest { Chat = new TelegramChatRequest { Id = chatId }, Text = text }
        });

    private sealed class RejectingModelRepository : IModelSelectionRepository
    {
        public int Accesses { get; private set; }
        public Task<string> GetSelectedModelAsync(CancellationToken cancellationToken)
        {
            Accesses++;
            throw new InvalidOperationException("MODEL_EXCEPTION_PRIVATE");
        }
        public Task SetSelectedModelAsync(string model, CancellationToken cancellationToken)
        {
            Accesses++;
            throw new InvalidOperationException("MODEL_EXCEPTION_PRIVATE");
        }
    }
}
