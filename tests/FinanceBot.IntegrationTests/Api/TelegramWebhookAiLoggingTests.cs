using System.Net;
using FinanceBot.Api.Ai;
using FinanceBot.IntegrationTests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ai_MissingApiKeyLogsActionableReasonAndPreservesOriginalFailureWhenNoticeFails(bool noticeFails)
    {
        var provider = new DiagnosticGeminiHandler(HttpStatusCode.OK);
        using var factory = DiagnosticFactory(provider, string.Empty);
        factory.RecordingTelegramMessageHandler.FailTransport = noticeFails;
        using HttpClient client = factory.CreateClient();

        using var response = await SendAiAsync(client, 81001, "/ai PRIVATE_DIAGNOSTIC_QUESTION");
        await WaitForAiCompleted(factory, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, provider.Calls);
        Assert.Contains("Ai__ApiKey", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        CapturedLog completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Contains("Ai__ApiKey", string.Join("\n", factory.Logs.Entries));
        Assert.Equal(LogLevel.Error, completed.Level);
        Assert.Equal("missing_api_key", completed.Properties["FailureReason"]);
        Assert.Equal("provider", completed.Properties["FailureStage"]);
        Assert.Equal("failureNotice", completed.Properties["Stage"]);
        Assert.Equal("GeminiConfigurationException", completed.Properties["ExceptionType"]);
        Assert.Equal(noticeFails ? "HttpRequestException" : null, completed.Properties["NoticeExceptionType"]);
        Assert.Null(completed.Exception);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC_QUESTION", string.Join("\n", factory.Logs.Entries));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "recusou a solicitação")]
    [InlineData(HttpStatusCode.Unauthorized, "chave")]
    [InlineData(HttpStatusCode.Forbidden, "permissões")]
    [InlineData(HttpStatusCode.NotFound, "/model")]
    [InlineData(HttpStatusCode.TooManyRequests, "cota")]
    [InlineData(HttpStatusCode.InternalServerError, "erro interno")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "Google/Gemini está temporariamente indisponível")]
    [InlineData(HttpStatusCode.GatewayTimeout, "tempo limite")]
    [InlineData((HttpStatusCode)418, AiWorker.FailureMessage)]
    public async Task Ai_ProviderHttpFailureLogsStatusWithoutBodyCredentialsOrRetry(HttpStatusCode status, string guidance)
    {
        var provider = new DiagnosticGeminiHandler(status);
        using var factory = DiagnosticFactory(provider, "PRIVATE_DIAGNOSTIC_KEY");
        using HttpClient client = factory.CreateClient();

        using var response = await SendAiAsync(client, 81002, "/ai PRIVATE_DIAGNOSTIC_QUESTION");
        await WaitForAiCompleted(factory, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, provider.Calls);
        string notice = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains(guidance, notice);
        Assert.Contains("/model", notice);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC", notice);
        CapturedLog completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Equal(LogLevel.Error, completed.Level);
        Assert.Equal("provider_http_error", completed.Properties["FailureReason"]);
        Assert.Equal((int)status, completed.Properties["StatusCode"]);
        Assert.Equal("provider", completed.Properties["FailureStage"]);
        Assert.Equal("HttpRequestException", completed.Properties["ExceptionType"]);
        Assert.Null(completed.Exception);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC", string.Join("\n", factory.Logs.Entries));
    }

    [Fact]
    public async Task Ai_UnavailableNoticeKeepsTheProviderFailureWhenDeliveryFails()
    {
        var provider = new DiagnosticGeminiHandler(HttpStatusCode.ServiceUnavailable);
        using var factory = DiagnosticFactory(provider, "PRIVATE_DIAGNOSTIC_KEY");
        factory.RecordingTelegramMessageHandler.FailTransport = true;
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 81003, "/ai PRIVATE_DIAGNOSTIC_QUESTION");
        await WaitForAiCompleted(factory, 1);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, provider.Calls);
        Assert.Contains("Google/Gemini está temporariamente indisponível", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        CapturedLog completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Equal("provider_http_error", completed.Properties["FailureReason"]);
        Assert.Equal(503, completed.Properties["StatusCode"]);
        Assert.Contains("temporarily unavailable", Assert.IsType<string>(completed.Properties["FailureDetail"]));
        Assert.Equal("HttpRequestException", completed.Properties["NoticeExceptionType"]);
        Assert.DoesNotContain("PRIVATE_DIAGNOSTIC", string.Join('\n', factory.Logs.Entries));
    }

    private static FinanceBotApiFactory DiagnosticFactory(DiagnosticGeminiHandler provider, string key) => new(998877)
    {
        AdditionalServices = services =>
        {
            services.Configure<AiOptions>(options => options.ApiKey = key);
            services.AddHttpClient<IGeminiClient, GeminiClient>().ConfigurePrimaryHttpMessageHandler(() => provider);
        }
    };

    private sealed class DiagnosticGeminiHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("PRIVATE_DIAGNOSTIC_PROVIDER_BODY") });
        }
    }
}
