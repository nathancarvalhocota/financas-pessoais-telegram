using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FinanceBot.Api.Ai;
using FinanceBot.Api.Invoices;
using FinanceBot.Domain.Expenses;
using FinanceBot.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace FinanceBot.IntegrationTests.Api;

public sealed partial class TelegramWebhookEndpointTests
{
    [Fact]
    public async Task Photo_PartialReadingPreservesChosenNamesDuplicatesRejectionsAndGlobalWarnings()
    {
        var extraction = new InvoiceExtractionFake(new([
            new(1, "ARROZ T1", "Arroz tipo 1", false, 10m, []),
            new(2, "LEIT INT", "Leite integral marca sem evidência", true, 2.50m, []),
            new(3, "LEIT INT", null, false, 2.50m, []),
            new(4, "CAFE", null, false, null, [InvoiceItemIssue.LineTotalUnreadable]),
            new(5, null, "Produto inventado", false, 5m, [InvoiceItemIssue.OriginalUnreadable]),
            new(6, "PÃO", null, false, 1.001m, []),
            new(7, "Valor incerto", null, false, 9m, [InvoiceItemIssue.LineTotalUncertain])
        ], 15m, ["Há uma linha não recuperada, sem identificação legível."]));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        using var scope = factory.Services.CreateScope();
        Expense[] saved = await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.OrderBy(e => e.Id).ToArrayAsync();
        Assert.Equal(new[] { "Arroz tipo 1", "LEIT INT", "LEIT INT" }, saved.Select(e => e.Description));
        Assert.Equal(new[] { 10d, 2.5, 2.5 }, saved.Select(e => e.Amount));
        Assert.Equal(3, saved.Select(e => e.Id).Distinct().Count());
        string report = string.Concat(factory.RecordingTelegramMessageHandler.SentMessages.Select(message => message.Text));
        foreach (Expense expense in saved) Assert.Contains($"ID {expense.Id}: {expense.Description}", report);
        Assert.Contains("Original: ARROZ T1", report);
        Assert.DoesNotContain("marca sem evidência", report);
        Assert.DoesNotContain("Produto inventado", report);
        Assert.Contains("rejeitados: 4; despesas confirmadas: 3", report);
        Assert.Contains("total explícito da linha ausente ou ilegível", report);
        Assert.Contains("descrição original ausente ou ilegível", report);
        Assert.Contains("fração adicional de centavo", report);
        Assert.Contains("total da linha incerto", report);
        Assert.Contains("Conferência de totais: consistente em centavos", report);
        Assert.Contains("Há uma linha não recuperada, sem identificação legível.", report);
        Assert.Contains("Total geral da nota: R$ 15,00", report);
        Assert.Contains("Soma elegível extraída: R$ 15,00", report);
        Assert.Contains("Total registrado confirmado: R$ 15,00", report);
        Assert.Contains("Diferença nota - soma elegível: R$ 0,00", report);
        Assert.Contains("Diferença elegível - registrado: R$ 0,00", report);
        foreach (string command in new[] { "/compra", "/deletar", "/listar" }) Assert.Contains(command, report);
        Assert.Contains("pode duplicar", report);
    }

    [Theory]
    [InlineData("0.30", "consistente", "R$ 0,00")]
    [InlineData("0.31", "divergente", "R$ 0,01")]
    [InlineData("0.29", "divergente", "R$ -0,01")]
    [InlineData(null, "impossível", "indisponível")]
    [InlineData("0", "impossível", "indisponível")]
    [InlineData("-1", "impossível", "indisponível")]
    [InlineData("0.301", "impossível", "indisponível")]
    public async Task Photo_ReconciliationNeverBlocksValidItemsOrAdjustsACent(string? total, string state, string difference)
    {
        decimal? invoiceTotal = total is null ? null : decimal.Parse(total, CultureInfo.InvariantCulture);
        var extraction = new InvoiceExtractionFake(new([
            new(1, "Produto A", null, false, 0.1m, []),
            new(2, "Produto B", null, false, 0.2m, [])], invoiceTotal, []));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, extraction.Calls);
        using var scope = factory.Services.CreateScope();
        Expense[] saved = await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.OrderBy(e => e.Id).ToArrayAsync();
        Assert.Equal(new[] { 0.1, 0.2 }, saved.Select(e => e.Amount));
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains($"Conferência de totais: {state}", report);
        Assert.Contains($"Diferença nota - soma elegível: {difference}", report);
        Assert.Contains("Diferença elegível - registrado: R$ 0,00", report);
        Assert.Contains("Total registrado confirmado: R$ 0,30", report);
    }

    [Fact]
    public async Task Photo_NoEligibleItemsDoesNotInvokePersistenceAndListsEveryRejection()
    {
        var extraction = new InvoiceExtractionFake(new([
            new(1, "Zero", null, false, 0m, []),
            new(2, "Negativo", null, false, -1m, []),
            new(3, "Campo inválido", null, false, 3m, [InvoiceItemIssue.InvalidFields])], 10m, []));
        var repository = new NoInvoiceWritesRepository();
        using var factory = new FinanceBotApiFactory(998877)
        {
            AdditionalServices = services =>
            {
                services.RemoveAll<IInvoiceExtractionService>();
                services.AddSingleton<IInvoiceExtractionService>(extraction);
                services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
                services.AddSingleton<IExpenseRepository>(repository);
            }
        };
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, repository.BatchCalls);
        string report = Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text;
        Assert.Contains("Nenhuma despesa foi salva", report);
        Assert.Contains("rejeitados: 3; despesas confirmadas: 0", report);
        foreach (string original in new[] { "Zero", "Negativo", "Campo inválido" }) Assert.Contains(original, report);
        Assert.Contains("total da linha deve ser positivo", report);
        Assert.Contains("campos da linha inválidos", report);
        Assert.Contains("Soma elegível extraída: R$ 0,00", report);
        Assert.Contains("Total registrado confirmado: R$ 0,00", report);
        Assert.DoesNotContain("ID ", report);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"items\":{},\"issues\":[]}")]
    [InlineData("{\"items\":[")]
    [InlineData("{\"items\":[],\"issues\":[1]}")]
    public async Task Photo_UnusableJsonOrRootPreventsAllWritesWithoutRepair(string json)
    {
        var provider = new InvoiceJsonHttp(json);
        using var factory = ParsedInvoiceFactory(provider);
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, provider.Calls);
        Assert.Contains("Nenhuma despesa foi salva", Assert.Single(factory.RecordingTelegramMessageHandler.SentMessages).Text);
        using var scope = factory.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.ToArrayAsync());
    }

    [Fact]
    public async Task Photo_MalformedRowsAreLocalAndInvalidGeneralTotalOnlyPreventsReconciliation()
    {
        const string json = """
            {"items":[
              {"originalDescription":"ARROZ","interpretedDescription":"Arroz","interpretationUncertain":false,"lineTotal":1.20,"issues":[]},
              false,
              {"originalDescription":"Total textual","interpretationUncertain":false,"lineTotal":"2.00","issues":[]},
              {"position":"errada","originalDescription":"Posição inválida","interpretationUncertain":false,"lineTotal":3,"issues":[]},
              {"originalDescription":7,"interpretationUncertain":false,"lineTotal":1,"issues":[]},
              {"originalDescription":"Valor arredondável","interpretationUncertain":false,"lineTotal":1.00000000000000000000000000001,"issues":[]},
              {"originalDescription":"Outro válido","interpretationUncertain":false,"lineTotal":2.30,"issues":[]}
            ],"invoiceTotal":"ilegível","issues":["Uma linha não recuperada."]}
            """;
        var provider = new InvoiceJsonHttp(json);
        using var factory = ParsedInvoiceFactory(provider);
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, provider.Calls);
        using var scope = factory.Services.CreateScope();
        Expense[] saved = await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.OrderBy(e => e.Id).ToArrayAsync();
        Assert.Equal(new[] { "Arroz", "Outro válido" }, saved.Select(e => e.Description));
        Assert.Equal(new[] { 1.2, 2.3 }, saved.Select(e => e.Amount));
        string report = string.Concat(factory.RecordingTelegramMessageHandler.SentMessages.Select(message => message.Text));
        Assert.Contains("rejeitados: 5; despesas confirmadas: 2", report);
        Assert.Contains("Conferência de totais: impossível", report);
        Assert.Contains("Total registrado confirmado: R$ 3,50", report);
        Assert.Contains("total da linha inválido", report);
        Assert.Contains("fração adicional de centavo", report);
        Assert.Contains("Uma linha não recuperada.", report);
    }

    [Fact]
    public async Task Photo_LongReportSendsEveryConfirmedAndRejectedItemOnceInOrderedUnicodeSafeParts()
    {
        var items = Enumerable.Range(1, 60).Select(n => new InvoiceExtractionItem(n, $"ORIG-{n:D3} " + new string('O', 120),
            $"ITEM-{n:D3} 🧾 <b>texto</b> /deletar 999 " + new string('x', 170), false, 1m, [])).ToList();
        items.AddRange(Enumerable.Range(61, 60).Select(n => new InvoiceExtractionItem(n, $"REJEITADO-{n:D3} 🧾 " + new string('r', 80), null, false, null, [])));
        var extraction = new InvoiceExtractionFake(new(items, 60m, ["Aviso final 🧾"]));
        using var factory = InvoiceFactory(extraction, new InvoicePhotoHttp());
        using HttpClient client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync("/telegram/webhook", InvoiceUpdate("Mercado"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var parts = factory.RecordingTelegramMessageHandler.SentMessages;
        Assert.True(parts.Count > 1);
        Assert.All(parts, part =>
        {
            Assert.InRange(part.Text.Length, 1, 4096);
            Assert.False(char.IsHighSurrogate(part.Text[^1]));
            Assert.False(char.IsLowSurrogate(part.Text[0]));
        });
        string report = string.Concat(parts.Select(part => part.Text));
        int last = -1;
        foreach (InvoiceExtractionItem item in items)
        {
            string marker = item.InterpretedDescription is null ? $"REJEITADO-{item.Position:D3}" : $"ITEM-{item.Position:D3}";
            int index = report.IndexOf(marker, StringComparison.Ordinal);
            Assert.True(index > last);
            Assert.Equal(index, report.LastIndexOf(marker, StringComparison.Ordinal));
            last = index;
        }
        using var scope = factory.Services.CreateScope();
        Assert.Equal(60, await scope.ServiceProvider.GetRequiredService<FinanceBotDbContext>().Expenses.CountAsync());
        Assert.Contains("<b>texto</b> /deletar 999", report);
        Assert.Contains("Aviso final 🧾", report);
        Assert.Equal(1, extraction.Calls);
    }

    private static FinanceBotApiFactory ParsedInvoiceFactory(InvoiceJsonHttp provider) => new(998877)
    {
        AdditionalServices = services =>
        {
            services.Configure<AiOptions>(options => options.ApiKey = "fake-invoice-key");
            services.RemoveAll<IInvoiceExtractionService>();
            services.AddHttpClient<IInvoiceExtractionService, GeminiInvoiceExtractionService>().ConfigurePrimaryHttpMessageHandler(() => provider);
            services.AddHttpClient<TelegramInvoicePhotoClient>().ConfigurePrimaryHttpMessageHandler(() => new InvoicePhotoHttp());
        }
    };

    private sealed class InvoiceJsonHttp(string json) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            string body = JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { role = "model", parts = new[] { new { text = json } } } } } });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class NoInvoiceWritesRepository : IExpenseRepository
    {
        public int BatchCalls { get; private set; }
        public Task<ExpenseBatchResult> AddBatchAsync(IReadOnlyList<Expense> expenses, CancellationToken cancellationToken)
        {
            BatchCalls++;
            throw new InvalidOperationException("An invoice with no eligible items must not write.");
        }
        public Task AddAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Expense>> ListByPeriodAsync(DateTime start, DateTime end, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<Expense?> FindByIdAsync(int id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(Expense expense, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
