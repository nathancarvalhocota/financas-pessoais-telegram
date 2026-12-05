using System.Net;
using System.Net.Http.Json;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Fact]
    public async Task Photo_ApplicationStoppingCancelsReportWithoutRepeatingTheSavedBatch()
    {
        using var stopping = new CancellationTokenSource();
        var lifetime = new InvoiceDeliveryLifetime(stopping);
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<IStartupFilter>(new InvoiceHostStoppingFilter(lifetime));
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        using HttpClient client = factory.CreateClient();
        factory.RecordingTelegramMessageHandler.BeforeResponse = _ =>
        {
            lifetime.StopApplication();
            return Task.CompletedTask;
        };
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages);
        var completed = InvoiceCompletion(factory);
        Assert.Equal("Confirmed", completed.Properties["Registration"]?.ToString());
        Assert.Equal("failed", completed.Properties["Delivery"]);
        Assert.Equal("ApplicationStopping", completed.Properties["DeliveryCancellationSource"]?.ToString());
        Assert.Equal(true, completed.Properties["ApplicationStopping"]);
        Assert.Equal(false, completed.Properties["DeliveryExpired"]);
        using var scope = factory.Services.CreateScope();
        Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
    }

    [Fact]
    public async Task Photo_ReportPartsShareOneDeliveryBudgetAndKeepEveryCommittedExpense()
    {
        var clock = new AiClock();
        var items = Enumerable.Range(1, 60)
            .Select(n => new InvoiceExtractionItem(n, $"Produto {n} " + new string('x', 180), null, false, 1m, [])).ToArray();
        var extraction = new InvoiceExtractionFake(new(items, 60m, []));
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        factory.RecordingTelegramMessageHandler.BeforeResponse = _ =>
        {
            clock.Advance(TimeSpan.FromSeconds(factory.RecordingTelegramMessageHandler.SentMessages.Count == 1 ? 4 : 2));
            return Task.CompletedTask;
        };
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        Assert.Equal(2, factory.RecordingTelegramMessageHandler.SentMessages.Count);
        var completed = InvoiceCompletion(factory);
        Assert.Equal("Confirmed", completed.Properties["Registration"]?.ToString());
        Assert.Equal(1, completed.Properties["AcceptedParts"]);
        Assert.True((int)completed.Properties["PlannedParts"]! > 2);
        Assert.Equal("DeliveryTimeout", completed.Properties["DeliveryCancellationSource"]?.ToString());
        Assert.Equal(6000d, completed.Properties["DeliveryMs"]);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(60, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
    }

    [Fact]
    public async Task Photo_ReportDeadlineStopsAnUncooperativeSendWithoutRepeatingTheBatch()
    {
        var clock = new AiClock();
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken sendToken = default;
        factory.RecordingTelegramMessageHandler.BeforeResponse = token =>
        {
            sendToken = token;
            started.TrySetResult();
            return release.Task; // Deliberately ignores cancellation; the webhook still needs a bounded wait.
        };
        using HttpClient client = factory.CreateClient();
        Task<HttpResponseMessage> pending = client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromSeconds(6));
            using var response = await pending.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(sendToken.IsCancellationRequested);
            Assert.Equal(1, extraction.Calls);
            Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages);
            var completed = InvoiceCompletion(factory);
            Assert.Equal("Confirmed", completed.Properties["Registration"]?.ToString());
            Assert.Equal("failed", completed.Properties["Delivery"]);
            Assert.Equal("DeliveryTimeout", completed.Properties["DeliveryCancellationSource"]?.ToString());
            Assert.Equal(true, completed.Properties["DeliveryExpired"]);
            Assert.Equal(6000d, completed.Properties["DeliveryMs"]);
            using var scope = factory.Services.CreateScope();
            Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Photo_RequestAbortDuringReportDoesNotCancelTheConfirmedReport()
    {
        using var aborted = new CancellationTokenSource();
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<IStartupFilter>(new InvoiceRequestCancellationFilter(aborted.Token));
                services.AddSingleton<IInvoiceExtractionService>(new InvoiceExtractionFake(ValidInvoice()));
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        factory.RecordingTelegramMessageHandler.BeforeResponse = token =>
        {
            aborted.Cancel();
            Assert.False(token.IsCancellationRequested);
            return Task.CompletedTask;
        };
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Expense saved = Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        Assert.Contains($"ID {saved.Id}:", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        var completed = InvoiceCompletion(factory);
        Assert.Equal("Confirmed", completed.Properties["Registration"]?.ToString());
        Assert.Equal(true, completed.Properties["RequestAborted"]);
        Assert.Equal("http_accepted", completed.Properties["Delivery"]);
    }

    [Fact]
    public async Task Photo_RequestAbortBeforeSavingStillSendsNoticeWithIndependentToken()
    {
        using var aborted = new CancellationTokenSource();
        var clock = new AiClock();
        var extraction = new ControlledInvoiceExtraction(token =>
        {
            clock.Advance(TimeSpan.FromSeconds(2));
            aborted.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(ValidInvoice());
        });
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IStartupFilter>(new InvoiceRequestCancellationFilter(aborted.Token));
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
            }
        };
        CancellationToken deliveryToken = default;
        factory.RecordingTelegramMessageHandler.BeforeResponse = token =>
        {
            deliveryToken = token;
            Assert.False(token.IsCancellationRequested);
            return Task.CompletedTask;
        };
        using HttpClient client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("interrompida antes da gravação", report);
        Assert.Contains("Nenhuma despesa foi salva", report);
        Assert.False(deliveryToken.IsCancellationRequested);
        Assert.Equal(1, extraction.Calls);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        var completed = InvoiceCompletion(factory);
        Assert.Equal("RequestAborted", completed.Properties["CancellationSource"]?.ToString());
        Assert.Equal(true, completed.Properties["RequestAborted"]);
        Assert.Equal(false, completed.Properties["PreparationExpired"]);
        Assert.Equal("http_accepted", completed.Properties["Delivery"]);
        Assert.Equal(2000d, completed.Properties["ExtractionMs"]);
        AssertInvoicePrivateLogs(factory);
    }

    [Fact]
    public async Task Photo_InvalidCategoryIsAWarningWhenGuidanceIsAccepted()
    {
        var extraction = new InvoiceExtractionFake(ValidInvoice());
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate(null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, extraction.Calls);
        Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages);
        Assert.Equal(LogLevel.Warning, InvoiceCompletion(factory).Level);
    }

    private sealed class InvoiceRequestCancellationFilter(CancellationToken token) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, continuation) =>
            {
                context.RequestAborted = token;
                return continuation(context);
            });
            next(app);
        };
    }

    // Control only the endpoint's shutdown signal; disposing the real test host races HTTP response execution.
    private sealed class InvoiceHostStoppingFilter(IHostApplicationLifetime lifetime) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, continuation) =>
            {
                context.RequestServices = new InvoiceLifetimeServices(context.RequestServices, lifetime);
                return continuation(context);
            });
            next(app);
        };
    }

    private sealed class InvoiceLifetimeServices(IServiceProvider inner, IHostApplicationLifetime lifetime) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IHostApplicationLifetime) ? lifetime : inner.GetService(serviceType);
    }

    private sealed class InvoiceDeliveryLifetime(CancellationTokenSource stopping) : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => stopping.Token;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() => stopping.Cancel();
    }
}
