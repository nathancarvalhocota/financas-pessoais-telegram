using FinanceBot.Domain.Billing;

namespace FinanceBot.Api.Commands;

internal static class DateTimeConverter
{
    private static readonly TimeZoneInfo SaoPauloTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public static (DateTime PeriodStartUtc, DateTime PeriodEndExclusiveUtc) GetUtcPeriod(DateOnly businessDate)
    {
        return GetUtcPeriod(BillingCycle.GetBillingCycle(businessDate));
    }

    public static (DateTime PeriodStartUtc, DateTime PeriodEndExclusiveUtc) GetUtcPeriod(BillingCycle cycle)
    {
        return GetUtcPeriod(cycle.StartDate, cycle.EndDate);
    }

    public static (DateTime PeriodStartUtc, DateTime PeriodEndExclusiveUtc) GetUtcPeriod(
        DateOnly startDate,
        DateOnly endDateInclusive)
    {
        return (
            GetUtcDate(startDate),
            GetUtcDate(endDateInclusive.AddDays(1)));
    }

    public static DateOnly GetBusinessDate(DateTime dateUtc)
    {
        DateTimeOffset localDateTime = TimeZoneInfo.ConvertTime(
            new DateTimeOffset(dateUtc, TimeSpan.Zero),
            SaoPauloTimeZone);

        return DateOnly.FromDateTime(localDateTime.DateTime);
    }

    public static DateTime GetUtcDate(DateOnly localDate)
    {
        return GetUtcDateTime(localDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified));
    }

    public static DateTime GetUtcDateTime(DateTime businessDateTime)
    {
        DateTime localDateTime = DateTime.SpecifyKind(businessDateTime, DateTimeKind.Unspecified);
        // Historical transitions can skip a local time. Use the first valid instant after that gap.
        if (SaoPauloTimeZone.IsInvalidTime(localDateTime))
        {
            localDateTime = localDateTime.AddTicks(-(localDateTime.Ticks % TimeSpan.TicksPerMinute));
            do { localDateTime = localDateTime.AddMinutes(1); }
            while (SaoPauloTimeZone.IsInvalidTime(localDateTime));
        }
        if (SaoPauloTimeZone.IsAmbiguousTime(localDateTime))
            return new DateTimeOffset(localDateTime, SaoPauloTimeZone.GetAmbiguousTimeOffsets(localDateTime).Max()).UtcDateTime;
        return TimeZoneInfo.ConvertTimeToUtc(localDateTime, SaoPauloTimeZone);
    }
}
