using System.Data.Common;
using System.Text.Json;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Categories;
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
    TimeProvider timeProvider)
{
    public async Task<RegisterExpenseInvoiceResult> HandleAsync(string? caption, IReadOnlyList<InvoicePhoto> representations,
        DateTimeOffset messageDateUtc, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(caption) || !CategoryCatalog.TryParse(caption, out Category category))
            return new(InvoiceRegistrationState.NotSaved, null, null, [], [], "category", "invalid_category");
        string? model = null;
        string stage = "selection";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.PreparationTimeoutSeconds), timeProvider);
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            model = await models.GetSelectedModelAsync(preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            if (!ModelCatalog.Contains(model)) throw new InvoiceProcessingException("selection", "invalid_model");
            stage = "download";
            InvoicePhoto? photo = representations.OrderByDescending(p => (long)p.Width * p.Height)
                .ThenByDescending(p => p.Width).ThenByDescending(p => p.Height).ThenBy(p => p.FileId, StringComparer.Ordinal).FirstOrDefault();
            if (photo is null) throw new InvoiceProcessingException("download", "invalid_photo");
            InvoiceImage image = await photos.DownloadAsync(photo, preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            stage = "extraction";
            InvoiceExtractionResult extracted = await extraction.ExtractAsync(model, image, preparation.Token);
            preparation.Token.ThrowIfCancellationRequested();
            stage = "validation";
            if (extracted.Items.Count == 0 || extracted.Items.Count > options.Value.MaximumItems || extracted.Issues.Count > 0)
                return new(InvoiceRegistrationState.NotSaved, category, model, [], ["A extração está incompleta ou excede os limites. Nenhuma despesa foi salva."], stage, "invalid_extraction");

            var batch = new List<Expense>();
            var originals = new List<string>();
            foreach (InvoiceExtractionItem item in extracted.Items)
            {
                preparation.Token.ThrowIfCancellationRequested();
                string? description = !item.InterpretationUncertain && !string.IsNullOrWhiteSpace(item.InterpretedDescription)
                    ? item.InterpretedDescription.Trim() : item.OriginalDescription?.Trim();
                if (string.IsNullOrWhiteSpace(item.OriginalDescription) || string.IsNullOrWhiteSpace(description) || description.Length > 255
                    || item.Issues.Count > 0 || item.LineTotal is not > 0 || decimal.Round(item.LineTotal.Value, 2) != item.LineTotal.Value
                    || !CanRepresentAmount(item.LineTotal.Value))
                    return new(InvoiceRegistrationState.NotSaved, category, model, [], ["Há item sem descrição ou total explícito confiável, com valor inválido ou descrição acima de 255 caracteres. Nenhuma despesa foi salva nesta etapa."], stage, "invalid_item");
                ExpenseCreationResult created = Expense.Create((double)item.LineTotal.Value, description, category, messageDateUtc.UtcDateTime);
                if (created is not ExpenseCreationResult.Success success)
                    return new(InvoiceRegistrationState.NotSaved, category, model, [], ["Item recusado pelas regras de despesa."], stage, "invalid_item");
                batch.Add(success.Expense);
                originals.Add(item.OriginalDescription.Trim());
            }
            preparation.Token.ThrowIfCancellationRequested();
            // Persistence gets its full own budget, never the nearly-expired preparation token.
            using var persistenceDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.PersistenceTimeoutSeconds), timeProvider);
            using var persistence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, persistenceDeadline.Token);
            stage = "persistence";
            ExpenseBatchResult saved = await expenses.AddBatchAsync(batch, persistence.Token);
            return saved switch
            {
                ExpenseBatchResult.Confirmed confirmed => new(InvoiceRegistrationState.Confirmed, category, model,
                    confirmed.Expenses.Select((expense, index) => new InvoiceRegisteredExpense(expense.Id, expense.Description, originals[index], decimal.Round((decimal)expense.Amount, 2))).ToArray(), []),
                ExpenseBatchResult.NotSaved => new(InvoiceRegistrationState.NotSaved, category, model, [], [], stage, "not_saved"),
                _ => new(InvoiceRegistrationState.Unknown, category, model, [], [], stage, "commit_unknown")
            };
        }
        catch (InvoiceProcessingException exception)
        {
            return new(InvoiceRegistrationState.NotSaved, category, model, [], [], exception.Stage, exception.Reason, exception.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException or DbException)
        {
            // Once persistence has started, cancellation or transport alone cannot prove rollback.
            return new(stage == "persistence" ? InvoiceRegistrationState.Unknown : InvoiceRegistrationState.NotSaved,
                category, model, [], [], stage, exception is OperationCanceledException ? "cancelled" : "operation_failed",
                exception is HttpRequestException http ? (int?)http.StatusCode : null);
        }
    }

    private static bool CanRepresentAmount(decimal amount)
    {
        try { return decimal.Round((decimal)(double)amount, 2) == amount; }
        catch (OverflowException) { return false; }
    }
}
