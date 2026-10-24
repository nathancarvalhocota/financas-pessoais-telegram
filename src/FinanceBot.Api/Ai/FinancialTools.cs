using System.Globalization;
using System.Text.Json;
using FinanceBot.Api.Commands;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;
using static FinanceBot.Api.Ai.FinancialToolArguments;

namespace FinanceBot.Api.Ai;

public sealed class FinancialTools(IExpenseSummaryRepository repository, IExpenseSearchRepository? searchRepository = null,
    ICategoryLimitRepository? limitRepository = null, IExpenseRepository? expenseRepository = null)
{
    public const string Name = "expense_totals";

    public static JsonElement Declaration { get; } = JsonSerializer.SerializeToElement(new
    {
        name = Name,
        description = "Soma e conta TODAS as despesas filtradas no banco, sem paginação. Somente leitura. " +
            "Este mês = current_cycle; mês passado = previous_cycle; última semana = last_week (7 dias completos anteriores). " +
            "Para qualquer ciclo relativo use billing_cycle com offset inteiro: 0 atual, -1 passado, -2 anterior ao passado. A aplicação resolve as datas. " +
            "Mês explicitamente do calendário = calendar_month; ano omitido usa o ano local da mensagem. " +
            "date_range usa start/end inclusivos YYYY-MM-DD. all_history consulta todo o histórico até a referência. " +
            "Filtros opcionais: categoria existente, descrição contendo texto literal (sensível a maiúsculas), valores inclusivos. " +
            "group_by opcional: category (participações por categoria existente), day, week (segunda a domingo) ou month (calendário). " +
            "Séries cronológicas omitem buckets sem registros, explicitamente zero registros, sem inferir gastos reais. " +
            "average opcional: daily (todos os dias observados inclusive sem registros; hoje conta inteiro mas é parcial), " +
            "per_expense ou active_day. Média é SEMPRE do conjunto inteiro filtrado, mesmo junto de group_by; não por bucket. " +
            "all_history daily começa na primeira despesa filtrada real; sem registros não há base temporal. " +
            "Retorna cobertura, soma, contagem, percentuais e médias calculados e formatados pela aplicação; dados inválidos são sinalizados.",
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
                        ["kind"] = new { type = "STRING", @enum = new[] { "current_cycle", "previous_cycle", "billing_cycle", "calendar_month", "date_range", "last_week", "all_history" } },
                        ["offset"] = new { type = "INTEGER", description = "Obrigatório e exclusivo de billing_cycle: 0 atual, -1 passado, -2 anterior ao passado; relativo ao ciclo da mensagem. Não usar junto de current_cycle ou previous_cycle." },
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
                ["maximum_amount"] = new { type = "NUMBER", minimum = 0 },
                ["group_by"] = new { type = "STRING", @enum = new[] { "category", "day", "week", "month" } },
                ["average"] = new { type = "STRING", @enum = new[] { "daily", "per_expense", "active_day" } }
            },
            required = new[] { "period" }
        }
    });

    public async Task<JsonElement> ExecuteAsync(GeminiFunctionCall call, DateTimeOffset reference, CancellationToken cancellationToken)
    {
        if (call.Name == ExpenseSearchTool.Name)
            return await ExpenseSearchTool.ExecuteAsync(searchRepository ?? throw new InvalidOperationException("Search repository missing."), call.Arguments, reference, cancellationToken);
        if (call.Name == ExpenseComparisonTool.Name)
            return await ExpenseComparisonTool.ExecuteAsync(repository, expenseRepository, call.Arguments, reference, cancellationToken);
        if (call.Name == SavingsScenarioTool.Name)
            return await SavingsScenarioTool.ExecuteAsync(repository, call.Arguments, reference, cancellationToken);
        if (call.Name == CategoryLimitsTool.Name)
            return await CategoryLimitsTool.ExecuteAsync(limitRepository ?? throw new InvalidOperationException("Limit repository missing."), call.Arguments, cancellationToken);
        if (call.Name != Name) throw FinancialToolValidation.Create(FinancialToolError.UnsupportedTool);
        JsonElement args = call.Arguments;
        ValidateFields(args, "period", "category", "description", "minimum_amount", "maximum_amount", "group_by", "average");
        FinancialToolFilter parsed = FinancialToolArguments.ParseFilter(args, reference);
        ExpenseSummaryFilter filter = parsed.Filter;
        DateOnly? start = parsed.Start;
        DateOnly? end = parsed.End;
        DateOnly today = parsed.Today;
        DateTime? startUtc = filter.StartUtc;
        DateTime effectiveEnd = filter.EndUtc;
        bool ongoing = filter.IncludeEnd;
        Category? category = filter.Category;
        string? description = filter.Description;
        double? minimum = filter.MinimumAmount;
        double? maximum = filter.MaximumAmount;
        ExpenseGrouping? grouping = args.TryGetProperty("group_by", out _) ? RequiredString(args, "group_by") switch
        {
            "category" => ExpenseGrouping.Category,
            "day" => ExpenseGrouping.Day,
            "week" => ExpenseGrouping.Week,
            "month" => ExpenseGrouping.Month,
            _ => throw new InvalidDataException("Invalid grouping.")
        } : null;
        string? average = args.TryGetProperty("average", out _) ? RequiredString(args, "average") : null;
        if (average is not (null or "daily" or "per_expense" or "active_day")) throw new InvalidDataException("Invalid average.");

        ExpenseSummary summary = await repository.SummarizeAsync(filter, cancellationToken).WaitAsync(cancellationToken);
        bool reliable = summary.InvalidCount == 0 && double.IsFinite(summary.Total);
        double? rounded = reliable ? Math.Round(summary.Total, 2, MidpointRounding.ToEven) : null;
        DateTime? observedStart = startUtc ?? summary.FirstDateUtc;
        DateOnly? observedStartDate = start ?? (summary.FirstDateUtc is { } firstDate ? DateTimeConverter.GetBusinessDate(firstDate) : null);
        DateOnly observedEndDate = ongoing ? today : end!.Value;
        object? averageResult = average is not null
            ? CreateAverage(average, summary, reliable, observedStartDate, observedEndDate, ongoing) : null;
        object[]? groups = null;
        if (grouping is { } selectedGrouping)
        {
            IReadOnlyList<ExpenseSummaryGroup> rows = await repository.GroupAsync(filter, selectedGrouping, cancellationToken).WaitAsync(cancellationToken);
            IEnumerable<ExpenseSummaryGroup> ordered = selectedGrouping == ExpenseGrouping.Category
                ? rows.OrderByDescending(row => double.IsFinite(row.Total) ? row.Total : double.NegativeInfinity).ThenBy(row => row.Category)
                : rows.OrderBy(row => row.LocalStart);
            groups = ordered.Select(row => CreateGroup(row, selectedGrouping, summary, reliable, observedStart, effectiveEnd, ongoing)).ToArray();
        }
        return JsonSerializer.SerializeToElement(new
        {
            status = reliable ? summary.Count == 0 ? "no_records" : "ok" : "unreliable_legacy_data",
            count = summary.Count,
            total = rounded,
            total_brl = rounded is { } amount ? "R$ " + BrazilianCurrencyFormatter.FormatAmount(amount) : null,
            invalid_count = summary.InvalidCount,
            requested_start_local = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            requested_end_local_inclusive = end?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            observed_start_utc = observedStart,
            observed_start_local = observedStartDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            observed_end_utc = effectiveEnd,
            observed_end_local = TimeZoneInfo.ConvertTime(new DateTimeOffset(effectiveEnd),
                TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")),
            observed_end_inclusive = ongoing,
            ongoing,
            observed_empty = startUtc > effectiveEnd,
            time_zone = "America/Sao_Paulo",
            coverage = "all_matching_records",
            rounding = "centavos, empate para o par",
            calculation_basis = "Médias e participações usam a soma bruta antes do arredondamento; apenas o resultado é arredondado.",
            average = averageResult,
            group_by = grouping?.ToString().ToLowerInvariant(),
            groups,
            empty_bucket_semantics = grouping is not null && grouping != ExpenseGrouping.Category
                ? "Buckets sem registros são omitidos e têm zero registros; isso não afirma ausência de gastos reais. Nenhum bucket com registros é omitido." : null,
            category = category is { } selected ? CategoryCatalog.GetDisplayName(selected) : null,
            description,
            amount_range_semantics = FinancialToolArguments.AmountRangeSemantics,
            minimum_amount = minimum,
            maximum_amount = maximum
        });
    }

    private static object CreateAverage(string kind, ExpenseSummary summary, bool reliable, DateOnly? start, DateOnly end, bool ongoing)
    {
        long days = start is { } first ? Math.Max(0, end.DayNumber - first.DayNumber + 1) : 0;
        long denominator = kind switch { "daily" => days, "per_expense" => summary.Count, _ => summary.ActiveDays };
        double? value = reliable && denominator > 0 ? summary.Total / denominator : null;
        bool finite = value is { } amount && double.IsFinite(amount);
        double? rounded = finite ? Math.Round(value!.Value, 2, MidpointRounding.ToEven) : null;
        return new
        {
            kind,
            scope = "all_matching_records_overall_not_per_bucket",
            status = !reliable ? "unreliable_legacy_data" : denominator == 0 ? "no_base" : !finite ? "non_finite_result" : summary.Count == 0 ? "no_records" : "ok",
            total = reliable ? (double?)Math.Round(summary.Total, 2, MidpointRounding.ToEven) : null,
            total_brl = reliable ? Money(summary.Total) : null,
            denominator,
            definition = kind switch
            {
                "daily" => "Soma das despesas filtradas / dias de calendário no intervalo observado, inclusive dias sem registros e hoje como um dia; sem dias futuros.",
                "per_expense" => "Soma das despesas filtradas / quantidade de despesas filtradas.",
                _ => "Soma das despesas filtradas / quantidade de datas de São Paulo distintas com registros filtrados."
            },
            value = rounded,
            value_brl = rounded is { } result ? Money(result) : null,
            start_local = start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            end_local_inclusive = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            today_partial = ongoing && days > 0,
            includes_days_without_records = kind == "daily"
        };
    }

    private static object CreateGroup(ExpenseSummaryGroup row, ExpenseGrouping grouping, ExpenseSummary overall,
        bool overallReliable, DateTime? observedStart, DateTime effectiveEnd, bool ongoing)
    {
        bool reliable = row.InvalidCount == 0 && double.IsFinite(row.Total);
        double? share = overallReliable && reliable && overall.Total > 0 ? row.Total / overall.Total * 100 : null;
        if (share is { } percentage && !double.IsFinite(percentage)) share = null;
        double? roundedShare = share is { } raw ? Math.Round(raw, 2, MidpointRounding.ToEven) : null;
        DateOnly? bucketStart = row.LocalStart is { } local ? DateOnly.FromDateTime(local) : null;
        DateOnly? bucketEnd = bucketStart is { } first ? grouping switch
        {
            ExpenseGrouping.Day => first.AddDays(1),
            ExpenseGrouping.Week => first.AddDays(7),
            _ => first.AddMonths(1)
        } : null;
        DateTime? bucketStartUtc = bucketStart is { } startDate ? DateTimeConverter.GetUtcDate(startDate) : null;
        DateTime? bucketEndUtc = bucketEnd is { } endDate ? DateTimeConverter.GetUtcDate(endDate) : null;
        DateTime? coverageStart = bucketStartUtc is { } start && (observedStart is null || start > observedStart) ? start : observedStart;
        DateTime coverageEnd = bucketEndUtc is { } end && end < effectiveEnd ? end : effectiveEnd;
        return new
        {
            category = row.Category is { } category && Enum.IsDefined(category) ? CategoryCatalog.GetDisplayName(category) : null,
            status = reliable ? row.Count == 0 ? "no_records" : "ok" : "unreliable_legacy_data",
            count = row.Count,
            total = reliable ? (double?)Math.Round(row.Total, 2, MidpointRounding.ToEven) : null,
            total_brl = reliable ? Money(row.Total) : null,
            invalid_count = row.InvalidCount,
            participation_status = !overallReliable || !reliable ? "unreliable_legacy_data" : overall.Total <= 0 ? "no_positive_total" : roundedShare is null ? "non_finite_result" : "ok",
            participation_percent = roundedShare,
            participation_formatted = roundedShare is { } result ? result.ToString("F2", CultureInfo.GetCultureInfo("pt-BR")) + "%" : null,
            participation_definition = "Soma bruta do grupo / soma bruta de todo o conjunto filtrado × 100.",
            bucket_start_local = bucketStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            bucket_end_local_inclusive = bucketEnd?.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            observed_start_utc = coverageStart,
            observed_start_local = coverageStart is { } coverageFirst ? LocalInstant(coverageFirst) : (DateTimeOffset?)null,
            observed_end_utc = coverageEnd,
            observed_end_local = LocalInstant(coverageEnd),
            observed_end_inclusive = ongoing && coverageEnd == effectiveEnd,
            partial_bucket = bucketStartUtc is not null && (coverageStart > bucketStartUtc || coverageEnd < bucketEndUtc || ongoing && coverageEnd == effectiveEnd)
        };
    }

    private static string Money(double amount) => "R$ " + BrazilianCurrencyFormatter.FormatAmount(Math.Round(amount, 2, MidpointRounding.ToEven));

    private static DateTimeOffset LocalInstant(DateTime utc) => TimeZoneInfo.ConvertTime(new DateTimeOffset(utc),
        TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
}
