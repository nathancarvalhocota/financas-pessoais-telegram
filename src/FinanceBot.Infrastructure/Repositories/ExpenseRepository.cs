using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace FinanceBot.Infrastructure.Repositories;

public sealed class ExpenseRepository : IExpenseRepository
{
    private readonly FinanceBotDbContext _financeBotDbContext;

    public ExpenseRepository(FinanceBotDbContext financeBotDbContext)
    {
        _financeBotDbContext = financeBotDbContext;
    }

    public async Task AddAsync(Expense expense, CancellationToken cancellationToken)
    {
        await _financeBotDbContext.Expenses.AddAsync(expense, cancellationToken);
        await _financeBotDbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken)
    {
        if (expenses.Count == 0) return new ExpenseBatchResult.Confirmed(Array.Empty<Expense>());
        if (cancellationToken.IsCancellationRequested) return new ExpenseBatchResult.NotSaved();

        IDbContextTransaction? transaction = null;
        bool savingStarted = false;
        bool commitStarted = false;
        try
        {
            // InMemory is used only by HTTP tests; it does not demonstrate atomicity.
            if (_financeBotDbContext.Database.IsRelational())
                transaction = await _financeBotDbContext.Database.BeginTransactionAsync(cancellationToken);
            _financeBotDbContext.Expenses.AddRange(expenses);
            savingStarted = true;
            await _financeBotDbContext.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                commitStarted = true;
                await transaction.CommitAsync(cancellationToken);
            }
            return new ExpenseBatchResult.Confirmed(expenses);
        }
        catch (Exception exception)
        {
            // Even a subsequent successful rollback cannot disprove an acknowledged-lost commit.
            if (commitStarted) return new ExpenseBatchResult.Unknown { FailureExceptionType = exception.GetType().Name };
            if (!savingStarted) return new ExpenseBatchResult.NotSaved { FailureExceptionType = exception.GetType().Name };
            if (transaction is not null)
            {
                try
                {
                    using var rollbackTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await transaction.RollbackAsync(rollbackTimeout.Token);
                    return new ExpenseBatchResult.NotSaved { FailureExceptionType = exception.GetType().Name };
                }
                catch (Exception) { }
            }
            return new ExpenseBatchResult.Unknown { FailureExceptionType = exception.GetType().Name };
        }
        finally
        {
            // Never leave uncertain inserts available for a later SaveChanges in this scope.
            foreach (Expense expense in expenses) _financeBotDbContext.Entry(expense).State = EntityState.Detached;
            if (transaction is not null)
            {
                try { await transaction.DisposeAsync(); }
                catch (Exception) { /* Disposal cannot change a confirmed or uncertain commit. */ }
            }
        }
    }

    public async Task<IReadOnlyList<Expense>> ListByPeriodAsync(
        DateTime periodStartUtc,
        DateTime periodEndExclusiveUtc,
        CancellationToken cancellationToken)
    {
        List<Expense> expenses = await _financeBotDbContext.Expenses
            .AsNoTracking()
            .Where(expense => expense.DateUtc >= periodStartUtc && expense.DateUtc < periodEndExclusiveUtc)
            .OrderByDescending(expense => expense.DateUtc)
            .ToListAsync(cancellationToken);

        return expenses;
    }

    public async Task<Expense?> FindByIdAsync(int expenseId, CancellationToken cancellationToken)
    {
        Expense? expense = await _financeBotDbContext.Expenses
            .FirstOrDefaultAsync(expense => expense.Id == expenseId, cancellationToken);

        return expense;
    }

    public async Task DeleteAsync(Expense expense, CancellationToken cancellationToken)
    {
        _financeBotDbContext.Expenses.Remove(expense);
        await _financeBotDbContext.SaveChangesAsync(cancellationToken);
    }
}
