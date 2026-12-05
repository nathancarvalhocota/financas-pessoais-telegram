namespace FinanceBot.Api.Invoices;

public interface IInvoiceExtractionService
{
    Task<InvoiceExtractionResult> ExtractAsync(string model, InvoiceImage image, CancellationToken cancellationToken);
}

public sealed record InvoiceImage(byte[] Content, string MimeType);

public enum InvoiceItemIssue
{
    OriginalUnreadable,
    LineTotalUnreadable,
    LineTotalUncertain,
    InvalidFields,
    InvalidLineTotal,
    FractionalCent
}

public sealed record InvoiceExtractionItem(
    int? Position,
    string? OriginalDescription,
    string? InterpretedDescription,
    bool InterpretationUncertain,
    decimal? LineTotal,
    IReadOnlyList<InvoiceItemIssue> Issues);

public sealed record InvoiceExtractionResult(
    IReadOnlyList<InvoiceExtractionItem> Items,
    decimal? InvoiceTotal,
    IReadOnlyList<string> Issues);

public sealed class InvoiceProcessingException(string stage, string reason, int? statusCode = null, string? failureExceptionType = null) : Exception("Invoice processing failed.")
{
    public string Stage { get; } = stage;
    public string Reason { get; } = reason;
    public int? StatusCode { get; } = statusCode;
    public string? FailureExceptionType { get; } = failureExceptionType;
}
