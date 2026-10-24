using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Models;

namespace FinanceBot.Api.Commands.Formatting;

public static class ModelSelectionFormatter
{
    public static string Format(ModelSelectionResult result) => result switch
    {
        ModelSelectionResult.Queried queried =>
            $"Modelo global selecionado: {queried.Model}\n\n" + UsageAndCatalog,
        ModelSelectionResult.Updated updated =>
            $"Modelo global alterado para {updated.Model}. A seleção é compartilhada por todos os chats autorizados.",
        ModelSelectionResult.InvalidInput => UsageAndCatalog,
        _ => throw new ArgumentOutOfRangeException(nameof(result))
    };

    private static string UsageAndCatalog =>
        "Uso correto: /model ou /model <modelo>\n\nModelos disponíveis:\n" +
        string.Join("\n", ModelCatalog.Models);
}
