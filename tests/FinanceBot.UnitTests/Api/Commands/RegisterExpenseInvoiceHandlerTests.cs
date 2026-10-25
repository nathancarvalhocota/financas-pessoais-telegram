using System.Net;
using FinanceBot.Api.Commands.Handlers;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Configuration;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceBot.UnitTests.Api.Commands;

public sealed class RegisterExpenseInvoiceHandlerTests
{
    [Fact]
    public async Task LateExtractionIgnoringCancellationCannotStartPersistence()
    {
        var clock = new InvoiceClock();
        var repository = new BatchRepository();
        var extractor = new Extractor(() => clock.Advance(TimeSpan.FromSeconds(61)));
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, clock).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal("cancelled", result.FailureReason);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task PersistenceHasIndependentBudgetAfterNearlyExpiredPreparation()
    {
        var clock = new InvoiceClock();
        var repository = new BatchRepository { DuringSave = ct => { clock.Advance(TimeSpan.FromSeconds(2)); Assert.False(ct.IsCancellationRequested); } };
        var extractor = new Extractor(() => clock.Advance(TimeSpan.FromSeconds(59)));
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, clock).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.Confirmed, result.State);
        Assert.Equal(1, repository.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepositoryOutcomeNeverConfirmsUncommittedIds(bool unknown)
    {
        var repository = new BatchRepository { Result = unknown ? new ExpenseBatchResult.Unknown() : new ExpenseBatchResult.NotSaved() };
        RegisterExpenseInvoiceResult result = await Handler(repository, new Extractor(), new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(unknown ? InvoiceRegistrationState.Unknown : InvoiceRegistrationState.NotSaved, result.State);
        Assert.Empty(result.Expenses);
        Assert.Equal(1, repository.Calls);
    }

    [Fact]
    public async Task AmountThatCannotRoundTripThroughExistingDoubleIsRejectedBeforePersistence()
    {
        var repository = new BatchRepository();
        var extractor = new Extractor { Amount = decimal.MaxValue };
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal(0, repository.Calls);
    }

    private static readonly InvoicePhoto[] Photos = [new("photo", 100, 100, null)];
    private static RegisterExpenseInvoiceHandler Handler(BatchRepository expenses, Extractor extractor, TimeProvider clock) =>
        new(expenses, new Models(), new(new HttpClient(new PhotoHttp()), Options.Create(new TelegramOptions { BotToken = "fake" }), Options.Create(new InvoiceOptions())), extractor, Options.Create(new InvoiceOptions()), clock);

    private sealed class Extractor(Action? action = null) : IInvoiceExtractionService
    {
        public decimal Amount { get; init; } = 1m;
        public Task<InvoiceExtractionResult> ExtractAsync(string model, InvoiceImage image, CancellationToken cancellationToken)
        {
            action?.Invoke();
            return Task.FromResult(new InvoiceExtractionResult([new(1, "Produto", null, false, Amount, [])], null, []));
        }
    }
    private sealed class Models : IModelSelectionRepository
    {
        public Task<string> GetSelectedModelAsync(CancellationToken cancellationToken) => Task.FromResult(ModelCatalog.DefaultModel);
        public Task SetSelectedModelAsync(string model, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
    private sealed class BatchRepository : IExpenseRepository
    {
        public int Calls { get; private set; }
        public ExpenseBatchResult? Result { get; init; }
        public Action<CancellationToken>? DuringSave { get; init; }
        public Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken)
        {
            Calls++;
            DuringSave?.Invoke(cancellationToken);
            return Task.FromResult(Result ?? new ExpenseBatchResult.Confirmed(expenses));
        }
        public Task AddAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Expense?> FindByIdAsync(int id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime start, DateTime end, CancellationToken cancellationToken) => throw new NotSupportedException();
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
    private sealed class InvoiceClock : TimeProvider
    {
        private long _ticks;
        private readonly List<InvoiceTimer> _timers = [];
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new InvoiceTimer(this, callback, state, _ticks + dueTime.Ticks);
            _timers.Add(timer);
            return timer;
        }
        public void Advance(TimeSpan amount)
        {
            _ticks += amount.Ticks;
            foreach (InvoiceTimer timer in _timers.ToArray()) timer.Fire(_ticks);
        }
        private sealed class InvoiceTimer(InvoiceClock clock, TimerCallback callback, object? state, long due) : ITimer
        {
            private bool _disposed;
            public void Fire(long ticks) { if (!_disposed && ticks >= due) { _disposed = true; callback(state); } }
            public bool Change(TimeSpan dueTime, TimeSpan period) { due = clock._ticks + dueTime.Ticks; return !_disposed; }
            public void Dispose() => _disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
