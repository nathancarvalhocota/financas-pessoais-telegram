using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Billing;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;

namespace FinanceBot.Api.Commands.Handlers;

internal static class ExpenseRegistrationEvaluation
{
    public static async Task<ExpenseRegistrationFeedback> EvaluateAsync(
        IExpenseRepository expenses, ICategoryLimitRepository limits,
        Category category, DateTime dateUtc, double registeredAmount, CancellationToken cancellationToken,
        bool normalizeCents = false)
    {
        CategoryLimit? limit = await limits.GetByCategoryAsync(category, cancellationToken);
        BillingCycle currentCycle = BillingCycle.GetBillingCycle(DateTimeConverter.GetBusinessDate(dateUtc));
        var (currentStartUtc, currentEndExclusiveUtc) = DateTimeConverter.GetUtcPeriod(currentCycle);
        IReadOnlyList<Expense> currentExpenses = await expenses.ListByPeriodAsync(
            currentStartUtc, currentEndExclusiveUtc, cancellationToken);

        CategoryLimitProgress? progress = limit?.EvaluateProgress(
            Sum(currentExpenses.Where(item => item.Category == category), normalizeCents));

        BillingCycle previousCycle = BillingCycle.GetBillingCycle(currentCycle.StartDate.AddMonths(-1));
        var (previousStartUtc, previousEndExclusiveUtc) = DateTimeConverter.GetUtcPeriod(previousCycle);
        IReadOnlyList<Expense> previousExpenses = await expenses.ListByPeriodAsync(
            previousStartUtc, previousEndExclusiveUtc, cancellationToken);

        return new(progress, PrepareAlert(registeredAmount, currentCycle, previousCycle, currentExpenses, previousExpenses, normalizeCents));
    }

    private static SpendingPaceAlert? PrepareAlert(
        double registeredAmount, BillingCycle currentCycle, BillingCycle previousCycle,
        IReadOnlyList<Expense> currentExpenses, IReadOnlyList<Expense> previousExpenses, bool normalizeCents)
    {
        double currentTotal = Sum(currentExpenses, normalizeCents);
        double previousTotal = Sum(previousExpenses, normalizeCents);
        double totalBefore = normalizeCents
            ? (double)(decimal.Round((decimal)currentTotal, 2) - decimal.Round((decimal)registeredAmount, 2))
            : currentTotal - registeredAmount;
        // Integer cents keep the existing ratios exact at currency boundaries for invoices.
        SpendingAlertLevel? level = normalizeCents
            ? SpendingAlertPolicy.GetCrossedLevel(InCents(previousTotal), InCents(Math.Max(0, totalBefore)), InCents(currentTotal))
            : SpendingAlertPolicy.GetCrossedLevel(previousTotal, Math.Max(0, totalBefore), currentTotal);
        if (level is null) return null;

        var categories = new List<CategorySpendingComparison>();
        foreach (Category category in CategoryCatalog.GetAll())
        {
            double current = Sum(currentExpenses.Where(item => item.Category == category), normalizeCents);
            double previous = Sum(previousExpenses.Where(item => item.Category == category), normalizeCents);
            SpendingComparison comparison;
            if (previous <= 0 && current <= 0)
                comparison = new SpendingComparison.NoSpending();
            else if (previous <= 0)
                comparison = new SpendingComparison.NoHistory();
            else
                comparison = new SpendingComparison.Comparable((int)Math.Round(current / previous * 100), current - previous);
            categories.Add(new CategorySpendingComparison(category, current, previous, comparison));
        }

        return new SpendingPaceAlert(level.Value, currentCycle, previousCycle, currentTotal, previousTotal,
            (int)Math.Round(currentTotal / previousTotal * 100), currentTotal - previousTotal, categories);
    }

    private static double Sum(IEnumerable<Expense> expenses, bool normalizeCents) => normalizeCents
        ? (double)expenses.Sum(expense => decimal.Round((decimal)expense.Amount, 2))
        : expenses.Sum(expense => expense.Amount);

    private static double InCents(double amount) => (double)(decimal.Round((decimal)amount, 2) * 100m);
}

internal sealed record ExpenseRegistrationFeedback(CategoryLimitProgress? Progress, SpendingPaceAlert? Alert);
