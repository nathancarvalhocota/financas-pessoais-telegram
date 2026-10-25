using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Categories;

namespace FinanceBot.Api.Commands.Formatting;

public static class RegisterExpenseFormatter
{
    public static string Format(RegisterExpenseResult result) => result switch
    {
        RegisterExpenseResult.Failure failure => FormatError(failure.Error),
        RegisterExpenseResult.Success success => FormatSuccess(success),
        _ => throw new InvalidOperationException("Unknown expense result.")
    };

    private static string FormatError(RegisterExpenseError error) => error switch
    {
        RegisterExpenseError.InvalidSyntax => "Uso correto: /compra <VALOR>, <DESCRICAO>, <CATEGORIA>. " +
            "Exemplo: /compra 58,90, Almoco, Mercado",
        RegisterExpenseError.InvalidAmount => "Valor invalido. Use um numero positivo, exemplo: 58,90",
        RegisterExpenseError.MissingDescription => "Descricao obrigatoria no comando /compra.",
        RegisterExpenseError.UnknownCategory unknown => CategoryCommandMessages.InvalidCategory(unknown.Text),
        _ => throw new InvalidOperationException("Unknown expense error.")
    };

    private static string FormatSuccess(RegisterExpenseResult.Success result)
    {
        string category = CategoryCatalog.GetDisplayName(result.Expense.Category);
        string response = $"Compra registrada: R$ {BrazilianCurrencyFormatter.FormatAmount(result.Expense.Amount)} - {category}";
        if (result.Progress is { } progress)
        {
            response += $"\n{ExpenseFinancialFeedbackFormatter.FormatProgress(progress)}";
        }

        return result.Alert is { } alert ? $"{response}\n\n{ExpenseFinancialFeedbackFormatter.FormatAlert(alert)}" : response;
    }
}
