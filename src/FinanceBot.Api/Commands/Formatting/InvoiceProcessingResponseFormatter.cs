using System.Globalization;
using System.Text;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Categories;

namespace FinanceBot.Api.Commands.Formatting;

public static class InvoiceProcessingResponseFormatter
{
    public static IReadOnlyList<string> Format(RegisterExpenseInvoiceResult result)
    {
        var text = new StringBuilder("Importação de nota\n");
        if (result.Category is { } category) text.AppendLine($"Categoria: {CategoryCatalog.GetDisplayName(category)}");
        if (result.Model is not null) text.AppendLine($"Modelo: {result.Model}");
        if (result.FailureReason == "invalid_category")
        {
            text.AppendLine("Envie novamente a foto com somente a categoria na legenda. Nenhuma despesa foi salva.");
            text.Append("Categorias: ").AppendJoin(", ", CategoryCatalog.GetAll().Select(CategoryCatalog.GetDisplayName));
        }
        else
        {
            text.AppendLine(result.State switch
            {
                InvoiceRegistrationState.Confirmed => "Despesas registradas:",
                InvoiceRegistrationState.PartiallyConfirmed => "Despesas registradas parcialmente; há rejeições ou problemas de leitura:",
                InvoiceRegistrationState.Unknown => "Resultado da gravação desconhecido. Total registrado desconhecido. Confira /listar antes de reenviar.",
                _ => "Nenhuma despesa foi salva."
            });
            foreach (InvoiceRegisteredExpense expense in result.Expenses)
            {
                text.AppendLine($"ID {expense.Id}: {expense.Description} — R$ {expense.Amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR"))}");
                if (!string.Equals(expense.Description, expense.OriginalDescription, StringComparison.Ordinal))
                    text.AppendLine($"Original: {expense.OriginalDescription}");
            }
            text.AppendLine($"Itens elegíveis extraídos: {result.EligibleItems.Count}; rejeitados: {result.RejectedItems.Count}; despesas confirmadas: {result.Expenses.Count}.");
            if (result.State is InvoiceRegistrationState.NotSaved or InvoiceRegistrationState.Unknown && result.EligibleItems.Count > 0)
            {
                text.AppendLine("Itens elegíveis extraídos (não confirmados como registrados):");
                foreach (InvoiceEligibleItem item in result.EligibleItems)
                {
                    text.AppendLine($"Item {item.Sequence}: {item.Description} — R$ {Money(item.Amount)}");
                    if (!string.Equals(item.Description, item.OriginalDescription, StringComparison.Ordinal))
                        text.AppendLine($"Original: {item.OriginalDescription}");
                }
            }
            if (result.RejectedItems.Count > 0)
            {
                text.AppendLine("Itens rejeitados (não registrados):");
                foreach (InvoiceRejectedItem item in result.RejectedItems)
                {
                    string position = item.Position is { } value ? $" (posição na nota: {value})" : "";
                    text.AppendLine($"Item {item.Sequence}{position}: {item.OriginalDescription ?? "(sem identificação legível)"}");
                    text.AppendLine($"Motivos: {string.Join("; ", item.Reasons.Select(Rejection))}");
                }
            }
            InvoiceReconciliation reconciliation = result.Reconciliation;
            text.AppendLine($"Total geral da nota: {Amount(reconciliation.InvoiceTotal, "indisponível ou não confiável")}");
            text.AppendLine($"Soma elegível extraída: {Amount(reconciliation.EligibleTotal, "indisponível")}");
            text.AppendLine($"Total registrado confirmado: {Amount(reconciliation.RegisteredTotal, "desconhecido")}");
            text.AppendLine($"Diferença nota - soma elegível: {Amount(reconciliation.InvoiceMinusEligible, "indisponível")}");
            text.AppendLine($"Diferença elegível - registrado: {Amount(reconciliation.EligibleMinusRegistered, "indisponível")}");
            text.AppendLine(reconciliation.State switch
            {
                InvoiceReconciliationState.Consistent => "Conferência de totais: consistente em centavos. Isso não comprova leitura completa da nota.",
                InvoiceReconciliationState.Divergent => "Conferência de totais: divergente. Valores não foram ajustados; a diferença não determina sua causa.",
                _ => "Conferência de totais: impossível com as bases disponíveis."
            });
            foreach (string issue in result.Issues) text.AppendLine($"Aviso: {issue}");
            if (result.Progress is { } progress)
                text.AppendLine(ExpenseFinancialFeedbackFormatter.FormatProgress(progress));
            if (result.Alert is { } alert)
                text.AppendLine(ExpenseFinancialFeedbackFormatter.FormatAlert(alert));
            if (result.FinancialEvaluationUnavailable)
                text.AppendLine("Aviso: avaliação de limite e alerta indisponível. As despesas acima continuam confirmadas; não repita o registro por esse aviso.");
            if (result.FailureReason is not null)
                text.AppendLine($"Falha na etapa {result.FailureStage}. Confira a foto e use /model para consultar ou trocar o modelo manualmente.");
            text.Append("Confira /listar; corrija com /compra ou /deletar <ID>. Reenviar a nota inteira pode duplicar despesas já salvas.");
        }
        return Split(text.ToString());
    }

    private static string Money(decimal amount) => amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR"));
    private static string Amount(decimal? amount, string unavailable) => amount is { } value ? $"R$ {Money(value)}" : unavailable;

    private static string Rejection(InvoiceRejectionReason reason) => reason switch
    {
        InvoiceRejectionReason.InvalidFields => "campos da linha inválidos",
        InvoiceRejectionReason.OriginalUnreadable => "descrição original ausente ou ilegível",
        InvoiceRejectionReason.MissingLineTotal => "total explícito da linha ausente ou ilegível",
        InvoiceRejectionReason.InvalidLineTotal => "total da linha inválido",
        InvoiceRejectionReason.UncertainLineTotal => "total da linha incerto",
        InvoiceRejectionReason.NonPositiveLineTotal => "total da linha deve ser positivo",
        InvoiceRejectionReason.FractionalCent => "valor com fração adicional de centavo",
        InvoiceRejectionReason.DescriptionTooLong => "descrição escolhida acima de 255 caracteres",
        InvoiceRejectionReason.AmountNotRepresentable => "valor não pode ser preservado em centavos no armazenamento atual",
        _ => "item recusado pelas regras de despesa"
    };

    public static IReadOnlyList<string> Split(string text)
    {
        var parts = new List<string>();
        int offset = 0;
        while (offset < text.Length)
        {
            int count = Math.Min(4096, text.Length - offset);
            if (offset + count < text.Length && char.IsHighSurrogate(text[offset + count - 1]) && char.IsLowSurrogate(text[offset + count])) count--;
            parts.Add(text.Substring(offset, count));
            offset += count;
        }
        return parts;
    }
}
