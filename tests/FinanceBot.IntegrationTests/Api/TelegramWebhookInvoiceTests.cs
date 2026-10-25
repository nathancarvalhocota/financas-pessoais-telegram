using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Endpoints;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Fact]
    public async Task Photo_RegistersAllLinesOnce_WithOriginalTimestampCategoryAndHighestResolution()
    {
        var extraction = new InvoiceExtractionFake(new([
            new(1, "ARROZ T1", "Arroz tipo 1", false, 12.34m, []),
            new(2, "ARROZ T1", null, true, 12.34m, [])], 24.68m, []));
        var photoHttp = new InvoicePhotoHttp();
        using var factory = InvoiceFactory(extraction, photoHttp);
        using HttpClient client = factory.CreateClient();
        var date = new DateTimeOffset(2026, 5, 15, 2, 59, 0, TimeSpan.Zero);

        using HttpResponseMessage response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("mércado", date));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        Assert.Equal("gemini-3.8-flash", Assert.Single(extraction.Models));
        Assert.Equal(2, photoHttp.Requests.Count);
        Assert.Contains("file_id=large", photoHttp.Requests[0]);
        Assert.EndsWith("/photos/large.jpg", photoHttp.Requests[1]);
        using var scope = factory.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(2, saved.Count);
        Assert.All(saved, e => { Assert.True(e.Id > 0); Assert.Equal(12.34, e.Amount); Assert.Equal(Category.Mercado, e.Category); Assert.Equal(date.UtcDateTime, e.DateUtc); });
        Assert.Equal(new[] { "Arroz tipo 1", "ARROZ T1" }, saved.Select(e => e.Description));
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("Categoria: Mercado", report);
        Assert.Contains("Modelo: gemini-3.8-flash", report);
        Assert.Contains("Original: ARROZ T1", report);
        foreach (Expense expense in saved) Assert.Contains($"ID {expense.Id}: {expense.Description}", report);
        Assert.Contains("/listar", report);
        Assert.Equal(2, saved.Count); // The invoice total is not a third product.
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mercado e Uber")]
    [InlineData("/compra 10 Mercado")]
    public async Task Photo_InvalidCaption_DoesNoExternalIoOrModelLookup(string? caption)
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        var photoHttp = new InvoicePhotoHttp();
        var models = new RejectingModelRepository();
        using var factory = InvoiceFactory(extraction, photoHttp, models);
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate(caption));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(photoHttp.Requests);
        Assert.Equal(0, extraction.Calls);
        Assert.Equal(0, models.Accesses);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("categoria na legenda", report);
        foreach (Category category in CategoryCatalog.GetAll()) Assert.Contains(CategoryCatalog.GetDisplayName(category), report);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses);
    }

    [Theory]
    [InlineData(false, 998877, HttpStatusCode.Unauthorized)]
    [InlineData(true, 112233, HttpStatusCode.OK)]
    public async Task Photo_AuthenticationAndAuthorization_PrecedeExtractionAndConfiguration(bool validSecret, long chat, HttpStatusCode status)
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        var photoHttp = new InvoicePhotoHttp();
        var models = new RejectingModelRepository();
        using var factory = InvoiceFactory(extraction, photoHttp, models);
        using HttpClient client = factory.CreateClient();
        if (!validSecret) client.DefaultRequestHeaders.Remove("X-Telegram-Bot-Api-Secret-Token");
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", chatId: chat));
        Assert.Equal(status, response.StatusCode);
        Assert.Empty(photoHttp.Requests);
        Assert.Equal(0, extraction.Calls);
        Assert.Equal(0, models.Accesses);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
    }

    [Fact]
    public async Task Photo_ModelIsCapturedDuringPreparation_AndNextAttemptUsesNewSelection()
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice()) { PauseFirst = true };
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        Task<HttpResponseMessage> first = client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        await extraction.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(first.IsCompleted); // Photos run inside the webhook; no queue acceptance.
        using var change = await SendModelAsync(client, "/model gemini-3.6-flash");
        extraction.Release.TrySetResult();
        using var firstResult = await first;
        using var next = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(new[] { "gemini-3.8-flash", "gemini-3.6-flash" }, extraction.Models);
        Assert.Contains("Modelo: gemini-3.8-flash", factory.RecordingTelegramMessageHandler.SentMessages[1].Text);
        Assert.Contains("Modelo: gemini-3.6-flash", factory.RecordingTelegramMessageHandler.SentMessages[2].Text);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("fraction")]
    [InlineData("negative")]
    [InlineData("long")]
    [InlineData("uncertain")]
    public async Task Photo_ProblematicItemIsRejected_WhileTheValidItemIsRegistered(string kind)
    {
        var item = new InvoiceExtractionItem(2, "Produto", null, false, 10m, []);
        item = kind switch
        {
            "missing" => item with { LineTotal = null },
            "fraction" => item with { LineTotal = 1.001m },
            "negative" => item with { LineTotal = -10m },
            "long" => item with { InterpretedDescription = new string('x', 256) },
            _ => item with { Issues = [InvoiceItemIssue.LineTotalUncertain] }
        };
        using var factory = InvoiceFactory(new InvoiceExtractionFake(new([ValidInvoice().Items[0], item], null, [])), new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("Despesas registradas parcialmente", report);
        Assert.Contains("Itens rejeitados (não registrados)", report);
        Assert.Contains("Item 2", report);
        using var scope = factory.Services.CreateScope();
        Expense saved = Assert.Single(scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses);
        Assert.Equal("ARROZ", saved.Description);
        Assert.Equal(10, saved.Amount);
    }

    [Theory]
    [InlineData("bad_getfile")]
    [InlineData("bad_size")]
    [InlineData("bad_bytes")]
    [InlineData("declared_large")]
    [InlineData("actual_large")]
    public async Task Photo_InvalidFileNeverCallsGeminiOrSaves(string failure)
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        var http = new InvoicePhotoHttp { Failure = failure };
        using var factory = InvoiceFactory(extraction, http);
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, extraction.Calls);
        Assert.Contains("Nenhuma despesa foi salva", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses);
    }

    private static InvoiceExtractionResult ValidInvoice() => new([new(1, "ARROZ", null, false, 10m, [])], 10m, []);

    private static FinanceBotApiFactory InvoiceFactory(InvoiceExtractionFake extraction, InvoicePhotoHttp photoHttp, IModelSelectionRepository? models = null) =>
        new(998877)
        {
            ModelRepository = models,
            AdditionalServices = services =>
            {
                services.RemoveAll<IInvoiceExtractionService>();
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => photoHttp);
            }
        };

    private static TelegramWebhookRequest InvoiceUpdate(string? caption, DateTimeOffset? date = null, long chatId = 998877) => new()
    {
        UpdateId = 1234,
        Message = new()
        {
            Chat = new() { Id = chatId }, Caption = caption, Date = date?.ToUnixTimeSeconds(),
            Photo = [new() { FileId = "large", Width = 1280, Height = 960 }, new() { FileId = "small", Width = 320, Height = 240 }]
        }
    };

    private sealed class InvoiceExtractionFake(InvoiceExtractionResult result) : IInvoiceExtractionService
    {
        public int Calls { get; private set; }
        public bool PauseFirst { get; init; }
        public List<string> Models { get; } = [];
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<InvoiceExtractionResult> ExtractAsync(string model, InvoiceImage image, CancellationToken cancellationToken)
        {
            Calls++;
            Models.Add(model);
            Assert.Equal("image/jpeg", image.MimeType);
            Started.TrySetResult();
            if (PauseFirst && Calls == 1) await Release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    private sealed class InvoicePhotoHttp : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public string? Failure { get; init; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            if (request.RequestUri.AbsolutePath.EndsWith("getFile"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Failure switch
                {
                    "bad_getfile" => "{\"ok\":false,\"description\":\"PRIVATE_TELEGRAM_ERROR\"}",
                    "bad_size" => "{\"ok\":true,\"result\":{\"file_path\":\"photos/large.jpg\",\"file_size\":\"wrong\"}}",
                    "declared_large" => "{\"ok\":true,\"result\":{\"file_path\":\"photos/large.jpg\",\"file_size\":10485761}}",
                    _ => "{\"ok\":true,\"result\":{\"file_path\":\"photos/large.jpg\"}}"
                }) });
            byte[] image = Failure == "actual_large" ? new byte[10 * 1024 * 1024 + 1] : Failure == "bad_bytes" ? [1, 2, 3] : [255, 216, 255, 224, 1, 2, 3];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
        }
    }
}
