using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FinanceBot.Infrastructure.Repositories;

public sealed class ModelSelectionRepository(FinanceBotDbContext context) : IModelSelectionRepository
{
    public async Task<string> GetSelectedModelAsync(CancellationToken cancellationToken)
    {
        return await context.ModelSelections.AsNoTracking()
            .Where(selection => selection.Id == ModelSelection.GlobalId)
            .Select(selection => selection.Model)
            .SingleOrDefaultAsync(cancellationToken) ?? ModelCatalog.DefaultModel;
    }

    public async Task SetSelectedModelAsync(string model, CancellationToken cancellationToken)
    {
        ModelSelection requested = ModelSelection.Create(model);
        ModelSelection? existing = await context.ModelSelections
            .SingleOrDefaultAsync(selection => selection.Id == ModelSelection.GlobalId, cancellationToken);
        if (existing is null)
            context.ModelSelections.Add(requested);
        else
            existing.Select(model);

        await context.SaveChangesAsync(cancellationToken);
    }
}
