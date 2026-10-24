using FinanceBot.Domain.Models;
using FinanceBot.Infrastructure.Persistence;
using FinanceBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FinanceBot.IntegrationTests.Infrastructure;

public sealed class ModelSelectionRepositoryTests
{
    [Fact]
    public async Task DefaultAndEverySelection_PersistInOneRowAcrossContexts()
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using (var setup = new FinanceBotDbContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
            Assert.Equal("gemini-3.8-flash", await new ModelSelectionRepository(setup).GetSelectedModelAsync(CancellationToken.None));
        }

        foreach (string model in new[] { "gemini-3.8-flash", "gemini-3.6-flash", "gemini-3.5-flash-lite", "gemini-3.1-flash-lite" })
        {
            await using (var writing = new FinanceBotDbContext(options))
                await new ModelSelectionRepository(writing).SetSelectedModelAsync(model, CancellationToken.None);

            await using var reading = new FinanceBotDbContext(options);
            Assert.Equal(model, await new ModelSelectionRepository(reading).GetSelectedModelAsync(CancellationToken.None));
            ModelSelection row = Assert.Single(await reading.ModelSelections.ToListAsync());
            Assert.Equal(1, row.Id);
            Assert.Equal(model, row.Model);
            Assert.Empty(await reading.Expenses.ToListAsync());
            Assert.Empty(await reading.CategoryLimits.ToListAsync());
        }
    }

    [Fact]
    public async Task InvalidSelection_IsRejectedWithoutChangingStoredChoice()
    {
        var options = new DbContextOptionsBuilder<FinanceBotDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var context = new FinanceBotDbContext(options);
        var repository = new ModelSelectionRepository(context);
        await repository.SetSelectedModelAsync("gemini-3.6-flash", CancellationToken.None);

        await Assert.ThrowsAsync<ArgumentException>(() => repository.SetSelectedModelAsync("unknown", CancellationToken.None));

        Assert.Equal("gemini-3.6-flash", await repository.GetSelectedModelAsync(CancellationToken.None));
        Assert.Equal("gemini-3.6-flash", Assert.Single(await context.ModelSelections.ToListAsync()).Model);
    }
}
