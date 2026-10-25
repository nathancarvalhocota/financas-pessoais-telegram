using System.Net;
using System.Net.Http.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using FinanceBot.Infrastructure.Repositories;
using FinanceBot.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Photo_ProviderUnavailableLogsCapturedModelAndSafeGuidanceEvenWhenNoticeFails(bool noticeFails)
    {
        var provider = new InvoiceFaultProvider("unavailable");
        using var factory = InvoiceFaultFactory(provider);
        using HttpClient client = factory.CreateClient();
        using var selection = await SendModelAsync(client, "/model gemini-3.1-flash-lite");
        if (noticeFails) factory.RecordingTelegramMessageHandler.ResponseStatus = HttpStatusCode.BadGateway;

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, provider.Calls);
        CapturedLog completed = InvoiceCompletion(factory);
        Assert.Equal(InvoiceRegistrationState.NotSaved, completed.Properties["Registration"]);
        Assert.Equal("provider", completed.Properties["FailureStage"]);
        Assert.Equal(503, completed.Properties["StatusCode"]);
        Assert.Equal("provider_unavailable", completed.Properties["Reason"]);
        Assert.Equal("gemini-3.1-flash-lite", completed.Properties["Model"]);
        string detail = Assert.IsType<string>(completed.Properties["FailureDetail"]);
        Assert.Contains("temporarily unavailable", detail);
        Assert.Contains("overloaded", detail);
        Assert.Contains("/model", detail);
        Assert.Equal(noticeFails ? "failed" : "http_accepted", completed.Properties["Delivery"]);
        Assert.Equal(noticeFails ? (object)502 : null, completed.Properties["DeliveryStatusCode"]);
        string report = factory.RecordingTelegramMessageHandler.SentMessages.Last().Text;
        Assert.Contains("temporariamente indisponível", report);
        Assert.Contains("503", report);
        Assert.Contains("/model", report);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        AssertInvoicePrivateLogs(factory);
    }

    [Theory]
    [InlineData("Invoice:MaximumImageBytes", "0")]
    [InlineData("Invoice:MaximumRequestBytes", "0")]
    [InlineData("Invoice:MaximumResponseBytes", "0")]
    [InlineData("Invoice:MaximumItems", "0")]
    [InlineData("Invoice:PreparationTimeoutSeconds", "0")]
    [InlineData("Invoice:PersistenceTimeoutSeconds", "0")]
    [InlineData("Invoice:DeliveryTimeoutSeconds", "0")]
    [InlineData("Invoice:DeliveryTimeoutSeconds", "61")]
    public void Photo_InvalidLimitsFailLocallyBeforeDatabaseResolution(string key, string value)
    {
        using var factory = new FinanceBotApiFactory(998877) { InvalidOption = new(key, value), RejectDatabaseResolution = true };
        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.False(factory.DatabaseResolved);
    }

    [Theory]
    [InlineData("quota", "quota_exceeded", "cota", 429)]
    [InlineData("unauthorized", "provider_authentication", "chave", 401)]
    [InlineData("forbidden", "provider_authentication", "acesso", 403)]
    [InlineData("blocked", "blocked_content", "bloqueou", null)]
    [InlineData("empty", "empty_content", "não retornou conteúdo", null)]
    [InlineData("json", "invalid_json", "JSON", null)]
    [InlineData("transport", "transport_error", "comunicação", null)]
    [InlineData("missing_key", "missing_api_key", "Ai__ApiKey", null)]
    public async Task Photo_ProviderFailuresAreClassifiedWithoutRetryWritesOrSensitiveLogs(string mode, string reason, string guidance, int? status)
    {
        var provider = new InvoiceFaultProvider(mode);
        using var factory = InvoiceFaultFactory(provider, mode == "missing_key" ? "" : "PRIVATE_INVOICE_KEY");
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(mode == "missing_key" ? 0 : 1, provider.Calls);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("Nenhuma despesa foi salva", report);
        Assert.Contains("Modelo: gemini-3.8-flash", report);
        Assert.Contains(guidance, report);
        if (mode != "missing_key") Assert.Contains("/model", report);
        Assert.DoesNotContain("PRIVATE_", report);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        CapturedLog completed = InvoiceCompletion(factory);
        Assert.Equal(InvoiceRegistrationState.NotSaved, completed.Properties["Registration"]);
        Assert.Equal("http_accepted", completed.Properties["Delivery"]);
        Assert.Equal(reason, completed.Properties["Reason"]);
        Assert.False(string.IsNullOrWhiteSpace(Assert.IsType<string>(completed.Properties["FailureDetail"])));
        Assert.Equal("gemini-3.8-flash", completed.Properties["Model"]);
        Assert.Equal(status, completed.Properties["StatusCode"]);
        Assert.Contains((string)completed.Properties["RequestId"]!, factory.RequestIds);
        Assert.True((double)completed.Properties["DurationMs"]! >= 0);
        Assert.Null(completed.Exception);
        AssertInvoicePrivateLogs(factory);
    }

    [Fact]
    public async Task Photo_FailureToSendQuotaNoticeDoesNotOverwriteTheOriginalProviderDiagnostic()
    {
        var provider = new InvoiceFaultProvider("quota");
        using var factory = InvoiceFaultFactory(provider);
        factory.RecordingTelegramMessageHandler.ResponseStatus = HttpStatusCode.InternalServerError;
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, provider.Calls);
        CapturedLog completed = InvoiceCompletion(factory);
        Assert.Equal("quota_exceeded", completed.Properties["Reason"]);
        Assert.Equal("provider", completed.Properties["FailureStage"]);
        Assert.Equal(429, completed.Properties["StatusCode"]);
        Assert.Equal("InvoiceProcessingException", completed.Properties["ExceptionType"]);
        Assert.Equal(500, completed.Properties["DeliveryStatusCode"]);
        Assert.Equal("failed", completed.Properties["Delivery"]);
        Assert.Equal(0, completed.Properties["AcceptedParts"]);
        AssertInvoicePrivateLogs(factory);
    }

    [Theory]
    [InlineData("known_rollback", false, false)]
    [InlineData("unknown_before_write", true, false)]
    [InlineData("unknown_after_write", true, true)]
    [InlineData("cancelled_commit", true, true)]
    [InlineData("timeout_after_write", true, true)]
    public async Task Photo_PersistenceBoundarySeparatesKnownRollbackFromAnUncertainCommit(string mode, bool uncertain, bool hasSavedData)
    {
        var probe = new InvoicePersistenceProbe(mode);
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = InvoiceBoundaryFactory(extraction, probe);
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, probe.Calls);
        Assert.Equal(1, extraction.Calls);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.DoesNotContain("ID ", report);
        Assert.Contains("Itens elegíveis extraídos (não confirmados", report);
        if (uncertain)
        {
            Assert.Contains("Resultado da gravação desconhecido", report);
            Assert.Contains("Total registrado confirmado: desconhecido", report);
            Assert.DoesNotContain("Total registrado confirmado: R$ 0,00", report);
            Assert.DoesNotContain("Nenhuma despesa foi salva", report);
            Assert.Contains("/listar", report);
        }
        else
        {
            Assert.Contains("Nenhuma despesa foi salva", report);
            Assert.Contains("Total registrado confirmado: R$ 0,00", report);
        }
        using var scope = factory.Services.CreateScope();
        Assert.Equal(hasSavedData ? 1 : 0, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
        CapturedLog completed = InvoiceCompletion(factory);
        Assert.Equal(uncertain ? InvoiceRegistrationState.Unknown : InvoiceRegistrationState.NotSaved, completed.Properties["Registration"]);
        Assert.Equal("persistence", completed.Properties["FailureStage"]);
        Assert.NotNull(completed.Properties["ExceptionType"]);
        AssertInvoicePrivateLogs(factory);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Photo_DatabaseBudgetIsIndependentAndCancellationDuringCommitRemainsUncertain(bool commitTimesOut)
    {
        var clock = new AiClock();
        var probe = new InvoicePersistenceProbe(commitTimesOut ? "timeout_commit" : "independent_budget", clock);
        var extraction = new ControlledInvoiceExtraction(async ct =>
        {
            clock.Advance(TimeSpan.FromSeconds(59));
            await Task.CompletedTask;
            return ValidInvoice();
        });
        using var factory = InvoiceBoundaryFactory(extraction, probe, clock);
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, probe.Calls);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        if (commitTimesOut)
        {
            Assert.Contains("Resultado da gravação desconhecido", report);
            Assert.DoesNotContain("ID ", report);
            var completed = InvoiceCompletion(factory);
            Assert.Equal("PersistenceTimeout", completed.Properties["CancellationSource"]?.ToString());
            Assert.Equal(true, completed.Properties["PersistenceExpired"]);
            Assert.Equal(false, completed.Properties["PreparationExpired"]);
            Assert.Equal(31000d, completed.Properties["PersistenceMs"]);
        }
        else
        {
            Assert.Contains("ID ", report);
            Assert.DoesNotContain("desconhecido", report);
        }
        using var scope = factory.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("extraction")]
    public async Task Photo_PreparationDeadlineReturnsBeforeAnUncooperativeDependencyAndNeverSavesItsLateResult(string stage)
    {
        var clock = new AiClock();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var extraction = new ControlledInvoiceExtraction(async ct =>
        {
            if (stage == "extraction") { started.TrySetResult(); await gate.Task; }
            finished.TrySetResult();
            return ValidInvoice();
        });
        using var factory = new FinanceBotApiFactory(998877)
        {
            ModelRepository = stage == "selection" ? new DelayedInvoiceModels(started, gate, finished) : null,
            AdditionalServices = services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        using HttpClient client = factory.CreateClient();
        Task<HttpResponseMessage> pending = client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(61));
        using HttpResponseMessage response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(finished.Task.IsCompleted);
        Assert.Contains("prazo de preparação", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        gate.TrySetResult();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        Assert.Equal(stage == "selection" ? 0 : 1, extraction.Calls);
        Assert.Equal("preparation_timeout", InvoiceCompletion(factory).Properties["Reason"]);
        var completed = InvoiceCompletion(factory);
        Assert.Equal("PreparationTimeout", completed.Properties["CancellationSource"]?.ToString());
        Assert.Equal(true, completed.Properties["PreparationExpired"]);
        Assert.Equal(false, completed.Properties["RequestAborted"]);
        Assert.Equal(61000d, completed.Properties[stage == "selection" ? "SelectionMs" : "ExtractionMs"]);
        Assert.Equal(stage, InvoiceCompletion(factory).Properties["FailureStage"]);
    }

    [Theory]
    [InlineData("getFile", 1)]
    [InlineData("download", 2)]
    public async Task Photo_DeadlineDuringFileIoCannotInvokeExtractionAndDisposesALateResponse(string stage, int expectedRequests)
    {
        var clock = new AiClock();
        var photoHttp = new DelayedInvoicePhotoHttp(stage);
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => photoHttp);
            }
        };
        using HttpClient client = factory.CreateClient();
        Task<HttpResponseMessage> pending = client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        await photoHttp.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        clock.Advance(TimeSpan.FromSeconds(61));
        using HttpResponseMessage response = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, extraction.Calls);
        Assert.Equal(expectedRequests, photoHttp.Calls);
        photoHttp.Release.TrySetResult();
        await photoHttp.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        Assert.Equal("preparation_timeout", InvoiceCompletion(factory).Properties["Reason"]);
        Assert.Equal(stage, InvoiceCompletion(factory).Properties["FailureStage"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Photo_FailedReportPartStopsDeliveryWithoutAnotherWriteOrExtraction(bool transportFailure)
    {
        var items = Enumerable.Range(1, 80).Select(n => new InvoiceExtractionItem(n,
            $"PRIVATE_ORIGINAL-{n:D3}", $"PRIVATE_PRODUCT-{n:D3} " + new string('x', 180), false, 1m, [])).ToArray();
        var extraction = new InvoiceExtractionFake(new(items, 80m, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        factory.RecordingTelegramMessageHandler.BeforeResponse = ct =>
        {
            if (factory.RecordingTelegramMessageHandler.SentMessages.Count == 2)
            {
                if (transportFailure) factory.RecordingTelegramMessageHandler.FailTransport = true;
                else factory.RecordingTelegramMessageHandler.ResponseStatus = HttpStatusCode.BadGateway;
            }
            return Task.CompletedTask;
        };
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        Assert.Equal(2, factory.RecordingTelegramMessageHandler.SentMessages.Count);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(80, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
        CapturedLog completed = InvoiceCompletion(factory);
        Assert.Equal(InvoiceRegistrationState.Confirmed, completed.Properties["Registration"]);
        Assert.Equal("failed", completed.Properties["Delivery"]);
        Assert.Equal(1, completed.Properties["AcceptedParts"]);
        Assert.True((int)completed.Properties["PlannedParts"]! > 2);
        Assert.Equal(transportFailure ? "HttpRequestException" : null, completed.Properties["DeliveryExceptionType"]);
        Assert.Equal(transportFailure ? null : (object)502, completed.Properties["DeliveryStatusCode"]);
        AssertInvoicePrivateLogs(factory);
    }

    [Fact]
    public async Task Photo_SameUpdateAndAnotherUpdateWithSameImageAreIndependentImports()
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        using var first = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        using var redelivery = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        var update = InvoiceUpdate("Mercado");
        using var next = await client.PostAsJsonAsync("/telegram/webhook", new FinanceBot.Api.Endpoints.TelegramWebhookRequest { UpdateId = 5678, Message = update.Message });
        Assert.All(new[] { first, redelivery, next }, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(3, extraction.Calls);
        using var scope = factory.Services.CreateScope();
        Expense[] saved = await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync();
        Assert.Equal(3, saved.Length);
        Assert.Equal(3, saved.Select(expense => expense.Id).Distinct().Count());
    }

    [Fact]
    public async Task Photo_UnexpectedPreparationFailureIsNotMasqueradedAsSuccess()
    {
        var extraction = new ControlledInvoiceExtraction(ct => throw new InvalidOperationException("PRIVATE_UNEXPECTED"));
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        using HttpClient client = factory.CreateClient();
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado")));
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
    }

    private static CapturedLog InvoiceCompletion(FinanceBotApiFactory factory) =>
        Assert.Single(factory.Logs.Events, log => log.EventId.Name == "InvoiceProcessingCompleted");

    private static void AssertInvoicePrivateLogs(FinanceBotApiFactory factory)
    {
        string logs = string.Join('\n', factory.Logs.Entries);
        foreach (string marker in new[] { "PRIVATE_", "RAW_BODY_IDENTIFIABLE", FinanceBotApiFactory.Secret, "test-token-identifiable", "/bot", "inlineData", "ARROZ" })
            Assert.DoesNotContain(marker, logs);
    }

    private static FinanceBotApiFactory InvoiceFaultFactory(InvoiceFaultProvider provider, string key = "PRIVATE_INVOICE_KEY") => new(998877)
    {
        AdditionalServices = services =>
        {
            services.Configure<AiOptions>(options => options.ApiKey = key);
            services.AddHttpClient<IInvoiceExtractionService, GeminiInvoiceExtractionService>().ConfigurePrimaryHttpMessageHandler(() => provider);
            services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
        }
    };

    private static FinanceBotApiFactory InvoiceBoundaryFactory(IInvoiceExtractionService extraction, InvoicePersistenceProbe probe, TimeProvider? clock = null) => new(998877)
    {
        AdditionalServices = services =>
        {
            if (clock is not null) services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IInvoiceExtractionService>(extraction);
            services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            services.AddScoped<IExpenseRepository>(provider => new InvoicePersistenceBoundary(new ExpenseRepository(provider.GetRequiredService<FinanceBotDbContext>()), probe));
        }
    };

    private sealed class InvoiceFaultProvider(string mode) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (mode == "transport") throw new HttpRequestException("PRIVATE_PROVIDER_TRANSPORT");
            HttpStatusCode status = mode switch { "quota" => HttpStatusCode.TooManyRequests, "unauthorized" => HttpStatusCode.Unauthorized, "forbidden" => HttpStatusCode.Forbidden, "unavailable" => HttpStatusCode.ServiceUnavailable, _ => HttpStatusCode.OK };
            string body = mode switch
            {
                "blocked" => """{"promptFeedback":{"blockReason":"SAFETY","blockReasonMessage":"PRIVATE_RAW_BODY"}}""",
                "empty" => """{"candidates":[]}""",
                _ => "PRIVATE_RAW_BODY"
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class DelayedInvoicePhotoHttp(string delayedStage) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            bool getFile = request.RequestUri!.AbsolutePath.EndsWith("getFile");
            if ((getFile ? "getFile" : "download") == delayedStage) { Started.TrySetResult(); await Release.Task; }
            byte[] body = getFile ? System.Text.Encoding.UTF8.GetBytes("{\"ok\":true,\"result\":{\"file_path\":\"photos/file.jpg\"}}") : [255, 216, 255, 1];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new LateInvoiceContent(body, () => { if ((getFile ? "getFile" : "download") == delayedStage) Disposed.TrySetResult(); })
            };
        }
    }

    private sealed class LateInvoiceContent(byte[] bytes, Action disposed) : ByteArrayContent(bytes)
    {
        protected override void Dispose(bool disposing) { if (disposing) disposed(); base.Dispose(disposing); }
    }

    private sealed class ControlledInvoiceExtraction(Func<CancellationToken, Task<InvoiceExtractionResult>> run) : IInvoiceExtractionService
    {
        public int Calls { get; private set; }
        public Task<InvoiceExtractionResult> ExtractAsync(string model, InvoiceImage image, CancellationToken cancellationToken) { Calls++; return run(cancellationToken); }
    }

    private sealed class DelayedInvoiceModels(TaskCompletionSource started, TaskCompletionSource gate, TaskCompletionSource finished) : IModelSelectionRepository
    {
        public async Task<string> GetSelectedModelAsync(CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await gate.Task;
            finished.TrySetResult();
            return ModelCatalog.DefaultModel;
        }
        public Task SetSelectedModelAsync(string model, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    // A controlled application persistence boundary, not a simulation of physical PostgreSQL commits.
    private sealed class InvoicePersistenceProbe(string mode, AiClock? clock = null)
    {
        public string Mode { get; } = mode;
        public AiClock? Clock { get; } = clock;
        public int Calls { get; set; }
    }

    private sealed class InvoicePersistenceBoundary(ExpenseRepository repository, InvoicePersistenceProbe probe) : IExpenseRepository
    {
        public async Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken)
        {
            probe.Calls++;
            if (probe.Mode == "known_rollback") return new ExpenseBatchResult.NotSaved { FailureExceptionType = "DbUpdateException" };
            if (probe.Mode == "unknown_before_write") return new ExpenseBatchResult.Unknown { FailureExceptionType = "TimeoutException" };
            ExpenseBatchResult result = await repository.AddBatchAsync(expenses, cancellationToken);
            if (probe.Mode == "unknown_after_write") return new ExpenseBatchResult.Unknown { FailureExceptionType = "TimeoutException" };
            if (probe.Mode == "independent_budget") { probe.Clock!.Advance(TimeSpan.FromSeconds(2)); Assert.False(cancellationToken.IsCancellationRequested); }
            if (probe.Mode == "timeout_commit") { probe.Clock!.Advance(TimeSpan.FromSeconds(31)); cancellationToken.ThrowIfCancellationRequested(); }
            if (probe.Mode == "cancelled_commit") throw new OperationCanceledException("PRIVATE_COMMIT_CANCELLATION");
            if (probe.Mode == "timeout_after_write") throw new TimeoutException("PRIVATE_COMMIT_TIMEOUT");
            return result;
        }
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime start, DateTime end, CancellationToken cancellationToken) => repository.ListByPeriodAsync(start, end, cancellationToken);
        public Task AddAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Expense?> FindByIdAsync(int id, CancellationToken cancellationToken) => repository.FindByIdAsync(id, cancellationToken);
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
