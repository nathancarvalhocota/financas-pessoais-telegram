using System.Text.Json;
using FinanceBot.Api.Commands;
using FinanceBot.Domain.Billing;

namespace FinanceBot.Api.Ai;

internal sealed record CycleComparisonAlignment(
    FinancialToolFilter Current, FinancialToolFilter Previous, int MessageCycleDay, int ComparedCycleDay,
    bool LimitedByShorterCycle, bool LocalTimeAdjusted)
{
    internal static CycleComparisonAlignment? TryCreate(FinancialToolFilter current, JsonElement currentPeriod,
        FinancialToolFilter previous, JsonElement previousPeriod, DateTimeOffset reference)
    {
        if (!IsCycle(currentPeriod) || !IsCycle(previousPeriod)) return null;
        BillingCycle messageCycle = BillingCycle.GetBillingCycle(current.Today);
        bool currentIsOngoing = current.Start == messageCycle.StartDate && current.End == messageCycle.EndDate;
        bool previousIsOngoing = previous.Start == messageCycle.StartDate && previous.End == messageCycle.EndDate;
        bool currentIsClosed = current.End < messageCycle.StartDate;
        bool previousIsClosed = previous.End < messageCycle.StartDate;
        if (!(currentIsOngoing && previousIsClosed || previousIsOngoing && currentIsClosed)) return null;

        FinancialToolFilter closed = currentIsOngoing ? previous : current;
        int elapsedDay = current.Today.DayNumber - messageCycle.StartDate.DayNumber + 1;
        int closedLength = closed.End!.Value.DayNumber - closed.Start!.Value.DayNumber + 1;
        int comparedDay = Math.Min(elapsedDay, closedLength);
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        TimeOnly localTime = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(reference, zone).DateTime);

        (FinancialToolFilter alignedCurrent, bool currentAdjusted) = Cut(current, currentIsOngoing);
        (FinancialToolFilter alignedPrevious, bool previousAdjusted) = Cut(previous, previousIsOngoing);
        return new(alignedCurrent, alignedPrevious, elapsedDay, comparedDay, comparedDay < elapsedDay, currentAdjusted || previousAdjusted);

        (FinancialToolFilter Period, bool Adjusted) Cut(FinancialToolFilter period, bool ongoing)
        {
            DateTime requestedLocal = period.Start!.Value.AddDays(comparedDay - 1).ToDateTime(localTime);
            // Preserve the original instant even when the message falls in a repeated local hour.
            DateTime endUtc = ongoing && comparedDay == elapsedDay ? reference.UtcDateTime : DateTimeConverter.GetUtcDateTime(requestedLocal);
            DateTime fullEndUtc = DateTimeConverter.GetUtcDate(period.End!.Value.AddDays(1));
            bool includeEnd = endUtc < fullEndUtc;
            if (!includeEnd) endUtc = fullEndUtc;
            bool adjusted = TimeZoneInfo.ConvertTimeFromUtc(endUtc, zone) != requestedLocal;
            return (period with { Filter = period.Filter with { EndUtc = endUtc, IncludeEnd = includeEnd } }, adjusted);
        }
    }

    private static bool IsCycle(JsonElement period) => period.GetProperty("kind").GetString()
        is "current_cycle" or "previous_cycle" or "billing_cycle";
}
