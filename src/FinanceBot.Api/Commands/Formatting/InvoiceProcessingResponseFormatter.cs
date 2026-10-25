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
                InvoiceRegistrationState.Unknown => "Resultado da gravação desconhecido. Total registrado desconhecido. Confira /listar antes de reenviar.",
                _ => "Nenhuma despesa foi salva."
            });
            foreach (InvoiceRegisteredExpense expense in result.Expenses)
            {
                text.AppendLine($"ID {expense.Id}: {expense.Description} — R$ {expense.Amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR"))}");
                if (!string.Equals(expense.Description, expense.OriginalDescription, StringComparison.Ordinal))
                    text.AppendLine($"Original: {expense.OriginalDescription}");
            }
            foreach (string issue in result.Issues) text.AppendLine(issue);
            if (result.FailureReason is not null)
                text.AppendLine($"Falha na etapa {result.FailureStage}. Confira a foto e use /model para consultar ou trocar o modelo manualmente.");
            text.Append("Confira /listar; corrija com /compra ou /deletar <ID>. Reenviar a nota inteira pode duplicar despesas já salvas.");
        }
        return Split(text.ToString());
    }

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
