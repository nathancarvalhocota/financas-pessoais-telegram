using System.Data.Common;
using System.Text.Json;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.Models;
using Microsoft.Extensions.Options;

namespace FinanceBot.Api.Commands.Handlers;

public sealed class RegisterExpenseInvoiceHandler(
    IExpenseRepository expenses,
    IModelSelectionRepository models,
    TelegramInvoicePhotoClient photos,
    IInvoiceExtractionService extraction,
    IOptions<InvoiceOptions> options,
    TimeProvider timeProvider,
    ICategoryLimitRepository categoryLimits)
{
    public async Task<RegisterExpenseInvoiceResult> HandleAsync(string? caption, IReadOnlyList<InvoicePhoto> representations,
        DateTimeOffset messageDateUtc, CancellationToken cancellationToken, CancellationToken stoppingToken = default)
    {
        if (string.IsNullOrWhiteSpace(caption) || !CategoryCatalog.TryParse(caption, out Category category))
            return new(InvoiceRegistrationState.NotSaved, null, null, [], [], "category", "invalid_category");
        string? model = null;
        string stage = "selection";
        var timer = new InvoiceProcessingTimer(timeProvider);
        var eligible = new List<InvoiceEligibleItem>();
        var rejected = new List<InvoiceRejectedItem>();
        var issues = new List<string>();
        decimal? invoiceTotal = null;
        decimal? eligibleTotal = null;
        CancellationTokenSource? persistenceDeadline = null;
        using var operation = stoppingToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stoppingToken) : null;
        CancellationToken operationToken = operation?.Token ?? cancellationToken;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.PreparationTimeoutSeconds), timeProvider);
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(operationToken, deadline.Token);
        try
        {
            preparation.Token.ThrowIfCancellationRequested();
            model = await models.GetSelectedModelAsync(preparation.Token).WaitAsync(preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            if (!ModelCatalog.Contains(model)) throw new InvoiceProcessingException("selection", "invalid_model");
            EnterStage("download");
            InvoicePhoto? photo = representations.OrderByDescending(p => (long)p.Width * p.Height)
                .ThenByDescending(p => p.Width).ThenByDescending(p => p.Height).ThenBy(p => p.FileId, StringComparer.Ordinal).FirstOrDefault();
            if (photo is null) throw new InvoiceProcessingException("download", "invalid_photo");
            InvoiceImage image = await photos.DownloadAsync(photo, preparation.Token, EnterStage).WaitAsync(preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            EnterStage("extraction");
            InvoiceExtractionResult extracted = await extraction.ExtractAsync(model, image, preparation.Token).WaitAsync(preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            EnterStage("validation");
            if (extracted.Items.Count > options.Value.MaximumItems)
                throw new InvoiceProcessingException(stage, "item_limit");
            issues.AddRange(extracted.Issues);
            invoiceTotal = extracted.InvoiceTotal is > 0 && decimal.Round(extracted.InvoiceTotal.Value, 2) == extracted.InvoiceTotal
                ? extracted.InvoiceTotal : null;
            if (invoiceTotal is null)
                issues.Add("Total geral ausente ou inválido; não foi possível conferir a nota com os itens elegíveis.");

            var batch = new List<Expense>();
            int sequence = 0;
            foreach (InvoiceExtractionItem item in extracted.Items)
            {
                preparation.Token.ThrowIfCancellationRequested();
                sequence++;
                string? description = !item.InterpretationUncertain && !string.IsNullOrWhiteSpace(item.InterpretedDescription)
                    ? item.InterpretedDescription.Trim() : item.OriginalDescription?.Trim();
                IReadOnlyList<InvoiceRejectionReason> reasons = ValidateItem(item, description);
                string? original = item.Issues.Contains(InvoiceItemIssue.OriginalUnreadable) ? null : item.OriginalDescription?.Trim();
                if (string.IsNullOrWhiteSpace(original)) original = null;
                if (reasons.Count > 0)
                {
                    rejected.Add(new(sequence, item.Position, original, reasons));
                    continue;
                }
                ExpenseCreationResult created = Expense.Create((double)item.LineTotal!.Value, description!, category, messageDateUtc.UtcDateTime);
                if (created is not ExpenseCreationResult.Success success)
                {
                    rejected.Add(new(sequence, item.Position, original, [InvoiceRejectionReason.DomainRejected]));
                    continue;
                }
                batch.Add(success.Expense);
                eligible.Add(new(sequence, item.Position, description!, original!, item.LineTotal.Value));
            }
            if (!TrySum(eligible.Select(item => item.Amount), out decimal total))
            {
                issues.Add("A soma elegível excede a precisão monetária suportada. Nenhuma despesa foi salva.");
                return Result(InvoiceRegistrationState.NotSaved, failureStage: stage, reason: "total_limit");
            }
            eligibleTotal = total;
            preparation.Token.ThrowIfCancellationRequested();
            if (batch.Count == 0) return Result(InvoiceRegistrationState.NotSaved);
            // End preparation before starting the independent persistence budget.
            deadline.Dispose();
            preparation.Token.ThrowIfCancellationRequested();
            preparation.Dispose();
            // Persistence gets its full own budget, never the nearly-expired preparation token.
            persistenceDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.PersistenceTimeoutSeconds), timeProvider);
            using var persistence = CancellationTokenSource.CreateLinkedTokenSource(operationToken, persistenceDeadline.Token);
            EnterStage("persistence");
            ExpenseBatchResult saved = await expenses.AddBatchAsync(batch, persistence.Token);
            // Later financial reads must not make a completed persistence budget appear expired.
            persistenceDeadline.Dispose();
            if (saved is ExpenseBatchResult.Confirmed confirmed)
            {
                var registered = confirmed.Expenses.Select((expense, index) => new InvoiceRegisteredExpense(
                    expense.Id, expense.Description, eligible[index].OriginalDescription, decimal.Round((decimal)expense.Amount, 2))).ToArray();
                decimal? registeredTotal = TrySum(registered.Select(item => item.Amount), out decimal sum) ? sum : null;
                if (registeredTotal is null) issues.Add("Despesas confirmadas, mas a soma registrada excede a precisão suportada.");
                InvoiceRegistrationState state = rejected.Count > 0 || extracted.Issues.Count > 0
                    ? InvoiceRegistrationState.PartiallyConfirmed : InvoiceRegistrationState.Confirmed;
                RegisterExpenseInvoiceResult confirmation = Result(state, registered, registeredTotal: registeredTotal);
                try
                {
                    EnterStage("financialEvaluation");
                    ExpenseRegistrationFeedback feedback = await ExpenseRegistrationEvaluation.EvaluateAsync(
                        expenses, categoryLimits, category, messageDateUtc.UtcDateTime,
                        (double)(registeredTotal ?? throw new InvalidOperationException("Confirmed total unavailable.")),
                        operationToken, normalizeCents: true);
                    return Complete(confirmation with { Progress = feedback.Progress, Alert = feedback.Alert });
                }
                catch (Exception exception)
                {
                    // This is strictly after confirmed commit. An accessory failure must never request another write.
                    RegisterExpenseInvoiceResult evaluationFailure = Complete(confirmation with
                        { FinancialEvaluationUnavailable = true, FinancialEvaluationExceptionType = exception.GetType().Name });
                    return exception is OperationCanceledException && evaluationFailure.CancellationSource is null
                        ? evaluationFailure with { CancellationSource = InvoiceCancellationSource.DependencyCancellation }
                        : evaluationFailure;
                }
            }
            RegisterExpenseInvoiceResult failure = saved is ExpenseBatchResult.NotSaved
                ? Result(InvoiceRegistrationState.NotSaved, failureStage: stage, reason: "not_saved")
                : Result(InvoiceRegistrationState.Unknown, failureStage: stage, reason: "commit_unknown", registeredTotal: null);
            return failure with { FailureExceptionType = saved.FailureExceptionType };
        }
        catch (InvoiceProcessingException exception)
        {
            return Result(InvoiceRegistrationState.NotSaved, failureStage: exception.Stage, reason: exception.Reason, statusCode: exception.StatusCode)
                with { FailureExceptionType = exception.FailureExceptionType ?? exception.GetType().Name };
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException or TimeoutException or DbException)
        {
            // Once persistence has started, cancellation or transport alone cannot prove rollback.
            RegisterExpenseInvoiceResult failure = Result(stage == "persistence" ? InvoiceRegistrationState.Unknown : InvoiceRegistrationState.NotSaved,
                failureStage: stage, reason: exception switch
                {
                    OperationCanceledException when stoppingToken.IsCancellationRequested => "application_stopping",
                    OperationCanceledException when stage != "persistence" && deadline.IsCancellationRequested => "preparation_timeout",
                    OperationCanceledException => "cancelled",
                    TimeoutException => "operation_timeout",
                    HttpRequestException => "transport_error",
                    JsonException => "invalid_json",
                    _ => "database_error"
                },
                statusCode: exception is HttpRequestException http ? (int?)http.StatusCode : null,
                registeredTotal: stage == "persistence" ? null : 0) with { FailureExceptionType = exception.GetType().Name };
            return exception is OperationCanceledException && failure.CancellationSource is null
                ? failure with { CancellationSource = InvoiceCancellationSource.DependencyCancellation }
                : failure;
        }
        finally { persistenceDeadline?.Dispose(); }

        void EnterStage(string nextStage)
        {
            timer.MoveTo(nextStage);
            stage = nextStage;
        }

        RegisterExpenseInvoiceResult Complete(RegisterExpenseInvoiceResult result) => result with
        {
            RequestAborted = cancellationToken.IsCancellationRequested,
            ApplicationStopping = stoppingToken.IsCancellationRequested,
            PreparationExpired = deadline.IsCancellationRequested,
            PersistenceExpired = persistenceDeadline?.IsCancellationRequested == true,
            CancellationSource = stoppingToken.IsCancellationRequested ? InvoiceCancellationSource.ApplicationStopping
                : cancellationToken.IsCancellationRequested ? InvoiceCancellationSource.RequestAborted
                : persistenceDeadline?.IsCancellationRequested == true ? InvoiceCancellationSource.PersistenceTimeout
                : deadline.IsCancellationRequested ? InvoiceCancellationSource.PreparationTimeout : null,
            Timings = timer.Snapshot()
        };

        RegisterExpenseInvoiceResult Result(InvoiceRegistrationState state, IReadOnlyList<InvoiceRegisteredExpense>? registered = null,
            string? failureStage = null, string? reason = null, int? statusCode = null, decimal? registeredTotal = 0)
        {
            decimal? invoiceDifference = invoiceTotal - eligibleTotal;
            decimal? registrationDifference = eligibleTotal - registeredTotal;
            InvoiceReconciliationState reconciliation = invoiceDifference is null || registrationDifference is null
                ? InvoiceReconciliationState.Unavailable
                : invoiceDifference == 0 && registrationDifference == 0 ? InvoiceReconciliationState.Consistent : InvoiceReconciliationState.Divergent;
            return Complete(new(state, category, model, registered ?? [], issues.ToArray(), failureStage, reason, statusCode)
            {
                EligibleItems = eligible.ToArray(), RejectedItems = rejected.ToArray(),
                Reconciliation = new(reconciliation, invoiceTotal, eligibleTotal, registeredTotal, invoiceDifference, registrationDifference)
            });
        }
    }

    private static IReadOnlyList<InvoiceRejectionReason> ValidateItem(InvoiceExtractionItem item, string? description)
    {
        var reasons = new List<InvoiceRejectionReason>();
        foreach (InvoiceItemIssue issue in item.Issues)
            reasons.Add(issue switch
            {
                InvoiceItemIssue.OriginalUnreadable => InvoiceRejectionReason.OriginalUnreadable,
                InvoiceItemIssue.LineTotalUnreadable => InvoiceRejectionReason.MissingLineTotal,
                InvoiceItemIssue.LineTotalUncertain => InvoiceRejectionReason.UncertainLineTotal,
                InvoiceItemIssue.InvalidLineTotal => InvoiceRejectionReason.InvalidLineTotal,
                InvoiceItemIssue.FractionalCent => InvoiceRejectionReason.FractionalCent,
                _ => InvoiceRejectionReason.InvalidFields
            });
        if (string.IsNullOrWhiteSpace(item.OriginalDescription) || string.IsNullOrWhiteSpace(description))
            reasons.Add(InvoiceRejectionReason.OriginalUnreadable);
        if (description?.Length > 255) reasons.Add(InvoiceRejectionReason.DescriptionTooLong);
        if (item.LineTotal is null)
        {
            if (!reasons.Any(reason => reason is InvoiceRejectionReason.MissingLineTotal or InvoiceRejectionReason.UncertainLineTotal
                or InvoiceRejectionReason.InvalidLineTotal or InvoiceRejectionReason.FractionalCent))
                reasons.Add(InvoiceRejectionReason.MissingLineTotal);
        }
        else if (item.LineTotal <= 0) reasons.Add(InvoiceRejectionReason.NonPositiveLineTotal);
        else if (decimal.Round(item.LineTotal.Value, 2) != item.LineTotal) reasons.Add(InvoiceRejectionReason.FractionalCent);
        else if (!CanRepresentAmount(item.LineTotal.Value)) reasons.Add(InvoiceRejectionReason.AmountNotRepresentable);
        return reasons.Distinct().ToArray();
    }

    private static bool TrySum(IEnumerable<decimal> amounts, out decimal total)
    {
        total = 0;
        try { foreach (decimal amount in amounts) total += amount; return true; }
        catch (OverflowException) { return false; }
    }

    private static bool CanRepresentAmount(decimal amount)
    {
        try { return decimal.Round((decimal)(double)amount, 2) == amount; }
        catch (OverflowException) { return false; }
    }
}
