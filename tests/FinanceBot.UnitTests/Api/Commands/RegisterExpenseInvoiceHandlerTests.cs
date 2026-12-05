using System.Net;
using FinanceBot.Api.Commands.Handlers;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Configuration;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Billing;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceBot.UnitTests.Api.Commands;

public sealed class RegisterExpenseInvoiceHandlerTests
{
    [Fact]
    public async Task ApplicationStoppingDuringExtractionHasItsOwnSourceAndNeverWrites()
    {
        using var stopping = new CancellationTokenSource();
        var repository = new BatchRepository();
        var extractor = new Extractor(() => stopping.Cancel());
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock())
            .HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None, stopping.Token);
        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal("application_stopping", result.FailureReason);
        Assert.Equal(InvoiceCancellationSource.ApplicationStopping, result.CancellationSource);
        Assert.True(result.ApplicationStopping);
        Assert.False(result.RequestAborted);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task IndependentPhaseTimingsRetainExtractionAndPersistenceDurationsAfterConfirmation()
    {
        var clock = new InvoiceClock();
        var repository = new BatchRepository { DuringSave = _ => clock.Advance(TimeSpan.FromSeconds(3)) };
        RegisterExpenseInvoiceResult result = await Handler(repository,
            new Extractor(() => clock.Advance(TimeSpan.FromSeconds(2))), clock)
            .HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.Confirmed, result.State);
        Assert.Equal(2000, result.Timings.ExtractionMs);
        Assert.Equal(3000, result.Timings.PersistenceMs);
        Assert.Equal(0, result.Timings.ValidationMs);
        Assert.False(result.PreparationExpired);
        Assert.Null(result.CancellationSource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CallerCancellationBeforePersistenceNeverWrites(bool duringExtraction)
    {
        using var cancellation = new CancellationTokenSource();
        if (!duringExtraction) cancellation.Cancel();
        var repository = new BatchRepository();
        var extractor = new Extractor(() => cancellation.Cancel());

        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock())
            .HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, cancellation.Token);

        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal("cancelled", result.FailureReason);
        Assert.Equal(0, repository.Calls);
    }

    [Fact]
    public async Task LateExtractionIgnoringCancellationCannotStartPersistence()
    {
        var clock = new InvoiceClock();
        var repository = new BatchRepository();
        var extractor = new Extractor(() => clock.Advance(TimeSpan.FromSeconds(61)));
        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, clock).HandleAsync("Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(InvoiceRegistrationState.NotSaved, result.State);
        Assert.Equal("preparation_timeout", result.FailureReason);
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
        Assert.Equal(new[] { "batch" }, repository.Operations);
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

    [Fact]
    public async Task ConfirmedPartialBatchSharesCurrentCycleReadForProgressAndHighestAlert()
    {
        var currentStart = new DateTime(2026, 4, 15, 3, 0, 0, DateTimeKind.Utc);
        var currentEnd = new DateTime(2026, 5, 15, 3, 0, 0, DateTimeKind.Utc);
        var previousStart = new DateTime(2026, 3, 15, 3, 0, 0, DateTimeKind.Utc);
        // In UTC it is already the 15th, but São Paulo still belongs to the preceding cycle.
        var messageDate = new DateTimeOffset(currentEnd.AddMinutes(-1));
        var repository = new BatchRepository
        {
            Limit = ((CategoryLimitCreationResult.Success)CategoryLimit.Create(Category.Mercado, 100)).Limit
        };
        repository.Items.Add(FinancialExpense(100, Category.Mercado, previousStart));
        repository.Items.Add(FinancialExpense(50, Category.Uber, currentStart));
        var extractor = new Extractor { Result = new([
            new(1, "A", null, false, 75m, []), new(2, "B", null, false, 75m, []),
            new(3, "Rejeitado", null, false, 1000m, [InvoiceItemIssue.LineTotalUncertain])], 150m, []) };
        using var request = new CancellationTokenSource();

        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync(
            "Mercado", Photos, messageDate, request.Token);

        Assert.Equal(InvoiceRegistrationState.PartiallyConfirmed, result.State);
        Assert.Equal(new[] { "batch", "limit", "current", "previous" }, repository.Operations);
        Assert.Equal(new[] { (currentStart, currentEnd), (previousStart, currentStart) }, repository.Periods);
        Assert.All(repository.QueryTokens, token => Assert.Equal(request.Token, token));
        Assert.Equal(new CategoryLimitProgress(Category.Mercado, 100, 150, 150, true), result.Progress);
        var alert = Assert.IsType<SpendingPaceAlert>(result.Alert);
        Assert.Equal(SpendingAlertLevel.Urgent, alert.Level);
        Assert.Equal(200, alert.CurrentTotal);
        Assert.Equal(100, alert.PreviousTotal);
        Assert.Equal(new SpendingComparison.Comparable(150, 50), alert.Categories.Single(item => item.Category == Category.Mercado).Comparison);
        Assert.IsType<SpendingComparison.NoHistory>(alert.Categories.Single(item => item.Category == Category.Uber).Comparison);
        Assert.IsType<SpendingComparison.NoSpending>(alert.Categories.Single(item => item.Category == Category.Saude).Comparison);
        Assert.Equal(150m, result.Reconciliation.RegisteredTotal);
        Assert.Equal(2, result.Expenses.Count);
        Assert.False(result.FinancialEvaluationUnavailable);
    }

    [Theory]
    [InlineData("limit")]
    [InlineData("current")]
    [InlineData("previous")]
    public async Task FinancialFailureAfterCommitRetainsConfirmedIdsValuesAndReconciliation(string stage)
    {
        var repository = new BatchRepository { FailStage = stage };
        var extractor = new Extractor { Result = new([new(1, "Produto", null, false, 10m, [])], 10m, []) };

        RegisterExpenseInvoiceResult result = await Handler(repository, extractor, new InvoiceClock()).HandleAsync(
            "Mercado", Photos, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(InvoiceRegistrationState.Confirmed, result.State);
        InvoiceRegisteredExpense saved = Assert.Single(result.Expenses);
        Assert.True(saved.Id > 0);
        Assert.Equal(10m, saved.Amount);
        Assert.Equal(10m, result.Reconciliation.RegisteredTotal);
        Assert.Equal(InvoiceReconciliationState.Consistent, result.Reconciliation.State);
        Assert.True(result.FinancialEvaluationUnavailable);
        Assert.Null(result.Progress);
        Assert.Null(result.Alert);
        Assert.Equal(1, repository.Calls);
        Assert.Single(repository.Items);
        string report = string.Concat(InvoiceProcessingResponseFormatter.Format(result));
        Assert.Contains($"ID {saved.Id}: Produto", report);
        Assert.Contains("avaliação de limite e alerta indisponível", report);
        Assert.Contains("não repita o registro", report);
        Assert.DoesNotContain("Nenhuma despesa foi salva", report);
        Assert.DoesNotContain("PRIVATE_FINANCIAL_FAILURE", report);
    }

    [Fact]
    public async Task FinancialCancellationAfterCommitPreservesConfirmation()
    {
        using var request = new CancellationTokenSource();
        var repository = new BatchRepository { DuringSave = _ => request.Cancel() };
        RegisterExpenseInvoiceResult result = await Handler(repository, new Extractor(), new InvoiceClock()).HandleAsync(
            "Mercado", Photos, DateTimeOffset.UtcNow, request.Token);
        Assert.Equal(InvoiceRegistrationState.Confirmed, result.State);
        Assert.Single(result.Expenses);
        Assert.True(result.FinancialEvaluationUnavailable);
        Assert.Equal(1, repository.Calls);
    }

    private static Expense FinancialExpense(double amount, Category category, DateTime dateUtc) =>
        ((ExpenseCreationResult.Success)Expense.Create(amount, "Base", category, dateUtc)).Expense;

    private static readonly InvoicePhoto[] Photos = [new("photo", 100, 100, null)];
    private static RegisterExpenseInvoiceHandler Handler(BatchRepository expenses, Extractor extractor, TimeProvider clock) =>
        new(expenses, new Models(), new(new HttpClient(new PhotoHttp()), Options.Create(new TelegramOptions { BotToken = "fake" }), Options.Create(new InvoiceOptions())), extractor, Options.Create(new InvoiceOptions()), clock, expenses);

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
    private sealed class BatchRepository : IExpenseRepository, ICategoryLimitRepository
    {
        public int Calls { get; private set; }
        public List<Expense> Items { get; } = [];
        public List<string> Operations { get; } = [];
        public List<(DateTime Start, DateTime End)> Periods { get; } = [];
        public List<CancellationToken> QueryTokens { get; } = [];
        public CategoryLimit? Limit { get; init; }
        public string? FailStage { get; init; }
        public ExpenseBatchResult? Result { get; init; }
        public Action<CancellationToken>? DuringSave { get; init; }
        public Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken)
        {
            Calls++;
            Operations.Add("batch");
            DuringSave?.Invoke(cancellationToken);
            ExpenseBatchResult result = Result ?? new ExpenseBatchResult.Confirmed(expenses);
            if (result is ExpenseBatchResult.Confirmed confirmed)
            {
                foreach (Expense expense in confirmed.Expenses)
                {
                    typeof(Expense).GetProperty(nameof(Expense.Id))!.SetValue(expense, Items.Count + 1);
                    Items.Add(expense);
                }
            }
            return Task.FromResult(result);
        }
        public Task AddAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Expense?> FindByIdAsync(int id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime start, DateTime end, CancellationToken cancellationToken)
        {
            string stage = Periods.Count == 0 ? "current" : "previous";
            Record(stage, cancellationToken);
            Periods.Add((start, end));
            return Task.FromResult<IReadOnlyList<Expense>>(Items.Where(expense => expense.DateUtc >= start && expense.DateUtc < end).ToArray());
        }
        public Task<CategoryLimit?> GetByCategoryAsync(Category category, CancellationToken cancellationToken)
        {
            Record("limit", cancellationToken);
            return Task.FromResult(Limit);
        }
        public Task UpsertAsync(CategoryLimit limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(CategoryLimit limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        private void Record(string stage, CancellationToken cancellationToken)
        {
            Operations.Add(stage);
            QueryTokens.Add(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (FailStage == stage) throw new InvalidOperationException("PRIVATE_FINANCIAL_FAILURE");
        }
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
