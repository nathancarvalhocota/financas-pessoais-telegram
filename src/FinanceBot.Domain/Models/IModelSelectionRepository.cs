namespace FinanceBot.Domain.Models;

public interface IModelSelectionRepository
{
    Task<string> GetSelectedModelAsync(CancellationToken cancellationToken);
    Task SetSelectedModelAsync(string model, CancellationToken cancellationToken);
}
