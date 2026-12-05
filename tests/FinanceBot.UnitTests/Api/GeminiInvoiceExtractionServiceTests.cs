using System.Net;
using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Api.Invoices;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FinanceBot.Api.Configuration;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class GeminiInvoiceExtractionServiceTests
{
    [Theory]
    [InlineData("gemini-3.8-flash")]
    [InlineData("gemini-3.6-flash")]
    [InlineData("gemini-3.5-flash-lite")]
    [InlineData("gemini-3.1-flash-lite")]
    public async Task HttpContract_UsesCapturedModelInlineImageAndStructuredJson_WithoutQueryTools(string model)
    {
        var http = new InvoiceHttp(Envelope(ValidJson));
        var service = Service(http);
        byte[] image = new byte[1024 * 1024]; // Already larger than the unrelated /ai request budget after base64.
        InvoiceExtractionResult result = await service.ExtractAsync(model, new(image, "image/png"), CancellationToken.None);
        Assert.Equal(1, http.Calls);
        Assert.Equal("PRIVATE_FAKE_KEY", http.Key);
        Assert.DoesNotContain("PRIVATE_FAKE_KEY", http.Uri!);
        Assert.EndsWith($"/{model}:generateContent", http.Uri);
        using var payload = JsonDocument.Parse(http.Payload!);
        JsonElement root = payload.RootElement;
        Assert.False(root.TryGetProperty("tools", out _));
        Assert.False(root.TryGetProperty("toolConfig", out _));
        Assert.Equal("application/json", root.GetProperty("generationConfig").GetProperty("responseMimeType").GetString());
        Assert.True(root.GetProperty("generationConfig").TryGetProperty("responseSchema", out _));
        JsonElement inline = root.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("inlineData");
        Assert.Equal("image/png", inline.GetProperty("mimeType").GetString());
        Assert.Equal(image, Convert.FromBase64String(inline.GetProperty("data").GetString()!));
        InvoiceExtractionItem item = Assert.Single(result.Items);
        Assert.Equal(12.34m, item.LineTotal);
        Assert.Equal("ARROZ T1", item.OriginalDescription);
        Assert.Equal("Arroz tipo 1", item.InterpretedDescription);
        Assert.Equal(12.34m, result.InvoiceTotal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"MAX_TOKENS\",\"content\":{\"role\":\"model\",\"parts\":[{\"text\":\"{}\"}]}}]}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"model\",\"parts\":[{\"functionCall\":{}}]}}]}")]
    [InlineData("not-json")]
    public async Task InvalidProtocolOrJson_FailsOnceWithSafeDiagnostic(string response)
    {
        var http = new InvoiceHttp(response);
        await Assert.ThrowsAsync<InvoiceProcessingException>(() => Service(http).ExtractAsync("gemini-3.8-flash", new([1], "image/jpeg"), CancellationToken.None));
        Assert.Equal(1, http.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task ProviderFailure_DoesNotRetryOrExposeBody(HttpStatusCode status)
    {
        var http = new InvoiceHttp("PRIVATE_RAW_BODY") { Status = status };
        InvoiceProcessingException exception = await Assert.ThrowsAsync<InvoiceProcessingException>(() => Service(http).ExtractAsync("gemini-3.8-flash", new([1], "image/jpeg"), CancellationToken.None));
        Assert.Equal((int)status, exception.StatusCode);
        Assert.Equal("provider", exception.Stage);
        Assert.DoesNotContain("PRIVATE_RAW_BODY", exception.ToString());
        Assert.Equal(1, http.Calls);
    }

    [Fact]
    public async Task LimitsAreExplicitAndNeverTruncateOrInvokeProviderForOversizedRequest()
    {
        var http = new InvoiceHttp(Envelope(ValidJson));
        var smallRequest = new InvoiceOptions { MaximumRequestBytes = 20 };
        await Assert.ThrowsAsync<InvoiceProcessingException>(() => Service(http, smallRequest).ExtractAsync("gemini-3.8-flash", new([1, 2, 3], "image/jpeg"), CancellationToken.None));
        Assert.Equal(0, http.Calls);
        var smallResponse = new InvoiceOptions { MaximumResponseBytes = 20 };
        await Assert.ThrowsAsync<InvoiceProcessingException>(() => Service(http, smallResponse).ExtractAsync("gemini-3.8-flash", new([1], "image/jpeg"), CancellationToken.None));
        Assert.Equal(1, http.Calls);
        Assert.Throws<InvoiceProcessingException>(() => GeminiInvoiceExtractionService.ParseExtraction(ValidJson, 0));
    }

    [Fact]
    public void ReportSplittingPreservesEveryCharacterAndUnicodePair()
    {
        string text = new string('a', 4095) + "🧾" + new string('b', 9000);
        IReadOnlyList<string> parts = InvoiceProcessingResponseFormatter.Split(text);
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => { Assert.InRange(p.Length, 1, 4096); Assert.False(char.IsHighSurrogate(p[^1])); Assert.False(char.IsLowSurrogate(p[0])); });
    }

    [Theory]
    [InlineData("12.3400")]
    [InlineData("1.234e1")]
    [InlineData("1234e-2")]
    public void JsonMoneyPreservesExactValuesAcrossLegalNumberFormats(string amount)
    {
        string json = $$"""{"items":[{"originalDescription":"Produto","interpretationUncertain":false,"lineTotal":{{amount}},"issues":[]}],"invoiceTotal":{{amount}},"issues":[]}""";
        InvoiceExtractionResult result = GeminiInvoiceExtractionService.ParseExtraction(json, 300);
        Assert.Equal(12.34m, Assert.Single(result.Items).LineTotal);
        Assert.Equal(12.34m, result.InvoiceTotal);
        Assert.Empty(result.Items[0].Issues);
    }

    [Theory]
    [InlineData("1.00000000000000000000000000001", InvoiceItemIssue.FractionalCent)]
    [InlineData("1e-1000", InvoiceItemIssue.FractionalCent)]
    [InlineData("12345678901234567890123456789.01", InvoiceItemIssue.InvalidLineTotal)]
    [InlineData("1e1000", InvoiceItemIssue.InvalidLineTotal)]
    [InlineData("\"12.34\"", InvoiceItemIssue.InvalidLineTotal)]
    public void JsonMoneyNeverTurnsRoundedOrMalformedValuesIntoValidItems(string amount, InvoiceItemIssue issue)
    {
        string json = $$"""{"items":[{"originalDescription":"Produto","interpretationUncertain":false,"lineTotal":{{amount}},"issues":[]}],"invoiceTotal":{{amount}},"issues":[]}""";
        InvoiceExtractionResult result = GeminiInvoiceExtractionService.ParseExtraction(json, 300);
        Assert.Null(Assert.Single(result.Items).LineTotal);
        Assert.Contains(issue, result.Items[0].Issues);
        Assert.Null(result.InvoiceTotal);
    }

    [Fact]
    public async Task RegisteredInvoiceHttpClientsNeverLogTokensImagesBodiesOrDescriptionsEvenAtTrace()
    {
        var logs = new InvoiceLogs();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddSingleton<IOptions<AiOptions>>(Options.Create(new AiOptions { ApiKey = "PRIVATE_FAKE_KEY" }));
        services.AddSingleton<IOptions<TelegramOptions>>(Options.Create(new TelegramOptions { BotToken = "PRIVATE_BOT_TOKEN" }));
        services.AddInvoicePhotos(new ConfigurationBuilder().Build());
        services.AddHttpClient<IInvoiceExtractionService, GeminiInvoiceExtractionService>()
            .ConfigurePrimaryHttpMessageHandler(() => new InvoiceHttp(Envelope(ValidJson)));
        services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new PhotoHttp());
        using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<TelegramInvoicePhotoClient>().DownloadAsync(new("PRIVATE_FILE_ID", 100, 100, null), CancellationToken.None);
        await provider.GetRequiredService<IInvoiceExtractionService>().ExtractAsync("gemini-3.8-flash", new([1, 2, 3], "image/jpeg"), CancellationToken.None);
        string captured = string.Join('\n', logs.Messages);
        foreach (string marker in new[] { "PRIVATE_FAKE_KEY", "PRIVATE_BOT_TOKEN", "PRIVATE_FILE_ID", "ARROZ T1", "Arroz tipo 1", "12.34", "AQID" })
            Assert.DoesNotContain(marker, captured);
    }

    private sealed class PhotoHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("getFile")
                    ? new StringContent("{\"ok\":true,\"result\":{\"file_path\":\"photos/file.jpg\"}}")
                    : new ByteArrayContent([255, 216, 255, 224, 1])
            });
    }

    private sealed class InvoiceLogs : ILoggerProvider
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => new InvoiceLogger(this);
        public void Dispose() { }
        private sealed class InvoiceLogger(InvoiceLogs owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                owner.Messages.Add(formatter(state, exception));
        }
    }

    private const string ValidJson = """{"items":[{"position":1,"originalDescription":"ARROZ T1","interpretedDescription":"Arroz tipo 1","interpretationUncertain":false,"lineTotal":12.34,"issues":[]}],"invoiceTotal":12.34,"issues":[],"category":"Uber","date":"2030-01-01"}""";
    private static string Envelope(string json) => JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { role = "model", parts = new[] { new { text = json } } } } } });
    private static GeminiInvoiceExtractionService Service(InvoiceHttp handler, InvoiceOptions? options = null) => new(new HttpClient(handler), Options.Create(new AiOptions { ApiKey = "PRIVATE_FAKE_KEY" }), Options.Create(options ?? new InvoiceOptions()));
    private sealed class InvoiceHttp(string response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Key { get; private set; }
        public string? Uri { get; private set; }
        public string? Payload { get; private set; }
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Uri = request.RequestUri!.AbsoluteUri;
            Key = request.Headers.GetValues("x-goog-api-key").Single();
            Payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new(Status) { Content = new StringContent(response) };
        }
    }
}
