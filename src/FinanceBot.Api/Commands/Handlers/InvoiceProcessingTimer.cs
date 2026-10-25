using FinanceBot.Api.Commands.Results;

namespace FinanceBot.Api.Commands.Handlers;

internal sealed class InvoiceProcessingTimer(TimeProvider time)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, double> _elapsed = new(StringComparer.Ordinal);
    private string _stage = "selection";
    private long _started = time.GetTimestamp();

    public void MoveTo(string stage)
    {
        lock (_gate)
        {
            long now = time.GetTimestamp();
            _elapsed[_stage] = Duration(_stage, now);
            _stage = stage;
            _started = now;
        }
    }

    public InvoiceProcessingTimings Snapshot()
    {
        lock (_gate)
        {
            long now = time.GetTimestamp();
            return new(Duration("selection", now), Duration("getFile", now), Duration("download", now),
                Duration("extraction", now), Duration("validation", now), Duration("persistence", now), Duration("financialEvaluation", now));
        }
    }

    private double Duration(string stage, long now) => _elapsed.GetValueOrDefault(stage)
        + (_stage == stage ? time.GetElapsedTime(_started, now).TotalMilliseconds : 0);
}
