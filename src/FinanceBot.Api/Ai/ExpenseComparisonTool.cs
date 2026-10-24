using System.Globalization;
using System.Text.Json;
using FinanceBot.Api.Commands;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using static FinanceBot.Api.Ai.FinancialToolArguments;

namespace FinanceBot.Api.Ai;

public static class ExpenseComparisonTool
{
    public const string Name = "expense_comparison";
    public static JsonElement Declaration { get; } = CreateDeclaration();

    private static JsonElement CreateDeclaration()
    {
        var properties = FilterProperties();
        object period = properties["period"];
        properties.Remove("period");
        properties["current_period"] = period;
        properties["previous_period"] = period;
        properties["comparison_mode"] = new { type = "STRING", @enum = new[] { "matched_cycle_days", "full_periods" },
            description = "Padrão: ciclo em andamento contra ciclo encerrado pelo mesmo dia decorrido e horário local. full_periods somente para pedido explícito de períodos integrais. Datas explícitas e dois ciclos encerrados mantêm os intervalos pedidos." };
        properties["normalized_metric"] = new { type = "STRING", @enum = new[] { "daily", "per_expense", "active_day" } };
        properties["expense_ids"] = new { type = "ARRAY", items = new { type = "INTEGER", minimum = 1 }, minItems = 1, maxItems = 50,
            description = "IDs encontrados via expense_search para contribuições individuais calculadas. Máximo 50 distintos; cobertura somente selected_ids, não explicação completa." };
        return JsonSerializer.SerializeToElement(new
        {
            name = Name,
            description = "Compara totais e contribuições de TODAS as categorias, preservando aumentos e reduções. Somente leitura. " +
                "Sem períodos: ciclo atual contra anterior até o mesmo dia decorrido do ciclo e horário de São Paulo. Dia 15 é o primeiro dia. " +
                "O padrão também alinha current_cycle/previous_cycle ou billing_cycle 0/-1 informados. Se o ciclo encerrado for menor, limita ambos aos dias em comum e informa o corte. " +
                "Para comparação explícita informe ambos current_period e previous_period. Mesmos filtros nos dois. " +
                "Para o ciclo passado versus o anterior a ele: current_period billing_cycle offset -1 e previous_period billing_cycle offset -2. current_period é o primeiro período comparado, não necessariamente o ciclo em andamento. " +
                "Retorna totais, contagens, cobertura, duração efetiva em horas e dias de calendário, diferença atual menos anterior, variação percentual sobre anterior positivo. " +
                "Não normaliza totais; normalized_metric só quando solicitada: média diária, por despesa ou por dia com registros, com denominadores explícitos. " +
                "Contribuições assinadas são diferenças por categoria e pontos percentuais sobre o total anterior positivo. Não provam motivos pessoais. " +
                "Aprofunde com expense_search; números financeiros adicionais exigem ferramentas agregadas, nunca somas de páginas pelo modelo.",
            parameters = new { type = "OBJECT", properties }
        });
    }

    internal static Dictionary<string, object> FilterProperties() => FinancialTools.Declaration.GetProperty("parameters").GetProperty("properties")
        .EnumerateObject().Where(property => property.Name is not ("group_by" or "average"))
        .ToDictionary(property => property.Name, property => (object)property.Value.Clone(), StringComparer.Ordinal);

    internal static async Task<JsonElement> ExecuteAsync(IExpenseSummaryRepository repository, IExpenseRepository? expenseRepository, JsonElement args,
        DateTimeOffset reference, CancellationToken cancellationToken)
    {
        ValidateFields(args, "current_period", "previous_period", "comparison_mode", "category", "description", "minimum_amount", "maximum_amount", "normalized_metric", "expense_ids");
        int[] ids = ParseIds(args);
        if (ids.Length > 0 && expenseRepository is null) throw new InvalidOperationException("Expense repository missing.");
        bool explicitCurrent = args.TryGetProperty("current_period", out JsonElement currentPeriod);
        bool explicitPrevious = args.TryGetProperty("previous_period", out JsonElement previousPeriod);
        if (explicitCurrent != explicitPrevious) throw FinancialToolValidation.Create(FinancialToolError.MissingComparisonPeriod,
            explicitCurrent ? "previous_period" : "current_period");
        string? metric = args.TryGetProperty("normalized_metric", out _) ? RequiredString(args, "normalized_metric") : null;
        if (metric is not (null or "daily" or "per_expense" or "active_day")) throw new InvalidDataException("Invalid normalized metric.");
        string? comparisonMode = args.TryGetProperty("comparison_mode", out _) ? RequiredString(args, "comparison_mode") : null;
        if (comparisonMode is not (null or "matched_cycle_days" or "full_periods"))
            throw FinancialToolValidation.Create(FinancialToolError.InvalidComparisonMode, "comparison_mode");
        currentPeriod = explicitCurrent ? currentPeriod : JsonSerializer.SerializeToElement(new { kind = "current_cycle" });
        previousPeriod = explicitPrevious ? previousPeriod : JsonSerializer.SerializeToElement(new { kind = "previous_cycle" });
        FinancialToolFilter current = ComparisonFilter(args, currentPeriod, reference);
        FinancialToolFilter previous = ComparisonFilter(args, previousPeriod, reference);
        CycleComparisonAlignment? alignment = comparisonMode == "full_periods" ? null
            : CycleComparisonAlignment.TryCreate(current, currentPeriod, previous, previousPeriod, reference);
        if (comparisonMode == "matched_cycle_days" && alignment is null)
            throw FinancialToolValidation.Create(FinancialToolError.InvalidComparisonMode, "comparison_mode");
        if (alignment is not null)
        {
            current = alignment.Current;
            previous = alignment.Previous;
        }
        ExpenseSummary now = await repository.SummarizeAsync(current.Filter, cancellationToken).WaitAsync(cancellationToken);
        ExpenseSummary before = await repository.SummarizeAsync(previous.Filter, cancellationToken).WaitAsync(cancellationToken);
        IReadOnlyList<ExpenseSummaryGroup> nowGroups = await repository.GroupAsync(current.Filter, ExpenseGrouping.Category, cancellationToken).WaitAsync(cancellationToken);
        IReadOnlyList<ExpenseSummaryGroup> beforeGroups = await repository.GroupAsync(previous.Filter, ExpenseGrouping.Category, cancellationToken).WaitAsync(cancellationToken);
        var contributions = nowGroups.Select(row => row.Category).Union(beforeGroups.Select(row => row.Category)).OrderBy(category => category)
            .Select(category =>
            {
                ExpenseSummaryGroup? n = nowGroups.SingleOrDefault(row => row.Category == category);
                ExpenseSummaryGroup? b = beforeGroups.SingleOrDefault(row => row.Category == category);
                var nSummary = new ExpenseSummary(n?.Count ?? 0, n?.Total ?? 0, n?.InvalidCount ?? 0);
                var bSummary = new ExpenseSummary(b?.Count ?? 0, b?.Total ?? 0, b?.InvalidCount ?? 0);
                double? difference = Reliable(nSummary) && Reliable(bSummary) ? Finite(nSummary.Total - bSummary.Total) : null;
                double? points = Reliable(now) && Reliable(before) && before.Count > 0 && before.Total > 0 && difference is { } delta
                    ? Finite(delta / before.Total * 100) : null;
                return new
                {
                    category = category is { } value && Enum.IsDefined(value) ? CategoryCatalog.GetDisplayName(value) : null,
                    current = Amount(nSummary), previous = Amount(bSummary), change = Change(nSummary, bSummary),
                    contribution_status = !Reliable(now) || !Reliable(before) || !Reliable(nSummary) || !Reliable(bSummary) ? "unreliable_legacy_data"
                        : before.Count == 0 ? "previous_no_records" : before.Total <= 0 ? "no_positive_previous_total"
                        : now.Count == 0 ? "current_no_records"
                        : points is null ? "non_finite_result" : "ok",
                    contribution_percentage_points = Rounded(points),
                    contribution_formatted = Points(points),
                    contribution_definition = "Diferença bruta da categoria / total bruto anterior de todo o filtro × 100; pontos percentuais da variação total, preservando o sinal."
                };
            }).ToArray();
        PeriodCoverage nowCoverage = Coverage(current, now);
        PeriodCoverage beforeCoverage = Coverage(previous, before);
        bool differentDurations = nowCoverage.elapsed_hours != beforeCoverage.elapsed_hours || nowCoverage.observed_calendar_days != beforeCoverage.observed_calendar_days;
        var selectedExpenses = new List<object>();
        foreach (int id in ids)
        {
            Expense? expense = await expenseRepository!.FindByIdAsync(id, cancellationToken).WaitAsync(cancellationToken);
            bool valid = expense is not null && double.IsFinite(expense.Amount) && expense.Amount > 0
                && Enum.IsDefined(expense.Category) && !string.IsNullOrWhiteSpace(expense.Description);
            bool matchesCurrent = expense is not null && Matches(expense, current.Filter);
            bool matchesPrevious = expense is not null && Matches(expense, previous.Filter);
            double? currentAmount = valid ? matchesCurrent ? expense!.Amount : 0 : null;
            double? previousAmount = valid ? matchesPrevious ? expense!.Amount : 0 : null;
            double? delta = currentAmount is { } n && previousAmount is { } b ? Finite(n - b) : null;
            double? points = delta is { } d && Reliable(now) && Reliable(before) && before.Count > 0 && before.Total > 0
                ? Finite(d / before.Total * 100) : null;
            selectedExpenses.Add(new
            {
                id, status = expense is null ? "not_found" : !valid ? "unreliable_legacy_data" : !matchesCurrent && !matchesPrevious ? "outside_filters_and_periods" : "ok",
                matches_current = matchesCurrent, matches_previous = matchesPrevious,
                current_amount = Rounded(currentAmount), current_amount_brl = Money(currentAmount),
                previous_amount = Rounded(previousAmount), previous_amount_brl = Money(previousAmount),
                difference = Rounded(delta), difference_brl = Money(delta),
                contribution_percentage_points = Rounded(points), contribution_formatted = Points(points),
                contribution_status = delta is null ? "unavailable" : !Reliable(now) || !Reliable(before) ? "unreliable_legacy_data"
                    : before.Count == 0 ? "previous_no_records" : before.Total <= 0 ? "no_positive_previous_total"
                    : points is null ? "non_finite_result" : now.Count == 0 ? "current_no_records" : "ok"
            });
        }
        return JsonSerializer.SerializeToElement(new
        {
            mode = alignment is not null ? "matched_cycle_days" : comparisonMode == "full_periods" ? "full_periods" : "explicit_periods",
            alignment = alignment is null ? null : new
            {
                message_cycle_day = alignment.MessageCycleDay,
                compared_cycle_day = alignment.ComparedCycleDay,
                limited_by_shorter_cycle = alignment.LimitedByShorterCycle,
                local_time_adjusted = alignment.LocalTimeAdjusted,
                definition = "Mesmo dia decorrido a partir do dia 15 (primeiro dia) e horário local nos dois ciclos. Se o ciclo encerrado for menor, ambos são limitados aos dias em comum. Horário inexistente usa o primeiro instante válido seguinte; horário repetido usa a primeira ocorrência."
            },
            current = new { amount = Amount(now), period = nowCoverage },
            previous = new { amount = Amount(before), period = beforeCoverage },
            change = Change(now, before), contributions,
            selected_expenses = selectedExpenses, selected_expenses_coverage = "selected_ids_only_not_complete_explanation",
            selected_expenses_definition = "Cada ID contribui seu valor quando pertence ao filtro e período, zero quando não pertence. Diferença = contribuição atual menos anterior; ID em ambos tem diferença zero. Pontos percentuais usam o total anterior bruto positivo de todo o filtro. Não some nem derive números pelo modelo.",
            different_durations = differentDurations,
            duration_warning = !differentDurations ? null : alignment is null
                ? "Intervalos explícitos ou integrais preservados; totais não foram normalizados. Dias de calendário não são dias completos decorridos."
                : "Totais do mesmo dia decorrido e horário local, com último dia parcial. Informe os cortes e eventual limite por ciclo menor; mudanças históricas de fuso podem causar durações UTC diferentes.",
            normalized = metric is null ? null : Normalized(metric, current, now, previous, before),
            filters = new { category = current.Filter.Category?.ToString(), description = current.Filter.Description,
                minimum_amount = current.Filter.MinimumAmount, maximum_amount = current.Filter.MaximumAmount },
            amount_range_semantics = AmountRangeSemantics,
            coverage = "all_matching_records_in_each_period_no_snapshot_between_queries",
            overlapping_periods = (current.Filter.StartUtc ?? now.FirstDateUtc) is { } currentStart
                && (previous.Filter.StartUtc ?? before.FirstDateUtc) is { } previousStart
                && (currentStart < previous.Filter.EndUtc || currentStart == previous.Filter.EndUtc && previous.Filter.IncludeEnd)
                && (previousStart < current.Filter.EndUtc || previousStart == current.Filter.EndUtc && current.Filter.IncludeEnd),
            interpretation = "Contribuições explicam a diferença observável nos registros; não estabelecem causalidade pessoal. Períodos podem sobrepor despesas. Atual vazio com base anterior positiva admite -100% apenas dos registros, sem afirmar ausência de gastos reais. Sem snapshot, alterações concorrentes podem afetar leituras.",
            rounding = "Cálculos sobre somas brutas; somente resultados arredondados a 2 casas, empate para o par."
        });
    }

    private static int[] ParseIds(JsonElement args)
    {
        if (!args.TryGetProperty("expense_ids", out JsonElement ids)) return [];
        if (ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() is < 1 or > 50) throw new InvalidDataException("Invalid expense IDs.");
        var values = new HashSet<int>();
        foreach (JsonElement id in ids.EnumerateArray())
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt32(out int value) || value <= 0 || !values.Add(value))
                throw new InvalidDataException("Invalid expense ID.");
        return values.ToArray();
    }

    private static bool Matches(Expense expense, ExpenseSummaryFilter filter) =>
        (filter.StartUtc is null || expense.DateUtc >= filter.StartUtc) && (filter.IncludeEnd ? expense.DateUtc <= filter.EndUtc : expense.DateUtc < filter.EndUtc)
        && (filter.Category is null || expense.Category == filter.Category)
        && (filter.Description is null || expense.Description.Contains(filter.Description, StringComparison.Ordinal))
        && (filter.MinimumAmount is null && filter.MaximumAmount is null || double.IsFinite(expense.Amount))
        && (filter.MinimumAmount is null || expense.Amount >= filter.MinimumAmount) && (filter.MaximumAmount is null || expense.Amount <= filter.MaximumAmount);

    private static FinancialToolFilter ComparisonFilter(JsonElement args, JsonElement period, DateTimeOffset reference)
    {
        var fields = args.EnumerateObject().Where(property => property.Name is "category" or "description" or "minimum_amount" or "maximum_amount")
            .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
        fields["period"] = period;
        return ParseFilter(JsonSerializer.SerializeToElement(fields), reference);
    }

    internal static bool Reliable(ExpenseSummary summary) => summary.InvalidCount == 0 && double.IsFinite(summary.Total);
    internal static double? Finite(double value) => double.IsFinite(value) ? value : null;
    internal static double? Rounded(double? value) => value is { } amount ? Math.Round(amount, 2, MidpointRounding.ToEven) : null;
    internal static string? Money(double? value) => Rounded(value) is { } amount ? "R$ " + BrazilianCurrencyFormatter.FormatAmount(amount) : null;
    internal static string? Percent(double? value) => Rounded(value) is { } amount ? amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR")) + "%" : null;
    private static string? Points(double? value) => Rounded(value) is { } amount ? amount.ToString("F2", CultureInfo.GetCultureInfo("pt-BR")) + " p.p." : null;

    private static object Amount(ExpenseSummary summary) => new
    {
        status = !Reliable(summary) ? "unreliable_legacy_data" : summary.Count == 0 ? "no_records" : "ok",
        count = summary.Count, invalid_count = summary.InvalidCount,
        total = Reliable(summary) ? Rounded(summary.Total) : null, total_brl = Reliable(summary) ? Money(summary.Total) : null
    };

    private static object Change(ExpenseSummary current, ExpenseSummary previous)
    {
        bool reliable = Reliable(current) && Reliable(previous);
        double? difference = reliable ? Finite(current.Total - previous.Total) : null;
        string status = !reliable ? "unreliable_legacy_data" : current.Count == 0 && previous.Count == 0 ? "both_periods_no_records"
            : previous.Count == 0 ? "previous_no_records" : current.Count == 0 ? "current_no_records"
            : previous.Total <= 0 ? "no_positive_previous_total" : difference is null ? "non_finite_result" : "ok";
        double? percent = reliable && previous.Count > 0 && previous.Total > 0 && difference is { } delta ? Finite(delta / previous.Total * 100) : null;
        if (status == "ok" && percent is null) status = "non_finite_result";
        return new
        {
            status, difference = Rounded(difference), difference_brl = Money(difference), percent = Rounded(percent), percent_formatted = Percent(percent),
            definition = "Atual menos anterior; variação = diferença bruta / base anterior positiva × 100. Não é o atual como porcentagem do anterior."
        };
    }

    internal sealed record PeriodCoverage(string? requested_start_local, string? requested_end_local_inclusive,
        DateTime? observed_start_utc, DateTime observed_end_utc, DateTimeOffset? observed_start_local, DateTimeOffset observed_end_local,
        bool observed_end_inclusive, long observed_calendar_days, double? elapsed_hours, bool today_partial, bool last_day_partial, bool observed_empty, string time_zone);

    internal static PeriodCoverage Coverage(FinancialToolFilter parsed, ExpenseSummary summary)
    {
        DateTime? start = parsed.Filter.StartUtc ?? summary.FirstDateUtc;
        DateOnly? startDate = parsed.Start ?? (summary.FirstDateUtc is { } first ? DateTimeConverter.GetBusinessDate(first) : null);
        DateOnly endDate = DateTimeConverter.GetBusinessDate(parsed.Filter.IncludeEnd ? parsed.Filter.EndUtc : parsed.Filter.EndUtc.AddTicks(-1));
        long days = startDate is { } date ? Math.Max(0, endDate.DayNumber - date.DayNumber + 1) : 0;
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        return new PeriodCoverage(parsed.Start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), parsed.End?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            start, parsed.Filter.EndUtc, start is { } value ? TimeZoneInfo.ConvertTime(new DateTimeOffset(value), zone) : null,
            TimeZoneInfo.ConvertTime(new DateTimeOffset(parsed.Filter.EndUtc), zone), parsed.Filter.IncludeEnd, days,
            start is { } firstUtc ? Math.Max(0, (parsed.Filter.EndUtc - firstUtc).TotalHours) : null,
            parsed.Filter.IncludeEnd && endDate == parsed.Today && days > 0, parsed.Filter.IncludeEnd && days > 0,
            start > parsed.Filter.EndUtc, "America/Sao_Paulo");
    }

    private static object Normalized(string metric, FinancialToolFilter current, ExpenseSummary now, FinancialToolFilter previous, ExpenseSummary before)
    {
        long n = Denominator(metric, current, now), b = Denominator(metric, previous, before);
        double? currentValue = Reliable(now) && n > 0 ? Finite(now.Total / n) : null;
        double? previousValue = Reliable(before) && b > 0 ? Finite(before.Total / b) : null;
        return new
        {
            kind = metric,
            definition = metric switch { "daily" => "Soma bruta / dias de calendário da cobertura observada, incluindo dias sem registros e o último dia inteiro no denominador mesmo quando parcial, sem dias futuros.",
                "per_expense" => "Soma bruta / quantidade de despesas filtradas.", _ => "Soma bruta / quantidade de datas locais distintas com registros filtrados." },
            current = new { denominator = n, value = Rounded(currentValue), value_brl = Money(currentValue) },
            previous = new { denominator = b, value = Rounded(previousValue), value_brl = Money(previousValue) },
            change = currentValue is { } nv && previousValue is { } bv
                ? Change(now with { Total = nv }, before with { Total = bv }) : null,
            status = !Reliable(now) || !Reliable(before) ? "unreliable_legacy_data" : n == 0 || b == 0 ? "no_base"
                : currentValue is null || previousValue is null ? "non_finite_result" : now.Count == 0 || before.Count == 0 ? "no_records_in_period" : "ok"
        };
    }

    private static long Denominator(string metric, FinancialToolFilter filter, ExpenseSummary summary) => metric switch
    {
        "daily" => Coverage(filter, summary).observed_calendar_days,
        "per_expense" => summary.Count,
        _ => summary.ActiveDays
    };
}
