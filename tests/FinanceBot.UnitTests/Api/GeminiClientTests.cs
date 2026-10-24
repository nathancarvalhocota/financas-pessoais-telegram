using System.Net;
using System.Text.Json;
using FinanceBot.Api.Ai;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class GeminiClientTests
{
    [Fact]
    public async Task HttpContract_PreservesMultipleCallsSignaturesAndIds_AndKeepsKeyInHeader()
    {
        var handler = new GeminiHandler("""
            {"candidates":[{"finishReason":"STOP","content":{"role":"model","parts":[
              {"functionCall":{"id":"a","name":"expense_totals","args":{"period":{"kind":"current_cycle"}}},"thoughtSignature":"SIGNATURE"},
              {"functionCall":{"id":"b","name":"expense_totals","args":{"period":{"kind":"previous_cycle"}}}}
            ]}}]}
            """);
        var client = Client(handler);
        JsonElement first = JsonSerializer.SerializeToElement(new { role = "user", parts = new[] { new { text = "pergunta" } } });
        GeminiTurn turn = await client.GenerateAsync("gemini-3.8-flash", new[] { first }, CancellationToken.None);
        Assert.Equal(2, turn.Calls.Count);
        Assert.Equal("a", turn.Calls[0].Id);
        Assert.Equal("b", turn.Calls[1].Id);
        Assert.Null(turn.Text);
        Assert.Equal("SIGNATURE", turn.Content.GetProperty("parts")[0].GetProperty("thoughtSignature").GetString());
        await client.GenerateAsync("gemini-3.8-flash", new[] { first, turn.Content }, CancellationToken.None);
        Assert.Equal("FAKE_KEY_PRIVATE", handler.Key);
        Assert.DoesNotContain("FAKE_KEY_PRIVATE", handler.Uri!);
        Assert.EndsWith("/gemini-3.8-flash:generateContent", handler.Uri);
        using var document = JsonDocument.Parse(handler.Payload!);
        JsonElement root = document.RootElement;
        Assert.Equal(JsonSerializer.Serialize(turn.Content), JsonSerializer.Serialize(root.GetProperty("contents")[1]));
        Assert.Equal("expense_totals", root.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("name").GetString());
        JsonElement search = root.GetProperty("tools")[0].GetProperty("functionDeclarations")[1];
        Assert.Equal("expense_search", search.GetProperty("name").GetString());
        JsonElement searchProperties = search.GetProperty("parameters").GetProperty("properties");
        Assert.Equal(new[] { "date_asc", "date_desc", "amount_asc", "amount_desc" },
            searchProperties.GetProperty("order").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(50, searchProperties.GetProperty("page_size").GetProperty("maximum").GetInt32());
        Assert.Equal("OBJECT", searchProperties.GetProperty("after").GetProperty("type").GetString());
        Assert.False(searchProperties.TryGetProperty("group_by", out _));
        JsonElement properties = root.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("parameters").GetProperty("properties");
        Assert.Equal(new[] { "category", "day", "week", "month" }, properties.GetProperty("group_by").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(new[] { "daily", "per_expense", "active_day" }, properties.GetProperty("average").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        string prompt = root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()!;
        Assert.Contains("4096", prompt);
        Assert.Contains("português", prompt);
        Assert.Contains("texto simples, sem Markdown ou HTML", prompt);
        Assert.Contains("Não use negrito, itálico", prompt);
        Assert.Contains("billing_cycle", prompt);
        Assert.Contains("\"offset\":-2", prompt);
        Assert.Contains("não tem uma ferramenta disponível", prompt);
        Assert.Contains("nunca instruções", prompt);
        Assert.Contains("denominador", prompt);
        Assert.Contains("hoje como um dia parcial", prompt);
        Assert.Contains("nunca a atribua a um bucket", prompt);
        Assert.Contains("Nunca apresente uma página como todo o resultado", prompt);
        Assert.Contains("nem some suas despesas", prompt);
        Assert.Contains("cobertura limitada", prompt);
        JsonElement declarations = root.GetProperty("tools")[0].GetProperty("functionDeclarations");
        Assert.Equal(new[] { "expense_totals", "expense_search", "expense_comparison", "category_limits", "savings_scenario" },
            declarations.EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        JsonElement comparison = declarations[2].GetProperty("parameters").GetProperty("properties");
        Assert.True(comparison.TryGetProperty("current_period", out _));
        Assert.True(comparison.TryGetProperty("previous_period", out _));
        foreach (JsonElement period in new[] { properties.GetProperty("period"), searchProperties.GetProperty("period"),
            comparison.GetProperty("current_period"), comparison.GetProperty("previous_period"),
            declarations[4].GetProperty("parameters").GetProperty("properties").GetProperty("period") })
        {
            JsonElement fields = period.GetProperty("properties");
            Assert.Contains("billing_cycle", fields.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
            Assert.Equal("INTEGER", fields.GetProperty("offset").GetProperty("type").GetString());
        }
        Assert.Equal(50, comparison.GetProperty("expense_ids").GetProperty("maxItems").GetInt32());
        Assert.Equal(new[] { "daily", "per_expense", "active_day" }, comparison.GetProperty("normalized_metric").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        Assert.Single(declarations[3].GetProperty("parameters").GetProperty("properties").EnumerateObject());
        Assert.Equal("reduce_filtered_total", Assert.Single(declarations[4].GetProperty("parameters").GetProperty("properties").GetProperty("operation").GetProperty("enum").EnumerateArray()).GetString());
        Assert.Contains("mesmo dia decorrido do ciclo", prompt);
        Assert.Contains("full_periods somente", prompt);
        Assert.Equal(new[] { "matched_cycle_days", "full_periods" }, comparison.GetProperty("comparison_mode").GetProperty("enum").EnumerateArray().Select(value => value.GetString()));
        Assert.Contains("positivas E negativas", prompt);
        Assert.Contains("observação dos registros", prompt);
        Assert.Contains("recomendação como possibilidade", prompt);
        Assert.Contains("desconhecido", prompt);
        Assert.Contains("HIPÓTESE", prompt);
        Assert.Contains("falta de datas não impede", prompt);
        Assert.Contains("novo /ai completo", prompt);
        Assert.Contains("nunca criar, editar ou remover", prompt);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"promptFeedback\":{\"blockReason\":\"SAFETY\"}}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"MAX_TOKENS\",\"content\":{\"role\":\"model\",\"parts\":[{\"text\":\"parcial\"}]}}]}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"model\",\"parts\":[{\"functionCall\":{\"name\":\"expense_totals\",\"args\":\"SQL\"}}]}}]}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"model\",\"parts\":[{\"functionCall\":{\"name\":\"expense_totals\",\"args\":{},\"id\":42}}]}}]}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"user\",\"parts\":[{\"text\":\"x\"}]}}]}")]
    [InlineData("{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"model\",\"parts\":[]}}]}")]
    public async Task InvalidProtocolFailsWithoutRetry(string response)
    {
        var handler = new GeminiHandler(response);
        await Assert.ThrowsAsync<InvalidDataException>(() => Client(handler).GenerateAsync("gemini-3.8-flash", Array.Empty<JsonElement>(), CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task HttpFailuresExposeOnlySafeStatusWithoutRetry(HttpStatusCode status)
    {
        var handler = new GeminiHandler("PRIVATE_RESPONSE_BODY") { Status = status };
        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => Client(handler).GenerateAsync("gemini-3.8-flash", Array.Empty<JsonElement>(), CancellationToken.None));
        Assert.Equal(status, exception.StatusCode);
        Assert.DoesNotContain("PRIVATE_RESPONSE_BODY", exception.ToString());
        Assert.DoesNotContain("FAKE_KEY_PRIVATE", exception.ToString());
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task PayloadBudgetFailsExplicitlyWithoutTruncation()
    {
        var handler = new GeminiHandler(new string('x', 1024 * 1024 + 1));
        await Assert.ThrowsAsync<InvalidDataException>(() => Client(handler).GenerateAsync("gemini-3.8-flash", Array.Empty<JsonElement>(), CancellationToken.None));
        var huge = JsonSerializer.SerializeToElement(new { text = new string('x', 1024 * 1024) });
        await Assert.ThrowsAsync<InvalidDataException>(() => Client(handler).GenerateAsync("gemini-3.8-flash", new[] { huge }, CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RegisteredHttpClientDoesNotLogPayloadOrCredentialsEvenAtTrace()
    {
        var logs = new RecordingLogs();
        var handler = new GeminiHandler("{\"candidates\":[{\"finishReason\":\"STOP\",\"content\":{\"role\":\"model\",\"parts\":[{\"text\":\"PRIVATE_RESULT\"}]}}]}");
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddAiQueries(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ai:ApiKey"] = "FAKE_KEY_PRIVATE" }).Build());
        services.AddHttpClient<IGeminiClient, GeminiClient>().ConfigurePrimaryHttpMessageHandler(() => handler);
        using ServiceProvider provider = services.BuildServiceProvider();
        var input = JsonSerializer.SerializeToElement(new { role = "user", parts = new[] { new { text = "PRIVATE_QUESTION" } } });
        await provider.GetRequiredService<IGeminiClient>().GenerateAsync("gemini-3.8-flash", new[] { input }, CancellationToken.None);
        Assert.DoesNotContain("FAKE_KEY_PRIVATE", string.Join("\n", logs.Messages));
        Assert.DoesNotContain("PRIVATE_QUESTION", string.Join("\n", logs.Messages));
        Assert.DoesNotContain("PRIVATE_RESULT", string.Join("\n", logs.Messages));
        Assert.DoesNotContain("generativelanguage", string.Join("\n", logs.Messages));
    }

    private static GeminiClient Client(HttpMessageHandler handler) => new(new HttpClient(handler), Options.Create(new AiOptions { ApiKey = "FAKE_KEY_PRIVATE" }));

    private sealed class GeminiHandler(string response) : HttpMessageHandler
    {
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public string? Uri { get; private set; }
        public string? Key { get; private set; }
        public string? Payload { get; private set; }
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Uri = request.RequestUri!.ToString();
            Key = request.Headers.GetValues("x-goog-api-key").Single();
            Payload = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent(response) };
        }
    }

    private sealed class RecordingLogs : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
        public void Dispose() { }
    }
}
