using FinanceBot.Api.Ai;
using FinanceBot.Domain.Models;
using Microsoft.Extensions.Options;
using Xunit;

namespace FinanceBot.UnitTests.Api;

public sealed class AiWorkQueueTests
{
    [Fact]
    public async Task DeduplicationIsAtomicBeforeModelLoadAndDoesNotDeduplicateQuestionText()
    {
        var clock = new QueueClock();
        var queue = new AiWorkQueue(clock, Options.Create(new AiOptions()));
        var models = new Models();
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        models.Next = () => pending.Task;
        Task<AiAcceptance> first = queue.AcceptAsync(1, 10, "igual", clock.GetUtcNow(), models, CancellationToken.None);
        Assert.Equal(AiAcceptance.Duplicate, await queue.AcceptAsync(1, 10, "igual", clock.GetUtcNow(), models, CancellationToken.None));
        Assert.Equal(1, models.Calls);
        clock.Advance(TimeSpan.FromSeconds(20));
        pending.SetResult(ModelCatalog.DefaultModel);
        Assert.Equal(AiAcceptance.Accepted, await first);
        AiWork work = await queue.Reader.ReadAsync();
        Assert.Equal(clock.GetTimestamp(), work.AcceptedTimestamp);
        models.Next = () => Task.FromResult(ModelCatalog.DefaultModel);
        Assert.Equal(AiAcceptance.Accepted, await queue.AcceptAsync(2, 10, "igual", work.Reference, models, CancellationToken.None));
        Assert.Equal(2, models.Calls);
    }

    [Fact]
    public async Task DeduplicationIsBoundedAndExpiresWhileQueueFullDoesNotRememberRejectedWork()
    {
        var clock = new QueueClock();
        var queue = new AiWorkQueue(clock, Options.Create(new AiOptions { QueueCapacity = 1, DeduplicationCapacity = 2, DeduplicationMinutes = 1 }));
        var models = new Models();
        async Task<AiAcceptance> Accept(long id) => await queue.AcceptAsync(id, 10, "pergunta", clock.GetUtcNow(), models, CancellationToken.None);
        Assert.Equal(AiAcceptance.Accepted, await Accept(1));
        Assert.Equal(AiAcceptance.Full, await Accept(2));
        await queue.Reader.ReadAsync();
        Assert.Equal(AiAcceptance.Accepted, await Accept(2));
        await queue.Reader.ReadAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(AiAcceptance.Accepted, await Accept(3));
        await queue.Reader.ReadAsync();
        Assert.Equal(AiAcceptance.Duplicate, await Accept(2));
        Assert.Equal(AiAcceptance.Accepted, await Accept(1));
        await queue.Reader.ReadAsync();
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(AiAcceptance.Accepted, await Accept(1));
    }

    [Fact]
    public async Task FailedModelLoadReleasesReservationWithoutAcceptingWork()
    {
        var clock = new QueueClock();
        var queue = new AiWorkQueue(clock, Options.Create(new AiOptions()));
        var models = new Models { Next = () => throw new InvalidOperationException("private") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.AcceptAsync(1, 10, "pergunta", clock.GetUtcNow(), models, CancellationToken.None));
        Assert.False(queue.Reader.TryRead(out _));
        models.Next = () => Task.FromResult(ModelCatalog.DefaultModel);
        Assert.Equal(AiAcceptance.Accepted, await queue.AcceptAsync(1, 10, "pergunta", clock.GetUtcNow(), models, CancellationToken.None));
    }

    private sealed class QueueClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan amount) => _ticks += amount.Ticks;
    }

    private sealed class Models : IModelSelectionRepository
    {
        public int Calls { get; private set; }
        public Func<Task<string>> Next { get; set; } = () => Task.FromResult(ModelCatalog.DefaultModel);
        public Task<string> GetSelectedModelAsync(CancellationToken cancellationToken) { Calls++; return Next(); }
        public Task SetSelectedModelAsync(string model, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
