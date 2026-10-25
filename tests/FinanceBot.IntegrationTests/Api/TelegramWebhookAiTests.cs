using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Api.Endpoints;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Fact]
    public async Task Ai_AcknowledgesWhileProviderPendingCapturesModelAndDeduplicatesOnlyUpdateId()
    {
        var gemini = new ScriptedAi();
        var first = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        gemini.Handler = (call, _, _, _) => call == 1 ? first.Task : Task.FromResult(FinalAi("Resposta independente em português."));
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        using var accepted = await SendAiAsync(client, 100, "/ai PRIVATE_QUESTION");
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        await gemini.WaitForCallsAsync(1);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        Assert.Equal("accepted", factory.Logs.Events.Last(log => log.EventId.Name == "TelegramWebhookCompleted").Properties["Outcome"]);
        using var duplicate = await SendAiAsync(client, 100, "/ai PRIVATE_QUESTION");
        using var changeModel = await SendModelAsync(client, "/model gemini-3.6-flash");
        first.SetResult(ToolAi("current_cycle"));
        await WaitForAiCompleted(factory, 1);
        Assert.Equal(2, gemini.Calls.Count);
        Assert.All(gemini.Calls.Take(2), call => Assert.Equal("gemini-3.8-flash", call.Model));
        Assert.Equal(3, gemini.Calls[1].Contents.Length);
        using var independent = await SendAiAsync(client, 101, "/ai PRIVATE_QUESTION");
        await WaitForAiCompleted(factory, 2);
        Assert.Equal(3, gemini.Calls.Count);
        Assert.Single(gemini.Calls[2].Contents);
        Assert.Equal("gemini-3.6-flash", gemini.Calls[2].Model);
        Assert.Equal(3, factory.RecordingTelegramMessageHandler.SentMessages.Count);
        Assert.DoesNotContain("PRIVATE_QUESTION", string.Join("\n", factory.Logs.Entries));
        Assert.DoesNotContain("Resposta independente", string.Join("\n", factory.Logs.Entries));
    }

    [Theory]
    [InlineData("missing", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("wrong", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("multiple", 998877, HttpStatusCode.Unauthorized)]
    [InlineData("valid", 112233, HttpStatusCode.OK)]
    public async Task Ai_AuthenticationAndAuthorizationPrecedeConfigurationAndProvider(string auth, long chatId, HttpStatusCode status)
    {
        var repository = new RejectingModelRepository();
        var gemini = new ScriptedAi();
        using var factory = new FinanceBotApiFactory(998877)
        {
            ModelRepository = repository,
            AdditionalServices = services => services.AddSingleton<IGeminiClient>(gemini)
        };
        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Remove("X-Telegram-Bot-Api-Secret-Token");
        if (auth == "wrong") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", "wrong");
        if (auth == "valid") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", FinanceBotApiFactory.Secret);
        if (auth == "multiple") client.DefaultRequestHeaders.Add("X-Telegram-Bot-Api-Secret-Token", new[] { FinanceBotApiFactory.Secret, FinanceBotApiFactory.Secret });
        using var response = await SendAiAsync(client, 1, "/ai consulta", chatId: chatId);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(0, repository.Accesses);
        Assert.Empty(gemini.Calls);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
    }

    [Fact]
    public async Task Ai_NoQuestionReturnsUsageWithoutModelOrInferenceAndInfoIncludesAi()
    {
        var repository = new RejectingModelRepository();
        var gemini = new ScriptedAi();
        using var factory = new FinanceBotApiFactory(998877)
        {
            ModelRepository = repository,
            AdditionalServices = services => services.AddSingleton<IGeminiClient>(gemini)
        };
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 1, "/ai   ");
        Assert.Contains("Uso correto: /ai <pergunta>", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        using var info = await SendModelAsync(client, "/info");
        Assert.Contains("/ai <pergunta>", factory.RecordingTelegramMessageHandler.SentMessages[^1].Text);
        Assert.Equal(0, repository.Accesses);
        Assert.Empty(gemini.Calls);
    }

    [Fact]
    public async Task Ai_UsesScopedRepositoryAfterRequestEndsAndAggregatesRealStoredDataAtMessageReference()
    {
        var gemini = new ScriptedAi();
        var release = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        gemini.Handler = (call, _, contents, _) =>
        {
            if (call == 1) return release.Task;
            JsonElement result = contents[^1].GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("response");
            Assert.Equal(2, result.GetProperty("count").GetInt64());
            Assert.Equal(30.3, result.GetProperty("total").GetDouble());
            Assert.Equal("2026-10-24T12:00:00Z", result.GetProperty("observed_end_utc").GetString());
            Assert.Equal("2026-10-24T09:00:00-03:00", result.GetProperty("observed_end_local").GetString());
            return Task.FromResult(FinalAi("De 15/10 a 24/10/2026 às 09h: R$ 30,30 em 2 despesas registradas."));
        };
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        DateTime reference = new(2026, 10, 24, 12, 0, 0, DateTimeKind.Utc);
        using (IServiceScope seed = factory.Services.CreateScope())
        {
            var context = seed.ServiceProvider.GetRequiredService<FinanceBotDbContext>();
            foreach (var (amount, date) in new[] { (10.1, reference.AddDays(-1)), (20.2, reference), (100.0, reference.AddTicks(1)), (200.0, reference.AddMonths(-1)) })
                context.Expenses.Add(Assert.IsType<ExpenseCreationResult.Success>(Expense.Create(amount, "PRIVATE_DESCRIPTION", Category.Mercado, date)).Expense);
            await context.SaveChangesAsync();
        }
        using var response = await SendAiAsync(client, 1, "/ai total", new DateTimeOffset(reference).ToUnixTimeSeconds());
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await gemini.WaitForCallsAsync(1);
        release.SetResult(ToolAi("current_cycle"));
        await WaitForAiCompleted(factory, 1);
        Assert.Equal("De 15/10 a 24/10/2026 às 09h: R$ 30,30 em 2 despesas registradas.", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        Assert.DoesNotContain("PRIVATE_DESCRIPTION", string.Join("\n", factory.Logs.Entries));
    }

    [Theory]
    [InlineData("quota")]
    [InlineData("blocked")]
    [InlineData("transport")]
    [InlineData("protocol")]
    [InlineData("long")]
    [InlineData("after_query")]
    public async Task Ai_FailuresSendOneSafeNoticeWithoutRetryFallbackOrPartialFinancialReport(string failure)
    {
        var gemini = new ScriptedAi();
        gemini.Handler = (call, _, _, _) =>
        {
            if (failure == "after_query" && call == 1) return Task.FromResult(ToolAi("all_history"));
            if (failure == "long") return Task.FromResult(FinalAi(new string('界', 4096)));
            throw failure switch
            {
                "quota" => new HttpRequestException("PRIVATE_QUOTA_BODY", null, HttpStatusCode.TooManyRequests),
                "blocked" => new InvalidDataException("PRIVATE_BLOCKED_BODY"),
                "transport" => new HttpRequestException("PRIVATE_URL FAKE_SECRET"),
                _ => new InvalidDataException("PRIVATE_PROTOCOL_BODY")
            };
        };
        using var factory = AiFactory(gemini);
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 1, "/ai PRIVATE_QUESTION");
        await WaitForAiCompleted(factory, 1);
        string notice = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains(failure switch
        {
            "quota" => "cota",
            "transport" => "Falha de comunicação",
            "long" => "limite de tamanho",
            _ => "resposta inválida"
        }, notice);
        Assert.Contains("/model", notice);
        Assert.DoesNotContain("PRIVATE_", notice);
        Assert.DoesNotContain("FAKE_SECRET", notice);
        Assert.Equal(failure == "after_query" ? 2 : 1, gemini.Calls.Count);
        Assert.All(gemini.Calls, call => Assert.Equal("gemini-3.8-flash", call.Model));
        var completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Equal(failure == "long" ? "finalAnswer" : "provider", completed.Properties["FailureStage"]);
        Assert.Equal(failure == "long" ? "invalid_final_answer" : failure is "quota" or "transport" ? "provider_http_error" : "invalid_provider_response",
            completed.Properties["FailureReason"]);
        string logs = string.Join("\n", factory.Logs.Entries);
        Assert.DoesNotContain("PRIVATE_", logs);
        Assert.DoesNotContain("FAKE_SECRET", logs);
    }

    [Fact]
    public async Task Ai_DeadlineIncludesQueueAndProviderIgnoringCancellationCannotSendLate()
    {
        var clock = new AiClock();
        var gemini = new ScriptedAi();
        var stuck = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        gemini.Handler = (_, _, _, _) => stuck.Task;
        using var factory = AiFactory(gemini, clock);
        using HttpClient client = factory.CreateClient();
        using var first = await SendAiAsync(client, 1, "/ai PRIMEIRA");
        await gemini.WaitForCallsAsync(1);
        using var waiting = await SendAiAsync(client, 2, "/ai SEGUNDA");
        clock.Advance(TimeSpan.FromSeconds(61));
        await WaitForAiCompleted(factory, 2);
        Assert.Single(gemini.Calls);
        Assert.True(gemini.Calls[0].Token.IsCancellationRequested);
        Assert.Empty(factory.RecordingTelegramMessageHandler.SentMessages);
        Assert.All(factory.Logs.Events.Where(item => item.EventId.Name == "AiQueryCompleted"), item =>
        {
            Assert.Equal("deadline_exceeded", item.Properties["FailureReason"]);
            Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, item.Level);
        });
        stuck.SetResult(FinalAi("RESPOSTA_TARDIA"));
        using var legacy = await SendModelAsync(client, "/start");
        Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages);
        Assert.DoesNotContain("RESPOSTA_TARDIA", string.Join("\n", factory.Logs.Entries));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ai_FinalAndFailureNoticeUseOnlyRemainingBudgetIncludingSend(bool fail)
    {
        var clock = new AiClock();
        var gemini = new ScriptedAi();
        gemini.Handler = (_, _, _, _) =>
        {
            clock.Advance(TimeSpan.FromSeconds(55));
            if (fail) throw new InvalidDataException("PRIVATE_FAILURE");
            return Task.FromResult(FinalAi("Resposta em português."));
        };
        using var factory = AiFactory(gemini, clock);
        var sending = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.RecordingTelegramMessageHandler.BeforeResponse = token =>
        {
            sending.SetResult(token);
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 1, "/ai consulta");
        CancellationToken sendToken = await sending.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(sendToken.IsCancellationRequested);
        clock.Advance(TimeSpan.FromSeconds(6));
        await WaitForAiCompleted(factory, 1);
        Assert.True(sendToken.IsCancellationRequested);
        Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages);
        string notice = factory.RecordingTelegramMessageHandler.SentMessages[0].Text;
        if (fail)
        {
            Assert.Contains("resposta inválida", notice);
            Assert.Contains("/model", notice);
        }
        else Assert.Equal("Resposta em português.", notice);
    }

    [Fact]
    public async Task Ai_SendFailureNeverStartsASecondSend()
    {
        using var factory = AiFactory(new ScriptedAi());
        factory.RecordingTelegramMessageHandler.FailTransport = true;
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 1, "/ai consulta");
        await WaitForAiCompleted(factory, 1);
        Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages);
    }

    [Fact]
    public async Task Ai_QueryFailureDoesNotContinueInferenceAndDoesNotLogExceptionContent()
    {
        var gemini = new ScriptedAi { Handler = (_, _, _, _) => Task.FromResult(ToolAi("all_history")) };
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<IGeminiClient>(gemini);
                services.AddScoped<IExpenseSummaryRepository, FailingSummary>();
            }
        };
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 1, "/ai consulta");
        await WaitForAiCompleted(factory, 1);
        Assert.Single(gemini.Calls);
        Assert.Equal(AiWorker.FailureMessage, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        Assert.DoesNotContain("PRIVATE_DATABASE_FAILURE", string.Join("\n", factory.Logs.Entries));
        var completed = Assert.Single(factory.Logs.Events, item => item.EventId.Name == "AiQueryCompleted");
        Assert.Equal("financialTool", completed.Properties["FailureStage"]);
        Assert.Equal("unexpected_error", completed.Properties["FailureReason"]);
        Assert.Equal("InvalidOperationException", completed.Properties["ExceptionType"]);
    }

    [Fact]
    public async Task Ai_FullQueueNoticeKeepsWebhookSafeWhenTelegramTransportFails()
    {
        var gemini = new ScriptedAi();
        var pending = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        gemini.Handler = (_, _, _, _) => pending.Task;
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<IGeminiClient>(gemini);
                services.Configure<AiOptions>(options => options.QueueCapacity = 1);
            }
        };
        factory.RecordingTelegramMessageHandler.FailTransport = true;
        using HttpClient client = factory.CreateClient();
        using var first = await SendAiAsync(client, 1, "/ai primeira");
        await gemini.WaitForCallsAsync(1);
        using var queued = await SendAiAsync(client, 2, "/ai segunda");
        using var full = await SendAiAsync(client, 3, "/ai terceira");
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Single(gemini.Calls);
        Assert.Equal(AiWorker.FailureMessage, Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
    }

    [Fact]
    public async Task Ai_WorkerOwnsScopeAndProviderReceivesNoTransportIdentifiers()
    {
        var gemini = new ScriptedAi();
        var release = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        gemini.Handler = (call, _, _, _) => call == 1 ? release.Task : Task.FromResult(FinalAi("Concluído."));
        ScopeMarker? requestScope = null;
        ScopeMarker? workerScope = null;
        using var factory = new FinanceBotApiFactory(8877665544332211)
        {
            AdditionalServices = services =>
            {
                services.AddSingleton<IGeminiClient>(gemini);
                services.AddScoped<ScopeMarker>();
                services.AddScoped<IModelSelectionRepository>(provider => new ScopedModels(provider.GetRequiredService<ScopeMarker>(), marker => requestScope = marker));
                services.AddScoped<IExpenseSummaryRepository>(provider => new ScopedSummary(provider.GetRequiredService<ScopeMarker>(), marker =>
                {
                    workerScope = marker;
                    Assert.NotSame(requestScope, marker);
                    Assert.True(requestScope!.Disposed);
                    Assert.False(marker.Disposed);
                }));
            }
        };
        using HttpClient client = factory.CreateClient();
        using var response = await SendAiAsync(client, 1234567890123, "/ai consulta", chatId: 8877665544332211);
        await gemini.WaitForCallsAsync(1);
        release.SetResult(ToolAi("all_history"));
        await WaitForAiCompleted(factory, 1);
        Assert.NotNull(workerScope);
        Assert.True(workerScope.Disposed);
        Assert.Equal("Concluído.", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        string payloads = string.Join("\n", gemini.Calls.SelectMany(call => call.Contents).Select(content => content.GetRawText()));
        foreach (string marker in new[] { "8877665544332211", "1234567890123", FinanceBotApiFactory.Secret, "test-token-identifiable" })
            Assert.DoesNotContain(marker, payloads);
    }

    [Fact]
    public async Task Ai_QueuedWorkKeepsOnlyRemainingTimeInsteadOfStartingANewDeadline()
    {
        var clock = new AiClock();
        var gemini = new ScriptedAi();
        var first = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<GeminiTurn>(TaskCreationOptions.RunContinuationsAsynchronously);
        gemini.Handler = (call, _, _, _) => call == 1 ? first.Task : second.Task;
        using var factory = AiFactory(gemini, clock);
        using HttpClient client = factory.CreateClient();
        using var accepted = await SendAiAsync(client, 1, "/ai primeira");
        await gemini.WaitForCallsAsync(1);
        using var queued = await SendAiAsync(client, 2, "/ai segunda");
        clock.Advance(TimeSpan.FromSeconds(50));
        first.SetResult(FinalAi("Primeira concluída."));
        await gemini.WaitForCallsAsync(2);
        clock.Advance(TimeSpan.FromSeconds(11));
        await WaitForAiCompleted(factory, 2);
        Assert.True(gemini.Calls[1].Token.IsCancellationRequested);
        Assert.Equal("Primeira concluída.", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        second.SetResult(FinalAi("TARDIA"));
    }

    [Fact]
    public async Task Ai_MissingDateUsesOneClockReferenceAndRestartDoesNotRestoreDedupOrConversation()
    {
        var clock = new AiClock();
        var gemini = new ScriptedAi();
        using (var factory = AiFactory(gemini, clock))
        {
            using HttpClient client = factory.CreateClient();
            using var response = await SendAiAsync(client, 500, "/ai consulta");
            await WaitForAiCompleted(factory, 1);
            Assert.Contains("2026-10-24T12:00:00.0000000+00:00", gemini.Calls[0].Contents[0].GetProperty("parts")[0].GetProperty("text").GetString());
        }
        using var recreated = AiFactory(gemini, clock);
        using HttpClient recreatedClient = recreated.CreateClient();
        using var repeated = await SendAiAsync(recreatedClient, 500, "/ai consulta");
        await WaitForAiCompleted(recreated, 1);
        Assert.Equal(2, gemini.Calls.Count);
        Assert.All(gemini.Calls, call => Assert.Single(call.Contents));
    }

    private static FinanceBotApiFactory AiFactory(ScriptedAi gemini, TimeProvider? clock = null) => new(998877)
    {
        AdditionalServices = services =>
        {
            services.AddSingleton<IGeminiClient>(gemini);
            if (clock is not null) services.AddSingleton(clock);
        }
    };

    private static Task<HttpResponseMessage> SendAiAsync(HttpClient client, long updateId, string text, long? date = null, long chatId = 998877) =>
        client.PostAsJsonAsync("/telegram/webhook", new TelegramWebhookRequest
        {
            UpdateId = updateId,
            Message = new TelegramMessageRequest { Chat = new TelegramChatRequest { Id = chatId }, Date = date, Text = text }
        });

    private static async Task WaitForAiCompleted(FinanceBotApiFactory factory, int count)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (factory.Logs.Events.Count(item => item.EventId.Name == "AiQueryCompleted") < count)
            await Task.Delay(5, limit.Token);
    }

    private static GeminiTurn FinalAi(string text) => new(default, Array.Empty<GeminiFunctionCall>(), text);
    private static GeminiTurn ToolAi(string period)
    {
        JsonElement args = JsonSerializer.SerializeToElement(new { period = new { kind = period } });
        var call = new GeminiFunctionCall(FinancialTools.Name, args, "call-id");
        return new GeminiTurn(JsonSerializer.SerializeToElement(new { role = "model", parts = new[] { new { functionCall = new { name = call.Name, args, id = call.Id } } } }), new[] { call }, null);
    }

    private sealed record AiCall(string Model, JsonElement[] Contents, CancellationToken Token);
    private sealed class FailingSummary : IExpenseSummaryRepository
    {
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("PRIVATE_DATABASE_FAILURE");
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("PRIVATE_DATABASE_FAILURE");
    }
    private sealed class ScopeMarker : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
    private sealed class ScopedModels(ScopeMarker marker, Action<ScopeMarker> capture) : IModelSelectionRepository
    {
        public Task<string> GetSelectedModelAsync(CancellationToken cancellationToken) { capture(marker); return Task.FromResult(ModelCatalog.DefaultModel); }
        public Task SetSelectedModelAsync(string model, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class ScopedSummary(ScopeMarker marker, Action<ScopeMarker> check) : IExpenseSummaryRepository
    {
        public Task<IReadOnlyList<ExpenseSummaryGroup>> GroupAsync(ExpenseSummaryFilter filter, ExpenseGrouping grouping, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<ExpenseSummary> SummarizeAsync(ExpenseSummaryFilter filter, CancellationToken cancellationToken)
        {
            check(marker);
            return Task.FromResult(new ExpenseSummary(0, 0, 0));
        }
    }
    private sealed class ScriptedAi : IGeminiClient
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<AiCall> _calls = new();
        public IReadOnlyList<AiCall> Calls => _calls.ToArray();
        public Func<int, string, IReadOnlyList<JsonElement>, CancellationToken, Task<GeminiTurn>> Handler { get; set; } = (_, _, _, _) => Task.FromResult(FinalAi("Resposta em português."));
        public Task<GeminiTurn> GenerateAsync(string model, IReadOnlyList<JsonElement> contents, CancellationToken cancellationToken)
        {
            _calls.Enqueue(new AiCall(model, contents.ToArray(), cancellationToken));
            return Handler(Calls.Count, model, contents, cancellationToken);
        }
        public async Task WaitForCallsAsync(int count)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (Calls.Count < count) await Task.Delay(5, limit.Token);
        }
    }

    private sealed class AiClock : TimeProvider
    {
        private long _ticks;
        private readonly List<AiTimer> _timers = new();
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse("2026-10-24T12:00:00Z").AddTicks(GetTimestamp());
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new AiTimer(callback, state, GetTimestamp() + dueTime.Ticks);
            lock (_timers) _timers.Add(timer);
            return timer;
        }
        public void Advance(TimeSpan delta)
        {
            Interlocked.Add(ref _ticks, delta.Ticks);
            AiTimer[] due;
            lock (_timers) due = _timers.Where(timer => timer.Due <= GetTimestamp()).ToArray();
            foreach (AiTimer timer in due) timer.Fire();
        }
    }

    private sealed class AiTimer(TimerCallback callback, object? state, long due) : ITimer
    {
        private int _disposed;
        public long Due { get; } = due;
        public void Fire() { if (Interlocked.Exchange(ref _disposed, 1) == 0) callback(state); }
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
