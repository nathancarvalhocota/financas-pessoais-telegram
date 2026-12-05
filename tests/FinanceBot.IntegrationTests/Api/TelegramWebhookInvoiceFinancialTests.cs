using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Categories;
using FinanceBot.Domain.CategoryLimits;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using FinanceBot.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    private static readonly DateTime InvoiceCurrentStart = new(2026, 4, 15, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime InvoicePreviousStart = new(2026, 3, 15, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTimeOffset InvoiceFinancialDate = new(2026, 4, 20, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(125, "ALERTA AMARELO")]
    [InlineData(150, "ALERTA VERMELHO")]
    [InlineData(200, "ALERTA URGENTE")]
    public async Task Photo_BatchPresentsHighestCrossedAlertOnceAfterConfirmation(int currentTotal, string heading)
    {
        decimal batchTotal = currentTotal - 20;
        var extraction = new InvoiceExtractionFake(new([
            new(1, "Produto A", null, false, batchTotal / 2, []),
            new(2, "Produto B", null, false, batchTotal / 2, [])], batchTotal, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        await SeedInvoiceFinancesAsync(factory, 100,
            InvoiceFinancialExpense(100, Category.Mercado, InvoicePreviousStart),
            InvoiceFinancialExpense(20, Category.Uber, InvoiceCurrentStart));

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = string.Concat(factory.RecordingTelegramMessageHandler.SentMessages.Select(message => message.Text));
        Assert.Contains(heading, report);
        Assert.Equal(1, Occurrences(report, "ALERTA "));
        Assert.Contains($"Gasto atual: {currentTotal}% do ciclo anterior", report);
        Assert.Contains("Uber: R$ 20,00 vs R$ 0,00 (sem histórico comparável)", report);
        Assert.Contains("Saude: R$ 0,00 vs R$ 0,00 (sem gastos nos dois períodos)", report);
        Assert.True(report.IndexOf("ID ", StringComparison.Ordinal) < report.IndexOf("Limite de Mercado", StringComparison.Ordinal));
        Assert.True(report.IndexOf("Limite de Mercado", StringComparison.Ordinal) < report.IndexOf(heading, StringComparison.Ordinal));
        Assert.Equal(1, extraction.Calls);
        using var scope = factory.Services.CreateScope();
        Expense[] saved = await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses
            .Where(expense => expense.Description.StartsWith("Produto ")).ToArrayAsync();
        Assert.Equal(2, saved.Length);
        foreach (Expense expense in saved) Assert.Contains($"ID {expense.Id}: {expense.Description}", report);
    }

    [Theory]
    [InlineData("0.20", false)]
    [InlineData("0.21", true)]
    public async Task Photo_FractionalBatchDoesNotFalselyExceedAnEqualLimit(string secondAmount, bool exceeded)
    {
        decimal amount = decimal.Parse(secondAmount, CultureInfo.InvariantCulture);
        var extraction = new InvoiceExtractionFake(new([
            new(1, "Primeiro", null, false, 0.1m, []), new(2, "Segundo", null, false, amount, [])], 0.1m + amount, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        await SeedInvoiceFinancesAsync(factory, 0.3);

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        if (exceeded)
            Assert.Contains("Limite de Mercado ultrapassado: R$ 0,31 de R$ 0,30", report);
        else
        {
            Assert.Contains("Mercado: R$ 0,30 de R$ 0,30 (100%)", report);
            Assert.DoesNotContain("ultrapassado", report);
        }
        Assert.DoesNotContain("ALERTA ", report);
        Assert.DoesNotContain("indisponível", report);
        using var scope = factory.Services.CreateScope();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
    }

    [Theory]
    [InlineData("0.28", "0.35", "ALERTA AMARELO")]
    [InlineData("0.10", "0.15", "ALERTA VERMELHO")]
    public async Task Photo_FractionalCurrencyThresholdUsesTheExistingPolicyWithoutBinaryBoundaryLoss(
        string previousAmount, string batchAmount, string heading)
    {
        decimal total = decimal.Parse(batchAmount, CultureInfo.InvariantCulture);
        var extraction = new InvoiceExtractionFake(new([new(1, "Produto", null, false, total, [])], total, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        await SeedInvoiceFinancesAsync(factory, null,
            InvoiceFinancialExpense(double.Parse(previousAmount, CultureInfo.InvariantCulture), Category.Mercado, InvoicePreviousStart));
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains(heading, report);
        Assert.Equal(1, Occurrences(report, "ALERTA "));
        Assert.DoesNotContain("indisponível", report);
    }

    [Fact]
    public async Task Photo_DoesNotRepeatAnAlreadyCrossedThresholdBecauseOfBinarySubtraction()
    {
        var extraction = new InvoiceExtractionFake(new([new(1, "Novo", null, false, 0.01m, [])], 0.01m, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        await SeedInvoiceFinancesAsync(factory, null,
            InvoiceFinancialExpense(0.16, Category.Mercado, InvoicePreviousStart),
            InvoiceFinancialExpense(0.20, Category.Mercado, InvoiceCurrentStart));
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.DoesNotContain("ALERTA ", report);
        Assert.DoesNotContain("indisponível", report);
        Assert.Contains("ID ", report);
    }

    [Fact]
    public async Task Photo_UsesOriginalBusinessCycleAndOnlyTheConfirmedPartialBatchForEvaluation()
    {
        var date = new DateTimeOffset(2026, 5, 15, 2, 59, 0, TimeSpan.Zero);
        var extraction = new InvoiceExtractionFake(new([
            new(1, "Salvo", null, false, 50m, []),
            new(2, "Rejeitado", null, false, 1000m, [InvoiceItemIssue.LineTotalUncertain])], 50m, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        await SeedInvoiceFinancesAsync(factory, 150,
            InvoiceFinancialExpense(100, Category.Mercado, InvoicePreviousStart),
            InvoiceFinancialExpense(100, Category.Mercado, InvoiceCurrentStart),
            InvoiceFinancialExpense(1000, Category.Mercado, InvoicePreviousStart.AddTicks(-1)),
            InvoiceFinancialExpense(1000, Category.Mercado, new DateTime(2026, 5, 15, 3, 0, 0, DateTimeKind.Utc)));

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", date));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("Despesas registradas parcialmente", report);
        Assert.Contains("Ciclo atual (15/04/2026 a 14/05/2026): R$ 150,00", report);
        Assert.Contains("Ciclo anterior (15/03/2026 a 14/04/2026): R$ 100,00", report);
        Assert.Contains("ALERTA VERMELHO", report);
        Assert.DoesNotContain("ALERTA URGENTE", report);
        Assert.Contains("Mercado: R$ 150,00 de R$ 150,00 (100%)", report);
        Assert.DoesNotContain("ultrapassado", report);
        Assert.Contains("Total registrado confirmado: R$ 50,00", report);
        Assert.Contains("Rejeitado", report);
        using var scope = factory.Services.CreateScope();
        Expense saved = Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses
            .Where(expense => expense.Description == "Salvo").ToArrayAsync());
        Assert.Equal(date.UtcDateTime, saved.DateUtc);
        Assert.Contains($"ID {saved.Id}: Salvo", report);
        Assert.Equal(5, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
    }

    [Fact]
    public async Task Photo_WithoutCategoryLimitOrPreviousHistoryIsANormalConfirmedRegistration()
    {
        using var factory = InvoiceFactory(new InvoiceExtractionFake(ValidInvoice()), new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("Despesas registradas:", report);
        Assert.Contains("Total registrado confirmado: R$ 10,00", report);
        Assert.DoesNotContain("ALERTA ", report);
        Assert.DoesNotContain("Limite de", report);
        Assert.DoesNotContain("indisponível", report);
    }

    [Theory]
    [InlineData("limit")]
    [InlineData("current")]
    [InlineData("previous")]
    public async Task Photo_FinancialQueryFailurePreservesCommittedExpensesAndAcknowledgesWebhook(string failure)
    {
        var probe = new InvoiceFinancialFailure(failure);
        var extraction = new InvoiceExtractionFake(new([
            new(1, "Confirmado", null, false, 20m, []),
            new(2, "Rejeitado", null, false, null, [])], 20m, []));
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.RemoveAll<IInvoiceExtractionService>();
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
                services.AddScoped<IExpenseRepository>(provider => new InvoiceFinancialRepository(
                    new ExpenseRepository(provider.GetRequiredService<FinanceBotDbContext>()), probe));
                services.AddScoped<ICategoryLimitRepository>(_ => probe);
            }
        };
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        Expense saved = Assert.Single(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
        Assert.Equal("Confirmado", saved.Description);
        Assert.Equal(20, saved.Amount);
        Assert.Equal(1, probe.BatchCalls);
        Assert.Equal(1, extraction.Calls);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains($"ID {saved.Id}: Confirmado", report);
        Assert.Contains("Total registrado confirmado: R$ 20,00", report);
        Assert.Contains("Conferência de totais: consistente", report);
        Assert.Contains("Rejeitado", report);
        Assert.Contains("avaliação de limite e alerta indisponível", report);
        Assert.Contains("não repita o registro", report);
        Assert.DoesNotContain("Nenhuma despesa foi salva", report);
        Assert.DoesNotContain("PRIVATE_FINANCIAL_FAILURE", report);
    }

    [Fact]
    public async Task Photo_LongFinancialReportKeepsAllConfirmedItemsAndOneFinancialEvaluation()
    {
        var items = Enumerable.Range(1, 60).Select(position => new InvoiceExtractionItem(position,
            $"ORIGINAL-{position:D3}", $"PRODUTO-{position:D3} 🧾 " + new string('x', 200), false, 1m, [])).ToArray();
        using var factory = InvoiceFactory(new InvoiceExtractionFake(new(items, 60m, [])), new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        await SeedInvoiceFinancesAsync(factory, 50, InvoiceFinancialExpense(20, Category.Mercado, InvoicePreviousStart));
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado", InvoiceFinancialDate));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var parts = factory.RecordingTelegramMessageHandler.SentMessages;
        Assert.True(parts.Count > 1);
        Assert.All(parts, part => Assert.InRange(part.Text.Length, 1, 4096));
        string report = string.Concat(parts.Select(part => part.Text));
        Assert.Equal(1, Occurrences(report, "ALERTA URGENTE"));
        Assert.Equal(1, Occurrences(report, "Limite de Mercado ultrapassado"));
        for (int position = 1; position <= 60; position++)
            Assert.Equal(1, Occurrences(report, $"PRODUTO-{position:D3}"));
        using var scope = factory.Services.CreateScope();
        Assert.Equal(61, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
    }

    private static Expense InvoiceFinancialExpense(double amount, Category category, DateTime dateUtc) =>
        ((ExpenseCreationResult.Success)Expense.Create(amount, "Base financeira", category, dateUtc)).Expense;

    private static async Task SeedInvoiceFinancesAsync(FinanceBotApiFactory factory, double? limit, params Expense[] expenses)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>();
        context.Expenses.AddRange(expenses);
        if (limit is { } amount)
            context.CategoryLimits.Add(((CategoryLimitCreationResult.Success)CategoryLimit.Create(Category.Mercado, amount)).Limit);
        await context.SaveChangesAsync();
    }

    private static int Occurrences(string text, string marker) => text.Split(marker, StringSplitOptions.None).Length - 1;

    private sealed class InvoiceFinancialFailure(string stage) : ICategoryLimitRepository
    {
        public int BatchCalls { get; set; }
        public int PeriodCalls { get; set; }
        public string Stage { get; } = stage;
        public Task<CategoryLimit?> GetByCategoryAsync(Category category, CancellationToken cancellationToken) =>
            Stage == "limit" ? throw new InvalidOperationException("PRIVATE_FINANCIAL_FAILURE") : Task.FromResult<CategoryLimit?>(null);
        public Task UpsertAsync(CategoryLimit limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(CategoryLimit limit, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class InvoiceFinancialRepository(ExpenseRepository repository, InvoiceFinancialFailure probe) : IExpenseRepository
    {
        public Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken)
        {
            probe.BatchCalls++;
            return repository.AddBatchAsync(expenses, cancellationToken);
        }
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime start, DateTime end, CancellationToken cancellationToken)
        {
            string stage = ++probe.PeriodCalls == 1 ? "current" : "previous";
            if (stage == probe.Stage) throw new InvalidOperationException("PRIVATE_FINANCIAL_FAILURE");
            return repository.ListByPeriodAsync(start, end, cancellationToken);
        }
        public Task AddAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Expense?> FindByIdAsync(int id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
