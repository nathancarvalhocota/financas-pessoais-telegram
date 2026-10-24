using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Models;

namespace FinanceBot.Api.Commands.Handlers;

public sealed class ModelSelectionCommandHandler(IModelSelectionRepository repository)
{
    public async Task<ModelSelectionResult> HandleAsync(string messageText, CancellationToken cancellationToken)
    {
        string[] tokens = messageText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length is < 1 or > 2
            || !string.Equals(tokens[0], "/model", StringComparison.OrdinalIgnoreCase)
            || (tokens.Length == 2 && !ModelCatalog.Contains(tokens[1])))
            return new ModelSelectionResult.InvalidInput();

        if (tokens.Length == 1)
            return new ModelSelectionResult.Queried(await repository.GetSelectedModelAsync(cancellationToken));

        await repository.SetSelectedModelAsync(tokens[1], cancellationToken);
        return new ModelSelectionResult.Updated(tokens[1]);
    }
}
