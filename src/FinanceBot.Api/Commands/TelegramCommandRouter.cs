using FinanceBot.Api.Commands.Handlers;
using FinanceBot.Api.Commands.Parsing;
using FinanceBot.Api.Commands.Formatting;
using FinanceBot.Domain.Expenses;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Models;

namespace FinanceBot.Api.Commands;

public sealed class TelegramCommandRouter
{
    private readonly RegisterExpenseCommandHandler _registerExpenseCommandHandler;
    private readonly ListExpensesCommandHandler _listExpensesCommandHandler;
    private readonly DeleteExpenseCommandHandler _deleteExpenseCommandHandler;
    private readonly CategoryLimitCommandHandler _categoryLimitCommandHandler;
    private readonly ModelSelectionCommandHandler _modelSelectionCommandHandler;

    public TelegramCommandRouter(
        RegisterExpenseCommandHandler registerExpenseCommandHandler,
        ListExpensesCommandHandler listExpensesCommandHandler,
        DeleteExpenseCommandHandler deleteExpenseCommandHandler,
        CategoryLimitCommandHandler categoryLimitCommandHandler,
        ModelSelectionCommandHandler modelSelectionCommandHandler)
    {
        _registerExpenseCommandHandler = registerExpenseCommandHandler;
        _listExpensesCommandHandler = listExpensesCommandHandler;
        _deleteExpenseCommandHandler = deleteExpenseCommandHandler;
        _categoryLimitCommandHandler = categoryLimitCommandHandler;
        _modelSelectionCommandHandler = modelSelectionCommandHandler;
    }

    public TelegramCommandRouter(
        IExpenseRepository expenseRepository,
        ICategoryLimitRepository categoryLimitRepository,
        IModelSelectionRepository modelSelectionRepository)
        : this(
            new RegisterExpenseCommandHandler(expenseRepository, categoryLimitRepository),
            new ListExpensesCommandHandler(expenseRepository),
            new DeleteExpenseCommandHandler(expenseRepository),
            new CategoryLimitCommandHandler(expenseRepository, categoryLimitRepository, TimeProvider.System),
            new ModelSelectionCommandHandler(modelSelectionRepository))
    {
    }

    public async Task<string> RouteMessageAsync(
        string messageText,
        DateTimeOffset messageDateUtc,
        CancellationToken cancellationToken)
    {
        TelegramCommand command = TelegramCommandParser.Parse(messageText);

        return command.Name switch
        {
            "/compra" => RegisterExpenseFormatter.Format(await _registerExpenseCommandHandler.HandleRegisterExpenseAsync(
                command.Text,
                messageDateUtc,
                cancellationToken)),
            "/listar" => ExpenseListFormatter.Format(await _listExpensesCommandHandler.HandleListExpensesAsync(
                command.Text,
                messageDateUtc,
                cancellationToken)),
            "/deletar" => DeleteExpenseFormatter.Format(await _deleteExpenseCommandHandler.HandleDeleteExpenseAsync(
                command.Text,
                cancellationToken)),
            "/limite" => CategoryLimitFormatter.Format(await _categoryLimitCommandHandler.HandleSetCategoryLimitAsync(
                command.Text,
                cancellationToken)),
            "/start" => TelegramCommandMessages.Start,
            "/model" => ModelSelectionFormatter.Format(await _modelSelectionCommandHandler.HandleAsync(
                command.Text,
                cancellationToken)),
            "/info" => TelegramCommandMessages.Info,
            "/ai" => TelegramCommandMessages.AiUsage,
            _ => TelegramCommandMessages.UnknownCommand
        };
    }
}
