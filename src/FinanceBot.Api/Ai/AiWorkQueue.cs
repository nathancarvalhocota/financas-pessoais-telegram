using System.Threading.Channels;
using FinanceBot.Domain.Models;
using Microsoft.Extensions.Options;

namespace FinanceBot.Api.Ai;

public enum AiAcceptance { Accepted, Duplicate, Full }

public sealed record AiWork(long ChatId, string Question, string Model, DateTimeOffset Reference, long AcceptedTimestamp);

public sealed class AiWorkQueue
{
    private readonly Channel<AiWork> _channel;
    private readonly Dictionary<long, long> _updates = new();
    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private readonly AiOptions _options;

    public AiWorkQueue(TimeProvider time, IOptions<AiOptions> options)
    {
        _time = time;
        _options = options.Value;
        _channel = Channel.CreateBounded<AiWork>(new BoundedChannelOptions(_options.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            AllowSynchronousContinuations = false
        });
    }

    public ChannelReader<AiWork> Reader => _channel.Reader;

    public async Task<AiAcceptance> AcceptAsync(long? updateId, long chatId, string question,
        DateTimeOffset reference, IModelSelectionRepository models, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            foreach (long expired in _updates.Where(pair => _time.GetElapsedTime(pair.Value) >= TimeSpan.FromMinutes(_options.DeduplicationMinutes))
                         .Select(pair => pair.Key).ToArray()) _updates.Remove(expired);
            if (updateId is { } id)
            {
                if (_updates.ContainsKey(id)) return AiAcceptance.Duplicate;
                if (_updates.Count >= _options.DeduplicationCapacity)
                    _updates.Remove(_updates.MinBy(pair => pair.Value).Key);
                // Reserve before configuration IO so concurrent deliveries cannot both enter.
                _updates.Add(id, _time.GetTimestamp());
            }
        }

        bool accepted = false;
        try
        {
            string model = await models.GetSelectedModelAsync(cancellationToken);
            if (!ModelCatalog.Contains(model)) throw new InvalidDataException("Invalid selected model.");
            cancellationToken.ThrowIfCancellationRequested();
            accepted = _channel.Writer.TryWrite(new AiWork(chatId, question, model, reference, _time.GetTimestamp()));
            return accepted ? AiAcceptance.Accepted : AiAcceptance.Full;
        }
        finally
        {
            if (!accepted && updateId is { } id)
                lock (_gate) _updates.Remove(id);
        }
    }
}
