using FinanceBot.Domain.Categories;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using FinanceBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace FinanceBot.IntegrationTests.Infrastructure;

/// <summary>Opt-in only: needs an explicitly provided disposable test database; never starts Docker or PostgreSQL.</summary>
public sealed class ExpenseBatchPostgreSqlTests
{
    [PostgreSqlFact]
    [Trait("Category", "PostgreSql")]
    public async Task BatchCommitsWithIdsAndCanBeReadFromAnotherContext()
    {
        await using var database = await IsolatedSchema.CreateAsync();
        int[] ids;
        await using (var context = new FinanceBotDbContext(database.Options))
        {
            var batch = new[] { ExpenseAt(12.34, "Produto A"), ExpenseAt(56.78, "Produto B") };
            var result = Assert.IsType<ExpenseBatchResult.Confirmed>(await new ExpenseRepository(context).AddBatchAsync(batch, CancellationToken.None));
            ids = result.Expenses.Select(e => e.Id).ToArray();
            Assert.All(ids, id => Assert.True(id > 0));
            Assert.Equal(2, ids.Distinct().Count());
        }
        await using var other = new FinanceBotDbContext(database.Options);
        var saved = await other.Expenses.OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(ids, saved.Select(e => e.Id));
        Assert.Equal(new[] { 12.34, 56.78 }, saved.Select(e => e.Amount));
        Assert.All(saved, e => { Assert.Equal(Category.Mercado, e.Category); Assert.Equal(DateTimeKind.Utc, e.DateUtc.Kind); });
    }

    [PostgreSqlFact]
    [Trait("Category", "PostgreSql")]
    public async Task OneInvalidInsertRollsBackTheEntireBatch()
    {
        await using var database = await IsolatedSchema.CreateAsync();
        await using (var context = new FinanceBotDbContext(database.Options))
        {
            var result = await new ExpenseRepository(context).AddBatchAsync([ExpenseAt(1, "Primeiro"), ExpenseAt(2, new string('x', 256))], CancellationToken.None);
            Assert.IsType<ExpenseBatchResult.NotSaved>(result);
        }
        await using var other = new FinanceBotDbContext(database.Options);
        Assert.Empty(await other.Expenses.ToListAsync());
    }

    private static Expense ExpenseAt(double amount, string description) =>
        ((ExpenseCreationResult.Success)Expense.Create(amount, description, Category.Mercado, new DateTime(2026, 5, 15, 2, 59, 0, DateTimeKind.Utc))).Expense;

    private sealed class PostgreSqlFactAttribute : FactAttribute
    {
        public PostgreSqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FINANCEBOT_POSTGRES_TEST_CONNECTION")))
                Skip = "Requires an explicitly authorized disposable PostgreSQL test database. No Docker is started.";
        }
    }

    private sealed class IsolatedSchema(NpgsqlConnection connection, string schema, DbContextOptions<FinanceBotDbContext> options) : IAsyncDisposable
    {
        public DbContextOptions<FinanceBotDbContext> Options { get; } = options;
        public static async Task<IsolatedSchema> CreateAsync()
        {
            string configured = Environment.GetEnvironmentVariable("FINANCEBOT_POSTGRES_TEST_CONNECTION")!;
            var connection = new NpgsqlConnection(configured);
            await connection.OpenAsync();
            string schema = "invoice_test_" + Guid.NewGuid().ToString("N");
            await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection)) await create.ExecuteNonQueryAsync();
            var builder = new NpgsqlConnectionStringBuilder(configured) { SearchPath = schema };
            var options = new DbContextOptionsBuilder<FinanceBotDbContext>().UseNpgsql(builder.ConnectionString,
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema)).Options;
            var database = new IsolatedSchema(connection, schema, options);
            try
            {
                await using var context = new FinanceBotDbContext(options);
                await context.Database.MigrateAsync();
                return database;
            }
            catch { await database.DisposeAsync(); throw; }
        }
        public async ValueTask DisposeAsync()
        {
            // The identifier is generated solely by this fixture, never supplied by configuration.
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await drop.ExecuteNonQueryAsync();
            await connection.DisposeAsync();
        }
    }
}
