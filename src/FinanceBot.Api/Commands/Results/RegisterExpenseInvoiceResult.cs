using FinanceBot.Domain.Categories;

namespace FinanceBot.Api.Commands.Results;

public enum InvoiceRegistrationState { Confirmed, NotSaved, Unknown }

public sealed record InvoiceRegisteredExpense(int Id, string Description, string OriginalDescription, decimal Amount);

public sealed record RegisterExpenseInvoiceResult(
    InvoiceRegistrationState State,
    Category? Category,
    string? Model,
    IReadOnlyList<InvoiceRegisteredExpense> Expenses,
    IReadOnlyList<string> Issues,
    string? FailureStage = null,
    string? FailureReason = null,
    int? StatusCode = null);
