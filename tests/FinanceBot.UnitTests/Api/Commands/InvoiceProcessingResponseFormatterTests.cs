using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Billing;
using FinanceBot.Domain.Categories;
using Xunit;

namespace FinanceBot.UnitTests.Api.Commands;

public sealed class InvoiceProcessingResponseFormatterTests
{
    [Fact]
    public void AccessoryFormattingFailurePreservesEveryConfirmedItemRejectionAndTotal()
    {
        var cycle = BillingCycle.GetBillingCycle(new DateOnly(2026, 10, 24));
        var result = new RegisterExpenseInvoiceResult(InvoiceRegistrationState.PartiallyConfirmed, Category.Mercado, "gemini-3.8-flash",
            [new(17, "Arroz", "ARROZ T1", 12.34m), new(18, "Feijão", "Feijão", 5m)], ["Linha não recuperada."])
        {
            RejectedItems = [new(3, 3, "Café", [InvoiceRejectionReason.MissingLineTotal])],
            Reconciliation = new(InvoiceReconciliationState.Consistent, 17.34m, 17.34m, 17.34m, 0, 0),
            // Deliberately broken accessory data exercises the formatter's failure boundary.
            Alert = new(SpendingAlertLevel.Warning, cycle, cycle, 17.34, 10, 173, 7.34, null!)
        };

        InvoiceFormattedReport formatted = InvoiceProcessingResponseFormatter.Prepare(result);
        string text = string.Concat(formatted.Parts);
        Assert.Equal("NullReferenceException", formatted.ExceptionType);
        Assert.Contains("ID 17: Arroz", text);
        Assert.Contains("ID 18: Feijão", text);
        Assert.Contains("Original: ARROZ T1", text);
        Assert.Contains("Café", text);
        Assert.Contains("Linha não recuperada.", text);
        Assert.Contains("Total registrado confirmado: R$ 17,34", text);
        Assert.Contains("apresentação de limite e alerta indisponível", text);
        Assert.DoesNotContain("Nenhuma despesa foi salva", text);
        Assert.All(formatted.Parts, part => Assert.InRange(part.Length, 1, 4096));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComplementaryFormattingFailureCannotEraseConfirmationOrInventUnknownTotals(bool unknown)
    {
        var result = new RegisterExpenseInvoiceResult(unknown ? InvoiceRegistrationState.Unknown : InvoiceRegistrationState.Confirmed,
            Category.Mercado, "gemini-3.8-flash", unknown ? [] : [new(42, "Produto confirmado", "Original", 1.23m)], null!);

        InvoiceFormattedReport formatted = InvoiceProcessingResponseFormatter.Prepare(result);
        string text = string.Concat(formatted.Parts);
        Assert.NotNull(formatted.ExceptionType);
        Assert.Contains("/listar", text);
        if (unknown)
        {
            Assert.Contains("Total registrado desconhecido", text);
            Assert.DoesNotContain("ID ", text);
            Assert.DoesNotContain("R$ 0,00", text);
        }
        else Assert.Contains("ID 42: Produto confirmado — R$ 1,23", text);
        Assert.DoesNotContain("Nenhuma despesa foi salva", text);
    }
}
