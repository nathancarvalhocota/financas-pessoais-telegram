using System.Net;
using System.Net.Http.Json;
using FinanceBot.Api.Endpoints;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    private const string InvoiceDocumentGuidance =
        "Reenvie a nota como FOTO JPEG/PNG, com somente a categoria na legenda (exemplo: Mercado). Nenhuma despesa foi salva.";

    [Theory]
    [InlineData("image/jpeg", "PRIVATE_DOCUMENT.bin")]
    [InlineData("image/png", null)]
    [InlineData("image/gif", null)]
    [InlineData("IMAGE/WEBP", "PRIVATE_DOCUMENT.dat")]
    [InlineData("application/pdf", "PRIVATE_DOCUMENT.bin")]
    [InlineData(" APPLICATION/PDF ; version=1.7", null)]
    [InlineData(null, "PRIVATE_DOCUMENT.JPG")]
    [InlineData("", "PRIVATE_DOCUMENT.heic")]
    [InlineData("application/octet-stream", "PRIVATE_DOCUMENT.PDF")]
    public async Task Photo_DocumentImageOrPdfOnlyGuidesResendingAsPhotoWithoutImportIo(string? mimeType, string? fileName)
    {
        var probe = new InvoiceDocumentProbe();
        using var factory = InvoiceDocumentFactory(probe);
        using HttpClient client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceDocumentUpdate(mimeType, fileName));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(InvoiceDocumentGuidance, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        AssertDocumentDidNotImport(probe);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        Assert.DoesNotContain("PRIVATE_DOCUMENT", string.Join('\n', factory.Logs.Entries));
    }

    [Theory]
    [InlineData("missing", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("wrong", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("multiple", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("valid", 112233, HttpStatusCode.OK)]
    public async Task Photo_DocumentGuidanceRequiresAuthenticationAndAuthorizedChat(string secretMode, long chatId, HttpStatusCode expected)
    {
        var probe = new InvoiceDocumentProbe();
        using var factory = InvoiceDocumentFactory(probe);
        using HttpClient client = factory.CreateClient();
        if (secretMode is "missing" or "wrong") client.DefaultRequestHeaders.Remove("X-Telegram-Bot-Api-Secret-Token");
        if (secretMode == "wrong") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", "wrong-secret");
        if (secretMode == "multiple") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", "second-secret");

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceDocumentUpdate("image/jpeg", "PRIVATE_DOCUMENT.jpg", chatId));

        Assert.Equal(expected, response.StatusCode);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        AssertDocumentDidNotImport(probe);
    }

    [Theory]
    [InlineData("application/zip", "PRIVATE_DOCUMENT.zip")]
    [InlineData("text/plain", "PRIVATE_DOCUMENT.txt")]
    [InlineData("audio/mpeg", "PRIVATE_DOCUMENT.mp3")]
    [InlineData("video/mp4", "PRIVATE_DOCUMENT.mp4")]
    [InlineData(null, "PRIVATE_DOCUMENT.bin")]
    [InlineData(null, null)]
    [InlineData("text/plain", "PRIVATE_DOCUMENT.jpg")]
    public async Task Photo_UnrelatedOrUnidentifiedDocumentsRemainIgnored(string? mimeType, string? fileName)
    {
        var probe = new InvoiceDocumentProbe();
        using var factory = InvoiceDocumentFactory(probe);
        using HttpClient client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceDocumentUpdate(mimeType, fileName));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        AssertDocumentDidNotImport(probe);
    }

    [Theory]
    [InlineData("audio")]
    [InlineData("video")]
    [InlineData("sticker")]
    public async Task Photo_OtherMediaRemainIgnored(string media)
    {
        var probe = new InvoiceDocumentProbe();
        using var factory = InvoiceDocumentFactory(probe);
        using HttpClient client = factory.CreateClient();
        var message = new Dictionary<string, object>
        {
            ["chat"] = new { id = 998877 },
            [media] = new { file_id = "PRIVATE_DOCUMENT_MEDIA" }
        };

        using var response = await client.PostAsJsonAsync("/telegram/webhook", new { message });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        AssertDocumentDidNotImport(probe);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Photo_DocumentGuidanceSendFailureIsAcknowledgedWithoutImportOrRetry(bool transportFailure)
    {
        var probe = new InvoiceDocumentProbe();
        using var factory = InvoiceDocumentFactory(probe);
        factory.RecordingTelegramMessageHandler.FailTransport = transportFailure;
        factory.RecordingTelegramMessageHandler.ResponseStatus = HttpStatusCode.BadGateway;
        using HttpClient client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceDocumentUpdate("application/pdf", "PRIVATE_DOCUMENT.pdf"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(InvoiceDocumentGuidance, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        AssertDocumentDidNotImport(probe);
        string logs = string.Join('\n', factory.Logs.Entries);
        Assert.DoesNotContain("PRIVATE_DOCUMENT", logs);
        Assert.DoesNotContain("test-token-identifiable", logs);
        Assert.DoesNotContain(FinanceBotApiFactory.Secret, logs);
    }

    [Fact]
    public async Task Photo_TextKeepsPrecedenceOverDocumentGuidance()
    {
        var probe = new InvoiceDocumentProbe();
        using var factory = InvoiceDocumentFactory(probe);
        using HttpClient client = factory.CreateClient();
        var update = InvoiceDocumentUpdate("application/pdf", "PRIVATE_DOCUMENT.pdf");
        using var response = await client.PostAsJsonAsync("/telegram/webhook", new TelegramWebhookRequest
        {
            Message = new TelegramMessageRequest { Chat = update.Message!.Chat, Document = update.Message.Document, Text = "/info" }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string text = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("FinanceBot - Comandos disponíveis", text);
        Assert.NotEqual(InvoiceDocumentGuidance, text);
        AssertDocumentDidNotImport(probe);
    }

    [Fact]
    public async Task Photo_ActualPhotoKeepsPrecedenceAndExistingImportBehavior()
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        var update = InvoiceUpdate("Mercado");
        using var response = await client.PostAsJsonAsync("/telegram/webhook", new TelegramWebhookRequest
        {
            Message = new TelegramMessageRequest
            {
                Chat = update.Message!.Chat, Caption = update.Message.Caption, Photo = update.Message.Photo,
                Document = new TelegramDocumentRequest { MimeType = "image/jpeg", FileName = "PRIVATE_DOCUMENT.jpg" }
            }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("ID ", report);
        Assert.NotEqual(InvoiceDocumentGuidance, report);
        using var scope = factory.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
    }

    private static TelegramWebhookRequest InvoiceDocumentUpdate(string? mimeType, string? fileName, long chatId = 998877) => new()
    {
        Message = new TelegramMessageRequest
        {
            Chat = new TelegramChatRequest { Id = chatId },
            Caption = "PRIVATE_DOCUMENT_CAPTION /compra 99, Produto, Mercado",
            Document = new TelegramDocumentRequest { MimeType = mimeType, FileName = fileName }
        }
    };

    private static FinanceBotApiFactory InvoiceDocumentFactory(InvoiceDocumentProbe probe) => new(998877)
    {
        ModelRepository = probe,
        AdditionalServices = services =>
        {
            services.AddSingleton<IInvoiceExtractionService>(probe);
            services.AddSingleton<IExpenseRepository>(probe);
            services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => probe);
        }
    };

    private static void AssertDocumentDidNotImport(InvoiceDocumentProbe probe)
    {
        Assert.Equal(0, probe.ModelCalls);
        Assert.Equal(0, probe.FileCalls);
        Assert.Equal(0, probe.ExtractionCalls);
        Assert.Equal(0, probe.PersistenceCalls);
    }

    private sealed class InvoiceDocumentProbe : HttpMessageHandler, IModelSelectionRepository, IInvoiceExtractionService, IExpenseRepository
    {
        public int ModelCalls { get; private set; }
        public int FileCalls { get; private set; }
        public int ExtractionCalls { get; private set; }
        public int PersistenceCalls { get; private set; }
        public Task<string> GetSelectedModelAsync(CancellationToken cancellationToken) { ModelCalls++; throw new InvalidOperationException("A document must not select a model."); }
        public Task SetSelectedModelAsync(string model, CancellationToken cancellationToken) { ModelCalls++; throw new InvalidOperationException("A document must not change a model."); }
        public Task<InvoiceExtractionResult> ExtractAsync(string model, InvoiceImage image, CancellationToken cancellationToken) { ExtractionCalls++; throw new InvalidOperationException("A document must not be extracted."); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) { FileCalls++; throw new InvalidOperationException("A document must not be downloaded."); }
        public Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken) { PersistenceCalls++; throw new InvalidOperationException("A document must not write expenses."); }
        public Task AddAsync(Expense expense, CancellationToken cancellationToken) { PersistenceCalls++; throw new InvalidOperationException("A document must not write expenses."); }
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime start, DateTime end, CancellationToken cancellationToken) { PersistenceCalls++; throw new InvalidOperationException("A document must not query expenses."); }
        public Task<Expense?> FindByIdAsync(int id, CancellationToken cancellationToken) { PersistenceCalls++; throw new InvalidOperationException("A document must not query expenses."); }
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) { PersistenceCalls++; throw new InvalidOperationException("A document must not delete expenses."); }
    }
}
