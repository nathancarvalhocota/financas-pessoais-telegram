using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Api.Commands.Handlers;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Models;
using Xunit;

namespace FinanceBot.UnitTests.Api.Commands;

public sealed class ModelSelectionCommandHandlerTests
{
    [Theory]
    [InlineData("/model unknown")]
    [InlineData("/model gemini-3.8-flash extra")]
    [InlineData("/model GEMINI-3.8-FLASH")]
    [InlineData("/model@FinanceBot")]
    [InlineData("/model@FinanceBot gemini-3.8-flash")]
    [InlineData("/models")]
    [InlineData("")]
    public async Task InvalidInput_ReturnsUsageAndExactCatalogWithoutAccessingPersistence(string input)
    {
        var repository = new RecordingRepository { RejectAccess = true };
        var handler = new ModelSelectionCommandHandler(repository);
        var result = await handler.HandleAsync(input, CancellationToken.None);

        Assert.IsType<ModelSelectionResult.InvalidInput>(result);
        Assert.Equal("Uso correto: /model ou /model <modelo>\n\nModelos disponíveis:\n" +
            "gemini-3.8-flash\ngemini-3.6-flash\ngemini-3.5-flash-lite\ngemini-3.1-flash-lite",
            ModelSelectionFormatter.Format(result));
    }

    [Fact]
    public async Task Query_ReadsSelectionAndPropagatesToken()
    {
        var repository = new RecordingRepository { Selected = "gemini-3.6-flash" };
        using var cancellation = new CancellationTokenSource();
        var result = await new ModelSelectionCommandHandler(repository).HandleAsync("  /MODEL \t", cancellation.Token);

        Assert.Equal(new ModelSelectionResult.Queried("gemini-3.6-flash"), result);
        Assert.Equal(cancellation.Token, repository.Token);
        Assert.StartsWith("Modelo global selecionado: gemini-3.6-flash\n\nUso correto: /model", ModelSelectionFormatter.Format(result));
    }

    [Fact]
    public async Task Update_OnlyConfirmsAfterPersistenceCompletes()
    {
        var repository = new RecordingRepository { PendingSave = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var cancellation = new CancellationTokenSource();
        Task<ModelSelectionResult> pending = new ModelSelectionCommandHandler(repository)
            .HandleAsync("/MODEL \t gemini-3.1-flash-lite  ", cancellation.Token);

        Assert.False(pending.IsCompleted);
        Assert.Equal(ModelCatalog.DefaultModel, repository.Selected);
        Assert.Equal(cancellation.Token, repository.Token);
        repository.PendingSave.SetResult();
        var result = await pending;

        Assert.Equal(new ModelSelectionResult.Updated("gemini-3.1-flash-lite"), result);
        Assert.Equal("gemini-3.1-flash-lite", repository.Selected);
        Assert.Equal("Modelo global alterado para gemini-3.1-flash-lite. A seleção é compartilhada por todos os chats autorizados.",
            ModelSelectionFormatter.Format(result));
    }

    [Fact]
    public async Task SaveFailureOrCancellation_PropagatesWithoutChangingSelection()
    {
        var repository = new RecordingRepository { RejectAccess = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ModelSelectionCommandHandler(repository)
            .HandleAsync("/model gemini-3.6-flash", CancellationToken.None));
        Assert.Equal(ModelCatalog.DefaultModel, repository.Selected);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        repository.RejectAccess = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ModelSelectionCommandHandler(repository)
            .HandleAsync("/model gemini-3.6-flash", cancellation.Token));
        Assert.Equal(ModelCatalog.DefaultModel, repository.Selected);
    }

    private sealed class RecordingRepository : IModelSelectionRepository
    {
        public string Selected { get; set; } = ModelCatalog.DefaultModel;
        public bool RejectAccess { get; set; }
        public CancellationToken Token { get; private set; }
        public TaskCompletionSource? PendingSave { get; init; }

        public Task<string> GetSelectedModelAsync(CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            if (RejectAccess) throw new InvalidOperationException();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Selected);
        }

        public async Task SetSelectedModelAsync(string model, CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            if (RejectAccess) throw new InvalidOperationException();
            cancellationToken.ThrowIfCancellationRequested();
            if (PendingSave is not null) await PendingSave.Task;
            Selected = model;
        }
    }
}
