namespace FinanceBot.Api.Invoices;

public sealed class InvoiceOptions
{
    public int PreparationTimeoutSeconds { get; set; } = 60;
    public int PersistenceTimeoutSeconds { get; set; } = 30;
    public int DeliveryTimeoutSeconds { get; set; } = 5;
    public int MaximumImageBytes { get; set; } = 10 * 1024 * 1024;
    // Includes base64 expansion, JSON escaping and schema/instruction overhead.
    public int MaximumRequestBytes { get; set; } = 16 * 1024 * 1024;
    public int MaximumResponseBytes { get; set; } = 1024 * 1024;
    public int MaximumItems { get; set; } = 300;
}
