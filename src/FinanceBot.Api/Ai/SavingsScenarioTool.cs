using System.Globalization;
using System.Text.Json;
using FinanceBot.Domain.Expenses;
using static FinanceBot.Api.Ai.FinancialToolArguments;
using static FinanceBot.Api.Ai.ExpenseComparisonTool;

namespace FinanceBot.Api.Ai;

public static class SavingsScenarioTool
{
    public const string Name = "savings_scenario";
    public static JsonElement Declaration { get; } = CreateDeclaration();

    private static JsonElement CreateDeclaration()
    {
        var properties = FilterProperties();
        properties["operation"] = new { type = "STRING", @enum = new[] { "reduce_filtered_total" } };
        properties["reduction_percent"] = new { type = "NUMBER", minimum = 0, maximum = 100 };
        return JsonSerializer.SerializeToElement(new
        {
            name = Name,
            description = "Calcula HIPÓTESE de redução percentual de todo o conjunto filtrado, sem alterar registros nem limites. " +
                "Não é promessa, meta aprovada ou prova de que compras são dispensáveis. Informe filtro, período e percentual assumido. " +
                "Única operação: reduce_filtered_total. Retorna base, economia e total hipotético calculados pela aplicação. Não permite aritmética livre.",
            parameters = new { type = "OBJECT", properties, required = new[] { "period", "operation", "reduction_percent" } }
        });
    }

    internal static async Task<JsonElement> ExecuteAsync(IExpenseSummaryRepository repository, JsonElement args,
        DateTimeOffset reference, CancellationToken cancellationToken)
    {
        ValidateFields(args, "period", "category", "description", "minimum_amount", "maximum_amount", "operation", "reduction_percent");
        FinancialToolFilter parsed = ParseFilter(args, reference);
        if (RequiredString(args, "operation") != "reduce_filtered_total") throw FinancialToolValidation.Create(FinancialToolError.UnsupportedOperation, "operation");
        double percent = OptionalAmount(args, "reduction_percent") ?? throw new InvalidDataException("Missing reduction percent.");
        if (percent > 100) throw new InvalidDataException("Invalid reduction percent.");
        ExpenseSummary summary = await repository.SummarizeAsync(parsed.Filter, cancellationToken).WaitAsync(cancellationToken);
        bool valid = Reliable(summary) && summary.Count > 0 && summary.Total > 0;
        double? savings = valid ? Finite(summary.Total * (percent / 100)) : null;
        double? remaining = valid && savings is { } amount ? Finite(summary.Total - amount) : null;
        return JsonSerializer.SerializeToElement(new
        {
            status = !Reliable(summary) ? "unreliable_legacy_data" : summary.Count == 0 ? "no_records" : summary.Total <= 0 ? "no_positive_base"
                : savings is null || remaining is null ? "non_finite_result" : "ok",
            hypothetical = true,
            hypothesis = "Se o total deste mesmo conjunto filtrado fosse reduzido pelo percentual assumido, mantendo as demais condições. Não é previsão, promessa ou juízo de necessidade das compras.",
            operation = "reduce_filtered_total", reduction_percent = percent,
            reduction_percent_formatted = percent.ToString("G", CultureInfo.GetCultureInfo("pt-BR")) + "%",
            count = summary.Count, invalid_count = summary.InvalidCount,
            base_total = Reliable(summary) ? Rounded(summary.Total) : null, base_total_brl = Reliable(summary) ? Money(summary.Total) : null,
            savings = Rounded(savings), savings_brl = Money(savings), hypothetical_total = Rounded(remaining), hypothetical_total_brl = Money(remaining),
            definition = "Economia = soma bruta filtrada × percentual / 100; total hipotético = soma bruta menos economia bruta. Arredondamento somente dos resultados, a centavos, empate para o par.",
            period = Coverage(parsed, summary),
            filters = new { category = parsed.Filter.Category?.ToString(), description = parsed.Filter.Description,
                minimum_amount = parsed.Filter.MinimumAmount, maximum_amount = parsed.Filter.MaximumAmount },
            amount_range_semantics = AmountRangeSemantics, coverage = "all_matching_records",
            unknown = "Renda, gastos não registrados, prioridades e necessidade das compras não são conhecidos."
        });
    }
}
