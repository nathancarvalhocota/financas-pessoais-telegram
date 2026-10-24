using System.Globalization;
using System.Text.Json;
using FinanceBot.Api.Commands;
using FinanceBot.Domain.Billing;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;

namespace FinanceBot.Api.Ai;

internal sealed record FinancialToolFilter(ExpenseSummaryFilter Filter, DateOnly? Start, DateOnly? End, DateOnly Today);

internal static class FinancialToolArguments
{
    internal const string AmountRangeSemantics = "Faixas de valor são finitas, inclusivas e excluem valores legados não finitos, inclusive com apenas um limite. Sem faixa, esses registros permanecem incluídos e sinalizados.";

    internal static FinancialToolFilter ParseFilter(JsonElement args, DateTimeOffset reference)
    {
        if (!args.TryGetProperty("period", out JsonElement period)) throw FinancialToolValidation.Create(FinancialToolError.MissingPeriod, "period");
        ValidateFields(period, "kind", "offset", "month", "year", "start", "end");
        string kind = RequiredString(period, "kind");
        DateOnly today = DateTimeConverter.GetBusinessDate(reference.UtcDateTime);
        (DateOnly? start, DateOnly? end) = ResolveDates(period, kind, today);
        DateTime? startUtc = start is { } first ? DateTimeConverter.GetUtcDate(first) : null;
        DateTime? requestedEndUtc = end is { } last ? DateTimeConverter.GetUtcDate(last.AddDays(1)) : null;
        bool ongoing = requestedEndUtc is null || reference.UtcDateTime < requestedEndUtc;
        DateTime effectiveEnd = ongoing ? reference.UtcDateTime : requestedEndUtc!.Value;

        Category? category = null;
        if (args.TryGetProperty("category", out _))
        {
            string name = RequiredString(args, "category");
            category = CategoryCatalog.GetAll().Cast<Category?>()
                .SingleOrDefault(value => CategoryCatalog.GetDisplayName(value!.Value) == name);
            if (category is null) throw FinancialToolValidation.Create(FinancialToolError.InvalidCategory, "category");
        }
        string? description = args.TryGetProperty("description", out _) ? RequiredString(args, "description") : null;
        double? minimum = OptionalAmount(args, "minimum_amount");
        double? maximum = OptionalAmount(args, "maximum_amount");
        if (minimum > maximum) throw FinancialToolValidation.Create(FinancialToolError.InvalidAmountRange, "minimum_amount");
        var filter = new ExpenseSummaryFilter(startUtc, effectiveEnd, ongoing, category, description, minimum, maximum);
        return new FinancialToolFilter(filter, start, end, today);
    }

    internal static (DateOnly? Start, DateOnly? End) ResolveDates(JsonElement period, string kind, DateOnly today)
    {
        switch (kind)
        {
            case "billing_cycle":
                ValidateFields(period, "kind", "offset");
                int offset = RequiredInteger(period, "offset", int.MinValue, int.MaxValue);
                DateOnly anchor = BillingCycle.GetBillingCycle(today).StartDate;
                long monthIndex = ((long)anchor.Year - 1) * 12 + anchor.Month - 1 + offset;
                // A cycle also needs the following month's 14th, so December 9999 cannot be represented.
                if (monthIndex < 0 || monthIndex > 9999L * 12 - 2)
                    throw FinancialToolValidation.Create(FinancialToolError.InvalidCycleOffset, "offset");
                DateOnly cycleStart = new((int)(monthIndex / 12) + 1, (int)(monthIndex % 12) + 1, 15);
                return (cycleStart, cycleStart.AddMonths(1).AddDays(-1));
            case "current_cycle":
            case "previous_cycle":
                ValidateFields(period, "kind");
                BillingCycle current = BillingCycle.GetBillingCycle(today);
                BillingCycle cycle = kind == "current_cycle" ? current : BillingCycle.GetBillingCycle(current.StartDate.AddDays(-1));
                return (cycle.StartDate, cycle.EndDate);
            case "last_week":
                ValidateFields(period, "kind");
                return (today.AddDays(-7), today.AddDays(-1));
            case "all_history":
                ValidateFields(period, "kind");
                return (null, null);
            case "calendar_month":
                ValidateFields(period, "kind", "month", "year");
                int month = RequiredInteger(period, "month", 1, 12);
                int year = period.TryGetProperty("year", out _) ? RequiredInteger(period, "year", 1, 9998) : today.Year;
                DateOnly first = new(year, month, 1);
                return (first, first.AddMonths(1).AddDays(-1));
            case "date_range":
                ValidateFields(period, "kind", "start", "end");
                DateOnly start = RequiredDate(period, "start");
                DateOnly end = RequiredDate(period, "end");
                if (end < start || end == DateOnly.MaxValue) throw FinancialToolValidation.Create(FinancialToolError.InvalidDateRange, "end");
                return (start, end);
            default:
                throw FinancialToolValidation.Create(FinancialToolError.UnsupportedPeriod, "kind");
        }
    }

    internal static void ValidateFields(JsonElement value, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw FinancialToolValidation.Create(FinancialToolError.InvalidObject);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw FinancialToolValidation.Create(FinancialToolError.InvalidField, property.Name);
            if (!seen.Add(property.Name)) throw FinancialToolValidation.Create(FinancialToolError.DuplicateField, property.Name);
        }
    }

    internal static string RequiredString(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out JsonElement field) || field.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(field.GetString())) throw FinancialToolValidation.Create(FinancialToolError.InvalidString, name);
        return field.GetString()!;
    }

    internal static int RequiredInteger(JsonElement value, string name, int minimum, int maximum)
    {
        if (!value.TryGetProperty(name, out JsonElement field) || field.ValueKind != JsonValueKind.Number
            || !field.TryGetInt32(out int result) || result < minimum || result > maximum)
            throw FinancialToolValidation.Create(FinancialToolError.InvalidInteger, name);
        return result;
    }

    internal static DateOnly RequiredDate(JsonElement value, string name)
    {
        if (!DateOnly.TryParseExact(RequiredString(value, name), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateOnly date)) throw FinancialToolValidation.Create(FinancialToolError.InvalidDate, name);
        return date;
    }

    internal static double? OptionalAmount(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out JsonElement field)) return null;
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetDouble(out double result) || !double.IsFinite(result) || result < 0)
            throw FinancialToolValidation.Create(FinancialToolError.InvalidAmount, name);
        return result;
    }
}
