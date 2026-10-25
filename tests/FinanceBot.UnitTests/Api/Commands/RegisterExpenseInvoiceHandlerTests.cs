using System.Net;
using FinanceBot.Api.Commands.Handlers;
using FinanceBot.Api.Commands.Formatting;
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
        Assert.Single(result.EligibleItems);
        Assert.Empty(result.RejectedItems); // A database outcome is not a rejected product.
        Assert.Equal(1m, result.Reconciliation.EligibleTotal);
        Assert.Equal(unknown ? (decimal?)null : 0m, result.Reconciliation.RegisteredTotal);
        Assert.Equal(unknown ? (decimal?)null : 1m, result.Reconciliation.EligibleMinusRegistered);
        string report = string.Concat(InvoiceProcessingResponseFormatter.Format(result));
        Assert.Contains("Itens elegíveis extraídos (não confirmados como registrados)", report);
        Assert.Contains(unknown ? "Total registrado confirmado: desconhecido" : "Total registrado confirmado: R$ 0,00", report);
        Assert.DoesNotContain("ID ", report);
        if (unknown) Assert.DoesNotContain("Total registrado confirmado: R$ 0,00", report);
    }

    [Fact]
    public async Task AmountThatCannotRoundTripThroughExistingDoubleIsRejectedBeforePersistence()
    {
        var repository = new BatchRepository();
        var extractor = new Extractor { Amount = decimal.MaxValue };
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal(0, repository.Calls);
        Assert.Contains(InvoiceRejectionReason.AmountNotRepresentable, Assert.Single(result.RejectedItems).Reasons);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconciliationNormalizesEachSavedDoubleButPreservesARealCent(bool differentCent)
    {
        double savedAmount = differentCent ? 0.31 : 0.1 + 0.2;
        Expense saved = ((ExpenseCreationResult.Success)Expense.Create(savedAmount, "Produto", FinanceBot.Domain.Categories.Category.Mercado, DateTime.UtcNow)).Expense;
        var repository = new BatchRepository { Result = new ExpenseBatchResult.Confirmed([saved]) };
        var extractor = new Extractor { Result = new([new(1, "Produto", null, false, 0.30m, [])], 0.30m, []) };

        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(InvoiceRegistrationState.Confirmed, result.State);
        Assert.Equal(differentCent ? InvoiceReconciliationState.Divergent : InvoiceReconciliationState.Consistent, result.Reconciliation.State);
        Assert.Equal(differentCent ? 0.31m : 0.30m, result.Reconciliation.RegisteredTotal);
        Assert.Equal(differentCent ? -0.01m : 0m, result.Reconciliation.EligibleMinusRegistered);
        Assert.Equal(0m, result.Reconciliation.InvoiceMinusEligible);
    }

    [Fact]
    public async Task SumOverflowDoesNotWriteAnyEligibleItem()
    {
        const decimal amount = 40000000000000000000000000000m;
        var repository = new BatchRepository();
        var extractor = new Extractor { Result = new([
            new(1, "A", null, false, amount, []), new(2, "B", null, false, amount, [])], null, []) };

        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal("total_limit", result.FailureReason);
        Assert.Equal(0, repository.Calls);
        Assert.Equal(2, result.EligibleItems.Count);
        Assert.Empty(result.RejectedItems);
        Assert.Null(result.Reconciliation.EligibleTotal);
        Assert.Equal(0m, result.Reconciliation.RegisteredTotal);
    }

    [Fact]
    public async Task EmptyExtractionDoesNotSaveAndHasKnownZeroTotals()
    {
        var repository = new BatchRepository();
        var extractor = new Extractor { Result = new([], null, ["Nenhuma linha recuperada."]) };
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(0, repository.Calls);
        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal(0m, result.Reconciliation.EligibleTotal);
        Assert.Equal(0m, result.Reconciliation.RegisteredTotal);
        Assert.Contains("Nenhuma linha recuperada.", result.Issues);
    }

    [Fact]
    public async Task PartialStateAndWarningsRemainIndependentFromEqualTotals()
    {
        var repository = new BatchRepository();
        var extractor = new Extractor { Result = new([
            new(1, "Produto", "Expansão incerta", true, 1m, []),
            new(2, "Ilegível", null, false, null, [])], 1m, ["Linha não recuperada."]) };
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.PartiallyConfirmed, result.State);
        Assert.Equal(InvoiceReconciliationState.Consistent, result.Reconciliation.State);
        Assert.Single(result.RejectedItems);
        Assert.Equal("Produto", Assert.Single(result.Expenses).Description);
        Assert.Contains("Linha não recuperada.", result.Issues);
        Assert.Equal(1, repository.Calls);
    }

    private static readonly InvoicePhoto[] Photos = [new("photo", 100, 100, null)];
    private static RegisterExpenseInvoiceHandler Handler(BatchRepository expenses, Extractor extractor, TimeProvider clock) =>
        new(expenses, new Models(), new(new HttpClient(new PhotoHttp()), Options.Create(new TelegramOptions { BotToken = "fake" }), Options.Create(new InvoiceOptions())), extractor, Options.Create(new InvoiceOptions()), clock);

    private sealed class Extractor(Action? action = null) : IInvoiceExtractionService
    {
        public decimal Amount { get; init; } = 1m;
        public InvoiceExtractionResult? Result { get; init; }
        public Task<InvoiceExtractionResult> ExtractAsync(string model, InvoiceImage image, CancellationToken cancellationToken)
        {
            action?.Invoke();
            return Task.FromResult(Result ?? new InvoiceExtractionResult([new(1, "Produto", null, false, Amount, [])], null, []));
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
