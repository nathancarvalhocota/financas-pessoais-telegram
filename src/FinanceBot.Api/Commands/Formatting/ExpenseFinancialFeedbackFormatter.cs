using System.Text;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Billing;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;

namespace FinanceBot.Api.Commands.Formatting;

internal static class ExpenseFinancialFeedbackFormatter
{
    public static string FormatProgress(CategoryLimitProgress progress)
    {
        string category = CategoryCatalog.GetDisplayName(progress.Category);
        string spending = BrazilianCurrencyFormatter.FormatAmount(progress.TotalSpent);
        string limit = BrazilianCurrencyFormatter.FormatAmount(progress.Limit);
        return progress.IsExceeded
            ? $"⚠ Limite de {category} ultrapassado: R$ {spending} de R$ {limit}"
            : $"{category}: R$ {spending} de R$ {limit} ({progress.Percentage}%)";
    }

    public static string FormatAlert(SpendingPaceAlert alert)
    {
        var text = new StringBuilder();
        text.AppendLine(alert.Level switch
        {
            SpendingAlertLevel.Urgent => "🚨 ALERTA URGENTE: gasto do ciclo o dobro do anterior",
            SpendingAlertLevel.Danger => "🚨 ALERTA VERMELHO: gasto do ciclo muito acima do anterior",
            _ => "⚠️ ALERTA AMARELO: gasto do ciclo acima do anterior"
        });
        text.AppendLine();
        text.AppendLine($"Ciclo atual ({alert.CurrentCycle.StartDate:dd/MM/yyyy} a {alert.CurrentCycle.EndDate:dd/MM/yyyy}): R$ {BrazilianCurrencyFormatter.FormatAmount(alert.CurrentTotal)}");
        text.AppendLine($"Ciclo anterior ({alert.PreviousCycle.StartDate:dd/MM/yyyy} a {alert.PreviousCycle.EndDate:dd/MM/yyyy}): R$ {BrazilianCurrencyFormatter.FormatAmount(alert.PreviousTotal)}");
        text.AppendLine($"Gasto atual: {alert.Percentage}% do ciclo anterior ({BrazilianCurrencyFormatter.FormatSignedAmount(alert.Difference)}).");
        text.AppendLine();
        text.AppendLine("Categorias:");
        foreach (CategorySpendingComparison category in alert.Categories)
        {
            text.Append($"• {CategoryCatalog.GetDisplayName(category.Category)}: R$ {BrazilianCurrencyFormatter.FormatAmount(category.CurrentTotal)} vs R$ {BrazilianCurrencyFormatter.FormatAmount(category.PreviousTotal)} ");
            text.AppendLine(category.Comparison switch
            {
                SpendingComparison.NoSpending => "(sem gastos nos dois períodos)",
                SpendingComparison.NoHistory => "(sem histórico comparável)",
                SpendingComparison.Comparable comparable => $"({comparable.Percentage}%, {BrazilianCurrencyFormatter.FormatSignedAmount(comparable.Difference)})",
                _ => throw new InvalidOperationException("Unknown spending comparison.")
            });
        }
        return text.ToString().TrimEnd();
    }
}
