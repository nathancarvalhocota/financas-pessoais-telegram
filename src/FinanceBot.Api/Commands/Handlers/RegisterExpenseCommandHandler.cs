using FinanceBot.Api.Commands.Parsing;
using FinanceBot.Api.Commands.Results;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.CategoryLimits;

namespace FinanceBot.Api.Commands.Handlers;

public sealed class RegisterExpenseCommandHandler
{
    private readonly IExpenseRepository _expenseRepository;
    private readonly ICategoryLimitRepository _categoryLimitRepository;

    public RegisterExpenseCommandHandler(
        IExpenseRepository expenseRepository,
        ICategoryLimitRepository categoryLimitRepository)
    {
        _expenseRepository = expenseRepository;
        _categoryLimitRepository = categoryLimitRepository;
    }

    public async Task<RegisterExpenseResult> HandleRegisterExpenseAsync(
        string messageText,
        DateTimeOffset messageDateUtc,
        CancellationToken cancellationToken)
    {
        ExpenseParseResult parsed = ExpenseParser.Parse(messageText);
        if (parsed is ExpenseParseResult.Failure failure)
        {
            return new RegisterExpenseResult.Failure(failure.Error switch
            {
                ExpenseParseError.InvalidSyntax => new RegisterExpenseError.InvalidSyntax(),
                ExpenseParseError.InvalidAmount => new RegisterExpenseError.InvalidAmount(),
                ExpenseParseError.MissingDescription => new RegisterExpenseError.MissingDescription(),
                ExpenseParseError.UnknownCategory unknown => new RegisterExpenseError.UnknownCategory(unknown.Text),
                _ => throw new InvalidOperationException("Unknown expense parse error.")
            });
        }

        var input = (ExpenseParseResult.Success)parsed;
        ExpenseCreationResult creation = Expense.Create(input.Amount, input.Description, input.Category, messageDateUtc.UtcDateTime);
        if (creation is ExpenseCreationResult.Failure invalid)
        {
            return new RegisterExpenseResult.Failure(invalid.Error switch
            {
                ExpenseError.InvalidAmount => new RegisterExpenseError.InvalidAmount(),
                ExpenseError.MissingDescription => new RegisterExpenseError.MissingDescription(),
                ExpenseError.InvalidCategory => new RegisterExpenseError.UnknownCategory(input.Category.ToString()),
                _ => throw new InvalidOperationException("Unknown expense domain error.")
            });
        }

        Expense expense = ((ExpenseCreationResult.Success)creation).Expense;
        await _expenseRepository.AddAsync(expense, cancellationToken);

        ExpenseRegistrationFeedback feedback = await ExpenseRegistrationEvaluation.EvaluateAsync(
            _expenseRepository, _categoryLimitRepository, expense.Category, expense.DateUtc, expense.Amount, cancellationToken);
        return new RegisterExpenseResult.Success(ExpenseItem.From(expense), feedback.Progress, feedback.Alert);
    }
}
