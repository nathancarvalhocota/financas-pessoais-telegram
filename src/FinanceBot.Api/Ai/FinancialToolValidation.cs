namespace FinanceBot.Api.Ai;

internal enum FinancialToolError
{
    UnsupportedTool, UnsupportedOperation, InvalidObject, InvalidField, DuplicateField, MissingPeriod,
    UnsupportedPeriod, InvalidCycleOffset, InvalidDateRange, InvalidCategory, InvalidAmountRange,
    InvalidString, InvalidInteger, InvalidDate, InvalidAmount, MissingComparisonPeriod, InvalidComparisonMode
}

internal static class FinancialToolValidation
{
    private static readonly object ErrorKey = new(), FieldKey = new(), ToolKey = new();
    private static readonly string[] KnownFields = ["period", "kind", "offset", "month", "year", "start", "end",
        "category", "description", "minimum_amount", "maximum_amount", "group_by", "average", "current_period",
        "previous_period", "comparison_mode", "normalized_metric", "expense_ids", "operation", "reduction_percent", "order", "page_size",
        "after", "query_key", "id", "date_utc", "amount"];

    internal static InvalidDataException Create(FinancialToolError error, string? field = null)
    {
        var exception = new InvalidDataException(Detail(error));
        exception.Data[ErrorKey] = error;
        if (field is not null && KnownFields.Contains(field, StringComparer.Ordinal)) exception.Data[FieldKey] = field;
        return exception;
    }

    internal static void IdentifyTool(InvalidDataException exception, string name) => exception.Data[ToolKey] = name switch
    {
        FinancialTools.Name or ExpenseSearchTool.Name or ExpenseComparisonTool.Name or CategoryLimitsTool.Name or SavingsScenarioTool.Name => name,
        _ => "unsupported"
    };

    internal static (string? ToolName, string? Code, string? Field, string? Detail, bool Unavailable) Describe(Exception exception)
    {
        if (exception is not InvalidDataException) return default;
        string? tool = exception.Data[ToolKey] as string;
        if (exception.Data[ErrorKey] is not FinancialToolError error) return (tool, null, null, null, false);
        return (tool, error.ToString(), exception.Data[FieldKey] as string, Detail(error),
            error is FinancialToolError.UnsupportedTool or FinancialToolError.UnsupportedOperation);
    }

    private static string Detail(FinancialToolError error) => error switch
    {
        FinancialToolError.UnsupportedTool => "The requested financial tool is not available.",
        FinancialToolError.UnsupportedOperation => "The requested operation is not available for this tool.",
        FinancialToolError.InvalidObject => "Tool arguments or a nested parameter must be a JSON object.",
        FinancialToolError.InvalidField => "A field is not supported in this tool or period kind; use only the declared schema fields.",
        FinancialToolError.DuplicateField => "A field was supplied more than once.",
        FinancialToolError.MissingPeriod => "A required period is missing.",
        FinancialToolError.UnsupportedPeriod => "The period kind is unsupported; use a declared kind. billing_cycle accepts a relative offset.",
        FinancialToolError.InvalidCycleOffset => "The billing cycle offset is outside the supported calendar.",
        FinancialToolError.InvalidDateRange => "The date range is invalid or cannot represent its exclusive end.",
        FinancialToolError.InvalidCategory => "The category must belong to the existing category catalog.",
        FinancialToolError.InvalidAmountRange => "The minimum amount exceeds the maximum amount.",
        FinancialToolError.InvalidString => "A required string is missing, empty, null or has the wrong type.",
        FinancialToolError.InvalidInteger => "A required integer is missing or outside its allowed range.",
        FinancialToolError.InvalidDate => "A date is invalid; tool dates must use YYYY-MM-DD.",
        FinancialToolError.InvalidAmount => "An amount must be a finite non-negative number.",
        FinancialToolError.MissingComparisonPeriod => "Explicit comparisons require both current_period and previous_period.",
        FinancialToolError.InvalidComparisonMode => "Comparison mode must be full_periods, or matched_cycle_days for a current billing cycle compared with a closed billing cycle.",
        _ => "Financial tool validation failed."
    };
}
