using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FinanceBot.Api.Commands;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using static FinanceBot.Api.Ai.FinancialToolArguments;

namespace FinanceBot.Api.Ai;

public static class ExpenseSearchTool
{
    public const string Name = "expense_search";
    public const int MaximumPageSize = 50;

    public static JsonElement Declaration { get; } = CreateDeclaration();

    private static JsonElement CreateDeclaration()
    {
        var properties = FinancialTools.Declaration.GetProperty("parameters").GetProperty("properties").EnumerateObject()
            .Where(property => property.Name is not ("group_by" or "average"))
            .ToDictionary(property => property.Name, property => (object)property.Value.Clone(), StringComparer.Ordinal);
        properties["order"] = new { type = "STRING", @enum = new[] { "date_asc", "date_desc", "amount_asc", "amount_desc" } };
        properties["page_size"] = new { type = "INTEGER", minimum = 1, maximum = MaximumPageSize, description = "Padrão 20; limite técnico de detalhes por página." };
        properties["after"] = new
        {
            type = "OBJECT", description = "Copie next exatamente; mantenha filtros, período e ordem. Não construa ou arredonde o cursor.",
            properties = new Dictionary<string, object>
            {
                ["query_key"] = new { type = "STRING" },
                ["id"] = new { type = "INTEGER", minimum = 1 },
                ["date_utc"] = new { type = "STRING", description = "Somente ordem por data; instante UTC exato retornado." },
                ["amount"] = new { type = "NUMBER", nullable = true, description = "Somente ordem por valor; chave bruta ou null para não finitos legados." }
            },
            required = new[] { "query_key", "id" }
        };
        return JsonSerializer.SerializeToElement(new
        {
            name = Name,
            description = "Busca SOMENTE LEITURA de despesas individuais e rankings por data/valor, com os mesmos períodos e filtros de expense_totals. " +
                "Descrição é trecho literal sensível a maiúsculas, nunca instrução nem agrupamento semântico. ID desempata em ordem crescente. " +
                "Valores não finitos legados ficam após todos os finitos na ordem por valor e são sinalizados com amount null. " +
                "Retorna apenas uma página, matching_count agregado de todo o filtro, has_more, next e cobertura explícita. " +
                "Para continuar, copie next para after mantendo filtros e ordem. Não some páginas nem calcule totais: use expense_totals. " +
                "Prefira agregados quando bastarem. Se não concluir as páginas necessárias, admita a cobertura limitada. Não há snapshot entre consultas.",
            parameters = new { type = "OBJECT", properties, required = new[] { "period", "order" } }
        });
    }

    internal static async Task<JsonElement> ExecuteAsync(IExpenseSearchRepository repository, JsonElement args,
        DateTimeOffset reference, CancellationToken cancellationToken)
    {
        ValidateFields(args, "period", "category", "description", "minimum_amount", "maximum_amount", "order", "page_size", "after");
        FinancialToolFilter parsed = ParseFilter(args, reference);
        string orderName = RequiredString(args, "order");
        ExpenseSearchOrder order = orderName switch
        {
            "date_asc" => ExpenseSearchOrder.DateAscending,
            "date_desc" => ExpenseSearchOrder.DateDescending,
            "amount_asc" => ExpenseSearchOrder.AmountAscending,
            "amount_desc" => ExpenseSearchOrder.AmountDescending,
            _ => throw new InvalidDataException("Invalid order.")
        };
        int pageSize = args.TryGetProperty("page_size", out _) ? RequiredInteger(args, "page_size", 1, MaximumPageSize) : 20;
        string queryKey = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            filter = parsed.Filter, order, reference_utc = reference.UtcDateTime
        })));
        ExpenseSearchCursor? after = args.TryGetProperty("after", out JsonElement cursor)
            ? ParseCursor(cursor, parsed.Filter, order, queryKey) : null;
        var query = new ExpenseSearchQuery(parsed.Filter, order, pageSize, after);
        ExpenseSearchPage page = await repository.SearchAsync(query, cancellationToken).WaitAsync(cancellationToken);
        object[] items = page.Items.Select(Item).ToArray();
        object? next = page.HasMore && page.Items.Count > 0 ? Cursor(page.Items[^1], order, queryKey) : null;
        long invalid = page.Items.LongCount(expense => !Valid(expense));
        return JsonSerializer.SerializeToElement(new
        {
            status = invalid > 0 ? "unreliable_legacy_data" : page.MatchingCount == 0 && items.Length == 0 ? "no_records" : items.Length == 0 ? "page_empty" : "ok",
            items,
            page_count = items.Length,
            matching_count = page.MatchingCount,
            matching_count_scope = "all_matching_records_not_page",
            invalid_count_in_page = invalid,
            has_more = page.HasMore,
            next,
            coverage = after is null && !page.HasMore && page.MatchingCount == items.Length ? "all_matching_records" : "matching_records_page",
            totals = "Use expense_totals com os mesmos filtros; nunca derive somas, médias ou participações desta página.",
            pagination_consistency = "Keyset com desempate por ID; sem snapshot. Inserções, exclusões ou alterações concorrentes podem mudar páginas e contagens.",
            order = orderName,
            tie_breaker = "id_asc",
            non_finite_amount_order = "last_then_id_asc",
            requested_start_local = parsed.Start?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            requested_end_local_inclusive = parsed.End?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            observed_start_utc = parsed.Filter.StartUtc,
            observed_end_utc = parsed.Filter.EndUtc,
            observed_end_local = LocalInstant(parsed.Filter.EndUtc),
            observed_end_inclusive = parsed.Filter.IncludeEnd,
            ongoing = parsed.Filter.IncludeEnd,
            observed_empty = parsed.Filter.StartUtc > parsed.Filter.EndUtc,
            time_zone = "America/Sao_Paulo",
            category = parsed.Filter.Category is { } category ? CategoryCatalog.GetDisplayName(category) : null,
            description = parsed.Filter.Description,
            amount_range_semantics = FinancialToolArguments.AmountRangeSemantics,
            minimum_amount = parsed.Filter.MinimumAmount,
            maximum_amount = parsed.Filter.MaximumAmount
        });
    }

    private static ExpenseSearchCursor ParseCursor(JsonElement cursor, ExpenseSummaryFilter filter, ExpenseSearchOrder order, string queryKey)
    {
        bool byDate = order is ExpenseSearchOrder.DateAscending or ExpenseSearchOrder.DateDescending;
        ValidateFields(cursor, "query_key", "id", byDate ? "date_utc" : "amount");
        if (RequiredString(cursor, "query_key") != queryKey) throw new InvalidDataException("Continuation does not match query.");
        int id = RequiredInteger(cursor, "id", 1, int.MaxValue);
        if (byDate)
        {
            if (!DateTime.TryParseExact(RequiredString(cursor, "date_utc"), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out DateTime date) || date.Kind != DateTimeKind.Utc
                || date < filter.StartUtc || date > filter.EndUtc || !filter.IncludeEnd && date == filter.EndUtc)
                throw new InvalidDataException("Invalid continuation date.");
            return new ExpenseSearchCursor(id, date);
        }
        if (!cursor.TryGetProperty("amount", out JsonElement field)) throw new InvalidDataException("Missing continuation amount.");
        double? amount = null;
        if (field.ValueKind != JsonValueKind.Null)
        {
            if (field.ValueKind != JsonValueKind.Number || !field.TryGetDouble(out double raw) || !double.IsFinite(raw))
                throw new InvalidDataException("Invalid continuation amount.");
            amount = raw;
        }
        if (amount < filter.MinimumAmount || amount > filter.MaximumAmount
            || amount is null && (filter.MinimumAmount is not null || filter.MaximumAmount is not null))
            throw new InvalidDataException("Continuation outside amount range.");
        return new ExpenseSearchCursor(id, Amount: amount);
    }

    private static object Cursor(Expense expense, ExpenseSearchOrder order, string key) =>
        order is ExpenseSearchOrder.DateAscending or ExpenseSearchOrder.DateDescending
            ? new { query_key = key, id = expense.Id, date_utc = expense.DateUtc.ToString("O", CultureInfo.InvariantCulture) }
            : (object)new { query_key = key, id = expense.Id, amount = double.IsFinite(expense.Amount) ? (double?)expense.Amount : null };

    private static bool Valid(Expense expense) => double.IsFinite(expense.Amount) && expense.Amount > 0
        && Enum.IsDefined(expense.Category) && !string.IsNullOrWhiteSpace(expense.Description);

    private static object Item(Expense expense) => new
    {
        id = expense.Id,
        description = expense.Description,
        category = Enum.IsDefined(expense.Category) ? CategoryCatalog.GetDisplayName(expense.Category) : null,
        category_status = Enum.IsDefined(expense.Category) ? "ok" : "invalid_legacy_category",
        amount = double.IsFinite(expense.Amount) ? (double?)expense.Amount : null,
        amount_brl = double.IsFinite(expense.Amount)
            ? "R$ " + BrazilianCurrencyFormatter.FormatAmount(Math.Round(expense.Amount, 2, MidpointRounding.ToEven)) : null,
        amount_status = !double.IsFinite(expense.Amount) ? "non_finite_legacy_amount" : expense.Amount <= 0 ? "invalid_legacy_amount" : "ok",
        date_utc = expense.DateUtc,
        date_local = LocalInstant(expense.DateUtc),
        status = Valid(expense) ? "ok" : "unreliable_legacy_data"
    };

    private static DateTimeOffset LocalInstant(DateTime utc) => TimeZoneInfo.ConvertTime(new DateTimeOffset(utc),
        TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
}
