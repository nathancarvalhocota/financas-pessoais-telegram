using FinanceBot.Api.Commands.Handlers;

namespace FinanceBot.Api.Invoices;

public static class InvoiceServiceCollectionExtensions
{
    public static IServiceCollection AddInvoicePhotos(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<InvoiceOptions>().Bind(configuration.GetSection("Invoice"))
            .Validate(o => o.PreparationTimeoutSeconds is > 0 and <= 3600 && o.PersistenceTimeoutSeconds is > 0 and <= 3600, "Invoice timeouts must be between 1 and 3600 seconds.")
            .Validate(o => o.DeliveryTimeoutSeconds is > 0 and <= 60, "Invoice delivery timeout must be between 1 and 60 seconds.")
            .Validate(o => o.MaximumImageBytes is > 0 and <= 20 * 1024 * 1024 && o.MaximumRequestBytes is > 0 and <= 32 * 1024 * 1024
                && o.MaximumResponseBytes is > 0 and <= 10 * 1024 * 1024 && o.MaximumItems is > 0 and <= 3000, "Invoice limits must be positive and within supported bounds.")
            .ValidateOnStart();
        services.AddHttpClient<TelegramInvoicePhotoClient>(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddHttpClient<IInvoiceExtractionService, GeminiInvoiceExtractionService>(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddScoped<RegisterExpenseInvoiceHandler>();
        return services;
    }
}
