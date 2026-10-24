using System.Globalization;
using System.Text.Json;
using FinanceBot.Api.Commands;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Domain.Billing;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;

namespace FinanceBot.Api.Ai;

public sealed class FinancialTools(IExpenseSummaryRepository repository)
{
    public const string Name = "expense_totals";

    public static JsonElement Declaration { get; } = JsonSerializer.SerializeToElement(new
    {
        name = Name,
        description = "Soma e conta TODAS as despesas filtradas no banco, sem paginação. Somente leitura. " +
            "Este mês = current_cycle; mês passado = previous_cycle; última semana = last_week (7 dias completos anteriores). " +
            "Mês explicitamente do calendário = calendar_month; ano omitido usa o ano local da mensagem. " +
            "date_range usa start/end inclusivos YYYY-MM-DD. all_history consulta todo o histórico até a referência. " +
            "Filtros opcionais: categoria existente, descrição contendo texto literal (sensível a maiúsculas), valores inclusivos. " +
            "Retorna cobertura, soma arredondada para centavos e contagem; dados inválidos são sinalizados sem total confiável.",
        parameters = new
        {
            type = "OBJECT",
            properties = new Dictionary<string, object>
            {
                ["period"] = new
                {
                    type = "OBJECT",
                    properties = new Dictionary<string, object>
                    {
                        ["kind"] = new { type = "STRING", @enum = new[] { "current_cycle", "previous_cycle", "calendar_month", "date_range", "last_week", "all_history" } },
                        ["month"] = new { type = "INTEGER", minimum = 1, maximum = 12 },
                        ["year"] = new { type = "INTEGER", minimum = 1, maximum = 9998 },
                        ["start"] = new { type = "STRING", description = "YYYY-MM-DD, inclusivo" },
                        ["end"] = new { type = "STRING", description = "YYYY-MM-DD, inclusivo" }
                    },
                    required = new[] { "kind" }
                },
                ["category"] = new { type = "STRING", @enum = CategoryCatalog.GetAll().Select(CategoryCatalog.GetDisplayName).ToArray() },
                ["description"] = new { type = "STRING" },
                ["minimum_amount"] = new { type = "NUMBER", minimum = 0 },
                ["maximum_amount"] = new { type = "NUMBER", minimum = 0 }
            },
            required = new[] { "period" }
        }
    });

    public async Task<JsonElement> ExecuteAsync(GeminiFunctionCall call, DateTimeOffset reference, CancellationToken cancellationToken)
    {
        if (call.Name != Name) throw new InvalidDataException("Unsupported financial tool.");
        JsonElement args = call.Arguments;
        ValidateFields(args, "period", "category", "description", "minimum_amount", "maximum_amount");
        if (!args.TryGetProperty("period", out JsonElement period)) throw new InvalidDataException("Missing period.");
        ValidateFields(period, "kind", "month", "year", "start", "end");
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
            if (category is null) throw new InvalidDataException("Invalid category.");
        }
        string? description = args.TryGetProperty("description", out _) ? RequiredString(args, "description") : null;
        double? minimum = OptionalAmount(args, "minimum_amount");
        double? maximum = OptionalAmount(args, "maximum_amount");
        if (minimum > maximum) throw new InvalidDataException("Invalid amount range.");

        var filter = new ExpenseSummaryFilter(startUtc, effectiveEnd, ongoing, category, description, minimum, maximum);
        ExpenseSummary summary = await repository.SummarizeAsync(filter, cancellationToken).WaitAsync(cancellationToken);
        bool reliable = summary.InvalidCount == 0 && double.IsFinite(summary.Total);
        double? rounded = reliable ? Math.Round(summary.Total, 2, MidpointRounding.ToEven) : null;
        return JsonSerializer.SerializeToElement(new
        {
            status = reliable ? summary.Count == 0 ? "no_records" : "ok" : "unreliable_legacy_data",
            count = summary.Count,
            total = rounded,
            total_brl = rounded is { } amount ? "R$ " + BrazilianCurrencyFormatter.FormatAmount(amount) : null,
            invalid_count = summary.InvalidCount,
            requested_start_local = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            requested_end_local_inclusive = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            observed_start_utc = startUtc,
            observed_end_utc = effectiveEnd,
            observed_end_local = TimeZoneInfo.ConvertTime(new DateTimeOffset(effectiveEnd),
                TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")),
            observed_end_inclusive = ongoing,
            ongoing,
            observed_empty = startUtc > effectiveEnd,
            time_zone = "America/Sao_Paulo",
            coverage = "all_matching_records",
            rounding = "centavos, empate para o par",
            category = category is { } selected ? CategoryCatalog.GetDisplayName(selected) : null,
            description,
            minimum_amount = minimum,
            maximum_amount = maximum
        });
    }

    private static (DateOnly? Start, DateOnly? End) ResolveDates(JsonElement period, string kind, DateOnly today)
    {
        switch (kind)
        {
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
                if (end < start || end == DateOnly.MaxValue) throw new InvalidDataException("Invalid date range.");
                return (start, end);
            default:
                throw new InvalidDataException("Invalid period.");
        }
    }

    private static void ValidateFields(JsonElement value, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                throw new InvalidDataException("Invalid field.");
    }

    private static string RequiredString(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out JsonElement field) || field.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(field.GetString())) throw new InvalidDataException("Invalid string.");
        return field.GetString()!;
    }

    private static int RequiredInteger(JsonElement value, string name, int minimum, int maximum)
    {
        if (!value.TryGetProperty(name, out JsonElement field) || field.ValueKind != JsonValueKind.Number
            || !field.TryGetInt32(out int result) || result < minimum || result > maximum)
            throw new InvalidDataException("Invalid integer.");
        return result;
    }

    private static DateOnly RequiredDate(JsonElement value, string name)
    {
        if (!DateOnly.TryParseExact(RequiredString(value, name), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out DateOnly date)) throw new InvalidDataException("Invalid date.");
        return date;
    }

    private static double? OptionalAmount(JsonElement value, string name)
    {
        if (!value.TryGetProperty(name, out JsonElement field)) return null;
        if (field.ValueKind != JsonValueKind.Number || !field.TryGetDouble(out double result) || !double.IsFinite(result) || result < 0)
            throw new InvalidDataException("Invalid amount.");
        return result;
    }
}
