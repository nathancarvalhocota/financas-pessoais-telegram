namespace FinanceBot.Api.Ai;

public static class AiServiceCollectionExtensions
{
    public static IServiceCollection AddAiQueries(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AiOptions>().Bind(configuration.GetSection("Ai"))
            .Validate(options => options.TimeoutSeconds is > 0 and <= 3600, "Ai:TimeoutSeconds must be between 1 and 3600.")
            .Validate(options => options.QueueCapacity is > 0 and <= 4096, "Ai:QueueCapacity must be between 1 and 4096.")
            .Validate(options => options.DeduplicationCapacity is > 0 and <= 100000, "Ai:DeduplicationCapacity must be between 1 and 100000.")
            .Validate(options => options.DeduplicationMinutes is > 0 and <= 1440, "Ai:DeduplicationMinutes must be between 1 and 1440.")
            .ValidateOnStart();
        services.AddHttpClient<IGeminiClient, GeminiClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddScoped<FinancialTools>();
        services.AddScoped<AiQueryCoordinator>();
        services.AddSingleton<AiWorkQueue>();
        services.AddHostedService<AiWorker>();
        return services;
    }
}
