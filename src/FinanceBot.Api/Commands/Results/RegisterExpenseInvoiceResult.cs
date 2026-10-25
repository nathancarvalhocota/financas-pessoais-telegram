using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;

namespace FinanceBot.Api.Commands.Results;

public enum InvoiceRegistrationState { Confirmed, PartiallyConfirmed, NotSaved, Unknown }

public enum InvoiceReconciliationState { Consistent, Divergent, Unavailable }

public enum InvoiceCancellationSource { RequestAborted, PreparationTimeout, PersistenceTimeout, ApplicationStopping, DependencyCancellation, DeliveryTimeout }

public sealed record InvoiceProcessingTimings(
    double SelectionMs = 0, double GetFileMs = 0, double DownloadMs = 0,
    double ExtractionMs = 0, double ValidationMs = 0, double PersistenceMs = 0, double FinancialEvaluationMs = 0);

public enum InvoiceRejectionReason
{
    InvalidFields,
    OriginalUnreadable,
    MissingLineTotal,
    InvalidLineTotal,
    UncertainLineTotal,
    NonPositiveLineTotal,
    FractionalCent,
    DescriptionTooLong,
    AmountNotRepresentable,
    DomainRejected
}

public sealed record InvoiceEligibleItem(int Sequence, int? Position, string Description, string OriginalDescription, decimal Amount);

public sealed record InvoiceRejectedItem(int Sequence, int? Position, string? OriginalDescription, IReadOnlyList<InvoiceRejectionReason> Reasons);

public sealed record InvoiceReconciliation(
    InvoiceReconciliationState State,
    decimal? InvoiceTotal,
    decimal? EligibleTotal,
    decimal? RegisteredTotal,
    decimal? InvoiceMinusEligible,
    decimal? EligibleMinusRegistered);

public sealed record InvoiceRegisteredExpense(int Id, string Description, string OriginalDescription, decimal Amount);

public sealed record RegisterExpenseInvoiceResult(
    InvoiceRegistrationState State,
    Category? Category,
    string? Model,
    IReadOnlyList<InvoiceRegisteredExpense> Expenses,
    IReadOnlyList<string> Issues,
    string? FailureStage = null,
    string? FailureReason = null,
    int? StatusCode = null)
{
    public IReadOnlyList<InvoiceEligibleItem> EligibleItems { get; init; } = [];
    public IReadOnlyList<InvoiceRejectedItem> RejectedItems { get; init; } = [];
    public InvoiceReconciliation Reconciliation { get; init; } = new(InvoiceReconciliationState.Unavailable, null, null, null, null, null);
    public CategoryLimitProgress? Progress { get; init; }
    public SpendingPaceAlert? Alert { get; init; }
    public bool FinancialEvaluationUnavailable { get; init; }
    public string? FailureExceptionType { get; init; }
    public string? FinancialEvaluationExceptionType { get; init; }
    public InvoiceCancellationSource? CancellationSource { get; init; }
    public bool RequestAborted { get; init; }
    public bool PreparationExpired { get; init; }
    public bool PersistenceExpired { get; init; }
    public bool ApplicationStopping { get; init; }
    public InvoiceProcessingTimings Timings { get; init; } = new();
}
