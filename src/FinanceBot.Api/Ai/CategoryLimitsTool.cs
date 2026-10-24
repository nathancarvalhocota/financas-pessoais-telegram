using System.Text.Json;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using static FinanceBot.Api.Ai.FinancialToolArguments;
using static FinanceBot.Api.Ai.ExpenseComparisonTool;

namespace FinanceBot.Api.Ai;

public static class CategoryLimitsTool
{
    public const string Name = "category_limits";
    public static JsonElement Declaration { get; } = JsonSerializer.SerializeToElement(new
    {
        name = Name,
        description = "Lê limites existentes por categoria, sem criar, alterar ou remover. Sem categoria consulta todas as categorias existentes. " +
            "Limite ausente não significa gasto zero, renda disponível ou orçamento completo. Limites são atuais, sem histórico de alterações.",
        parameters = new
        {
            type = "OBJECT",
            properties = new { category = new { type = "STRING", @enum = CategoryCatalog.GetAll().Select(CategoryCatalog.GetDisplayName).ToArray() } }
        }
    });

    internal static async Task<JsonElement> ExecuteAsync(ICategoryLimitRepository repository, JsonElement args, CancellationToken cancellationToken)
    {
        ValidateFields(args, "category");
        Category[] categories = CategoryCatalog.GetAll().ToArray();
        if (args.TryGetProperty("category", out _))
        {
            string name = RequiredString(args, "category");
            categories = categories.Where(category => CategoryCatalog.GetDisplayName(category) == name).ToArray();
            if (categories.Length != 1) throw new InvalidDataException("Invalid category.");
        }
        var limits = new List<object>();
        foreach (Category category in categories)
        {
            CategoryLimit? limit = await repository.GetByCategoryAsync(category, cancellationToken).WaitAsync(cancellationToken);
            bool valid = limit is not null && limit.Category == category && double.IsFinite(limit.Amount) && limit.Amount > 0;
            limits.Add(new
            {
                category = CategoryCatalog.GetDisplayName(category),
                status = limit is null ? "not_configured" : valid ? "ok" : "unreliable_legacy_data",
                amount = valid ? Rounded(limit!.Amount) : null, amount_brl = valid ? Money(limit!.Amount) : null
            });
        }
        return JsonSerializer.SerializeToElement(new
        {
            limits, coverage = "current_configured_limits_for_requested_categories_no_history",
            interpretation = "Limites atuais são contexto por categoria; não comprovam orçamento completo nem renda. Ausência significa limite não configurado, não ausência de registros. Somente leitura."
        });
    }
}
