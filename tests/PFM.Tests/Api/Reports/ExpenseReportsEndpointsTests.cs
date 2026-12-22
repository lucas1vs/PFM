using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.CreditCards;
using PFM.Application.Reports;
using PFM.Application.Transactions;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Reports;

/// <summary>
/// Relatórios de despesas (/api/v1/reports/expenses e /comparison) pela API real, com SQL Server real (Testcontainers)
/// e "hoje" fixo em 15/06/2026, para o mês atual (parcial) não depender do dia em que os testes rodam.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class ExpenseReportsEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/reports/expenses";
    private const string Comparison = "/api/v1/reports/expenses/comparison";
    private const string Transactions = "/api/v1/transactions";

    private static readonly Guid Alimentacao = GlobalId("Alimentação");
    private static readonly Guid Transporte = GlobalId("Transporte");
    private static readonly Guid Lazer = GlobalId("Lazer");
    private static readonly Guid Salario = GlobalId("Salário");

    private AuthApiFactory _factory = null!;
    private ApiSession _alice = null!;
    private Guid _bank;

    public async Task InitializeAsync()
    {
        TimeProvider clock = new Clock();
        _factory = new AuthApiFactory(database.ConnectionString, configureServices: services =>
        {
            services.AddScoped(p => ActivatorUtilities.CreateInstance<ExpenseReportService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<TransactionService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CreditCardService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CardPurchaseService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CardInvoiceService>(p, clock));
        });
        _alice = await LoggedInSessionAsync();
        _bank = await CreateSourceAsync(_alice, "Banco");
    }

    public Task DisposeAsync()
    {
        _alice.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // ---------- Evolução mensal ----------

    [Theory]
    [InlineData(3, "2026-04")]
    [InlineData(6, "2026-01")]
    [InlineData(12, "2025-07")]
    public async Task UltimosMeses_TerminamNoMesAtual_EMesSemMovimentoApareceZerado(int months, string first)
    {
        await ExpenseAsync(100m, "2026-05-10");

        var report = await HistoryAsync($"?months={months}");

        Assert.Equal((first, "2026-06", months), (report.From, report.To, report.Months.Count));
        Assert.Equal(100m, report.Total);
        Assert.All(report.Months.Where(m => m.Month != "2026-05"), m => Assert.Equal(0m, m.Amount));
        Assert.Equal(["2026-06"], report.Months.Where(m => m.IsPartial).Select(m => m.Month));
        Assert.All(report.Categories, c => Assert.Equal(months, c.Months.Count));
    }

    [Fact]
    public async Task ExemploDoPedido_VariacaoAbsolutaEPercentualMesAMes()
    {
        foreach (var (date, amount) in new[] { ("2026-01-10", 1000m), ("2026-02-10", 1000m), ("2026-03-10", 1000m), ("2026-04-10", 1200m) })
        {
            await ExpenseAsync(amount, date);
        }

        var report = await HistoryAsync("?from=2026-01&to=2026-04");

        Assert.Equal([1000m, 1000m, 1000m, 1200m], report.Months.Select(m => m.Amount));
        Assert.Null(report.Months[0].ChangeFromPrevious);
        Assert.Equal(new ExpenseChange(0m, 0m), report.Months[1].ChangeFromPrevious);
        Assert.Equal(new ExpenseChange(200m, 20m), report.Months[3].ChangeFromPrevious);
    }

    [Fact]
    public async Task Participacao_PorCategoria_NoPeriodoEEmCadaMes_ECategoriaSemDespesaFicaZerada()
    {
        await ExpenseAsync(300m, "2026-04-01", Alimentacao);
        await ExpenseAsync(100m, "2026-04-30", Transporte);
        await ExpenseAsync(100m, "2026-05-02", Transporte);

        var report = await HistoryAsync("?from=2026-04&to=2026-05");

        var food = Find(report, Alimentacao);
        var transport = Find(report, Transporte);
        Assert.Equal((300m, 60m), (food.Total, food.Share));
        Assert.Equal((200m, 40m), (transport.Total, transport.Share));
        Assert.Equal([75m, null], food.Months.Select(m => m.Share));
        Assert.Equal([25m, 100m], transport.Months.Select(m => m.Share));
        Assert.Equal((0m, null), (Find(report, Lazer).Total, Find(report, Lazer).Share));
    }

    [Fact]
    public async Task Subcategoria_SomaNaPrincipal_SemDuplicarOTotal_EOFiltroMostraSoAFamilia()
    {
        var market = await CreateCategoryAsync(_alice, "Mercado", Alimentacao);
        await ExpenseAsync(70m, "2026-05-01", market);
        await ExpenseAsync(30m, "2026-05-02", Alimentacao);
        await ExpenseAsync(500m, "2026-05-03", Transporte);

        var all = await HistoryAsync("?from=2026-05&to=2026-05");
        Assert.Equal(600m, all.Total);
        Assert.Equal(all.Total, all.Categories.Sum(c => c.Total));
        var food = Find(all, Alimentacao);
        Assert.Equal((100m, 30m), (food.Total, food.DirectTotal));
        Assert.Equal((market, 70m), (food.Children.Single().CategoryId, food.Children.Single().Total));

        var family = await HistoryAsync($"?from=2026-05&to=2026-05&categoryId={Alimentacao}");
        Assert.Equal((100m, Alimentacao), (family.Total, Assert.Single(family.Categories).CategoryId));

        var sub = await HistoryAsync($"?from=2026-05&to=2026-05&categoryId={market}");
        Assert.Equal((70m, market), (sub.Total, Assert.Single(sub.Categories).CategoryId));
    }

    [Fact]
    public async Task SoDespesaRealizada_SemReceitaPrevistoCanceladoTransferenciaNemAjuste()
    {
        var wallet = await CreateSourceAsync(_alice, "Carteira");
        await ExpenseAsync(80m, "2026-05-10");
        await CreateAsync(new { type = "Income", amount = 900m, date = "2026-05-10", sourceId = _bank, categoryId = Salario });
        await CreateAsync(new { type = "Expense", amount = 50m, date = "2026-05-10", sourceId = _bank, categoryId = Alimentacao, pending = true });
        var canceled = await CreateAsync(new { type = "Expense", amount = 60m, date = "2026-05-10", sourceId = _bank, categoryId = Alimentacao, pending = true });
        await PostAsync($"{Transactions}/{canceled}/cancel", new { }, HttpStatusCode.OK);
        await CreateAsync(new { type = "Transfer", amount = 500m, date = "2026-05-10", sourceId = _bank, destinationSourceId = wallet });
        await CreateAsync(new { type = "Adjustment", amount = -70m, date = "2026-05-10", sourceId = _bank });

        Assert.Equal(80m, (await HistoryAsync("?from=2026-05&to=2026-05")).Total);
    }

    [Fact]
    public async Task Estorno_AbateNoMesDele_ECategoriaSoComEstornoNaoTemParticipacao()
    {
        var expense = await ExpenseAsync(200m, "2026-04-20");
        await PostAsync($"{Transactions}/{expense}/reverse", new { date = "2026-05-02" }, HttpStatusCode.Created);
        await ExpenseAsync(50m, "2026-05-03", Transporte);

        var report = await HistoryAsync("?from=2026-04&to=2026-05");

        Assert.Equal([200m, -150m], report.Months.Select(m => m.Amount));
        Assert.Equal(new ExpenseChange(-350m, -175m), report.Months[1].ChangeFromPrevious);
        var food = Find(report, Alimentacao);
        Assert.Equal((0m, null), (food.Total, food.Share));
        Assert.Equal([200m, -200m], food.Months.Select(m => m.Amount));
        Assert.Equal([100m, null], food.Months.Select(m => m.Share));
        Assert.Equal(100m, Find(report, Transporte).Months[1].Share);
    }

    [Fact]
    public async Task Cartao_CompraParceladaContaInteiraNoMesDela_PagarFaturaNaoDuplica_EEstornoAbate()
    {
        var card = await IdAsync(await PostAsync("/api/v1/credit-cards", new { name = "Nubank", limit = 5000m, closingDay = 28, dueDay = 5 }, HttpStatusCode.Created));
        using var bought = await PostAsync($"/api/v1/credit-cards/{card}/purchases",
            new { description = "Geladeira", totalAmount = 900m, date = "2026-04-10", categoryId = Lazer, installments = 3 }, HttpStatusCode.Created);
        var purchase = (await bought.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("purchase").GetProperty("id").GetGuid();
        var invoices = await _alice.Client.GetFromJsonAsync<JsonElement>($"/api/v1/credit-cards/{card}/invoices");
        var invoice = invoices[0].GetProperty("id").GetGuid();
        await PostAsync($"/api/v1/credit-cards/{card}/invoices/{invoice}/payments", new { sourceId = _bank, amount = 300m, date = "2026-05-05" }, HttpStatusCode.Created);
        await PostAsync($"/api/v1/credit-cards/{card}/purchases/{purchase}/refunds", new { amount = 100m, date = "2026-06-01" }, HttpStatusCode.Created);

        var report = await HistoryAsync("?from=2026-04&to=2026-06");

        Assert.Equal([900m, 0m, -100m], report.Months.Select(m => m.Amount));
        Assert.Equal(800m, Find(report, Lazer).Total);
    }

    [Fact]
    public async Task CadaMes_BateComOResumoMensal()
    {
        await ExpenseAsync(10.55m, "2026-03-31");
        await ExpenseAsync(20.45m, "2026-04-01", Lazer);
        await ExpenseAsync(5m, "2026-04-30");

        var report = await HistoryAsync("?from=2026-03&to=2026-04");

        foreach (var month in report.Months)
        {
            var parts = month.Month.Split('-');
            var summary = await _alice.Client.GetFromJsonAsync<JsonElement>(
                $"/api/v1/reports/monthly-summary?year={parts[0]}&month={int.Parse(parts[1])}");
            Assert.Equal(summary.GetProperty("realized").GetProperty("expenses").GetDecimal(), month.Amount);
        }
    }

    // ---------- Indicadores ----------

    [Fact]
    public async Task Indicadores_UsamSoMesesTerminados_InclusiveOsZerados()
    {
        await ExpenseAsync(100m, "2026-02-10");
        await ExpenseAsync(300m, "2026-04-10");
        await ExpenseAsync(200m, "2026-05-10");
        await ExpenseAsync(9999m, "2026-06-01"); // mês atual: aparece na série, não nos indicadores

        var report = await HistoryAsync("?from=2026-02&to=2026-06");

        var indicators = report.Indicators;
        Assert.Equal((4, 3, 150m), (indicators.CompletedMonths, indicators.MonthsWithExpenses, indicators.MonthlyAverage));
        Assert.Equal(new MonthAmount("2026-04", 300m), indicators.Highest);
        Assert.Equal(new MonthAmount("2026-03", 0m), indicators.Lowest);
        Assert.Equal(new ExpenseTrend(TrendDirection.Increase, 50m, 250m), indicators.Trend);
        Assert.Equal(10599m, report.Total);
    }

    [Fact]
    public async Task Tendencia_ReducaoComMesDoMeioDeFora_EstavelSemMovimento_ESemMesTerminadoNula()
    {
        await ExpenseAsync(300m, "2026-03-10");
        await ExpenseAsync(5000m, "2026-04-10");
        await ExpenseAsync(100m, "2026-05-10");

        Assert.Equal(new ExpenseTrend(TrendDirection.Decrease, 300m, 100m), (await HistoryAsync("?from=2026-03&to=2026-05")).Indicators.Trend);
        Assert.Equal(TrendDirection.Stable, (await HistoryAsync("?from=2025-01&to=2025-04")).Indicators.Trend!.Direction);
        Assert.Null((await HistoryAsync("?from=2026-05&to=2026-05")).Indicators.Trend);
        Assert.Equal(new ExpenseIndicators(0, 0, null, null, null, null), (await HistoryAsync("?months=1")).Indicators);
    }

    // ---------- Comparação ----------

    [Fact]
    public async Task SemParametros_ComparaMesAtualComAnterior_EAvisaQueADuracaoEhDiferente()
    {
        await ExpenseAsync(100m, "2026-05-10");
        await ExpenseAsync(40m, "2026-06-10");

        var result = await CompareAsync("");

        Assert.Equal(("2026-06", "2026-06", true, 40m), (result.Period.From, result.Period.To, result.Period.IsPartial, result.Period.Total));
        Assert.Equal(("2026-05", "2026-05", false, 100m), (result.Base.From, result.Base.To, result.Base.IsPartial, result.Base.Total));
        Assert.False(result.SameDuration);
        Assert.Equal(new ExpenseChange(-60m, -60m), result.Change);
    }

    [Fact]
    public async Task MesContraMes_VariacaoPorCategoria_MaiorAumentoEMaiorReducao()
    {
        var market = await CreateCategoryAsync(_alice, "Mercado", Alimentacao);
        await ExpenseAsync(1000m, "2026-01-10", market);
        await ExpenseAsync(400m, "2026-01-11", Transporte);
        await ExpenseAsync(1200m, "2026-04-10", market);
        await ExpenseAsync(100m, "2026-04-11", Transporte);
        await ExpenseAsync(50m, "2026-04-12", Lazer);

        var result = await CompareAsync("?from=2026-04&to=2026-04&baseFrom=2026-01&baseTo=2026-01");

        Assert.True(result.SameDuration);
        Assert.Equal(new ExpenseChange(-50m, -3.57m), result.Change);
        Assert.Equal((Alimentacao, new ExpenseChange(200m, 20m)), (result.LargestIncrease!.CategoryId, result.LargestIncrease.Change));
        Assert.Equal((Transporte, new ExpenseChange(-300m, -75m)), (result.LargestDecrease!.CategoryId, result.LargestDecrease.Change));
        Assert.Equal(new ExpenseChange(50m, null), result.Categories.Single(c => c.CategoryId == Lazer).Change); // base zero: sem percentual
        var food = result.Categories.Single(c => c.CategoryId == Alimentacao);
        Assert.Equal((1000m, 1200m, market), (food.BaseAmount, food.Amount, Assert.Single(food.Children).CategoryId));
        Assert.Equal(result.Period.Total, result.Categories.Sum(c => c.Amount));
    }

    [Fact]
    public async Task MesmoMesEmAnosDiferentes_ETrimestres()
    {
        await ExpenseAsync(100m, "2025-03-05");
        await ExpenseAsync(150m, "2026-03-05");
        await ExpenseAsync(450m, "2026-05-05");

        var years = await CompareAsync("?from=2026-03&to=2026-03&baseFrom=2025-03&baseTo=2025-03");
        Assert.Equal(new ExpenseChange(50m, 50m), years.Change);

        // Sem base: o período anterior do mesmo tamanho. Aqui, fevereiro a março contra abril a maio.
        var previous = await CompareAsync("?from=2026-04&to=2026-05");
        Assert.Equal(("2026-02", "2026-03", true), (previous.Base.From, previous.Base.To, previous.SameDuration));

        var quarters = await CompareAsync("?from=2025-04&to=2025-06&baseFrom=2025-01&baseTo=2025-03");
        Assert.Equal((3, 3, true), (quarters.Period.Months, quarters.Base.Months, quarters.SameDuration));
        Assert.Equal(new ExpenseChange(-100m, -100m), quarters.Change);
    }

    [Fact]
    public async Task DuracoesDiferentes_FicamExplicitas_ComMediaMensal()
    {
        await ExpenseAsync(300m, "2026-03-05");
        await ExpenseAsync(200m, "2026-05-05");

        var result = await CompareAsync("?from=2026-05&to=2026-05&baseFrom=2026-02&baseTo=2026-04");

        Assert.False(result.SameDuration);
        Assert.Equal((1, 3), (result.Period.Months, result.Base.Months));
        Assert.Equal((200m, 100m), (result.Period.MonthlyAverage, result.Base.MonthlyAverage));
        Assert.Equal(new ExpenseChange(-100m, -33.33m), result.Change);
        Assert.Equal(new ExpenseChange(100m, 100m), result.MonthlyAverageChange);
    }

    [Fact]
    public async Task SemMovimento_NaoHaMaiorAumentoNemReducao()
    {
        var result = await CompareAsync("?from=2025-02&to=2025-02");

        Assert.Equal(new ExpenseChange(0m, null), result.Change);
        Assert.Null(result.LargestIncrease);
        Assert.Null(result.LargestDecrease);
    }

    // ---------- Validação, isolamento e leitura ----------

    [Theory]
    [InlineData("", "Months")]
    [InlineData("?months=0", "Months")]
    [InlineData("?months=61", "Months")]
    [InlineData("?months=3&from=2026-01&to=2026-02", "Months")]
    [InlineData("?from=2026-01", "To")]
    [InlineData("?from=2026-1&to=2026-02", "From")]
    [InlineData("?from=2026-13&to=2026-02", "From")]
    [InlineData("?from=2026-03&to=2026-02", "To")]
    [InlineData("?from=2998-01&to=2999-01", "To")]
    [InlineData("?from=0001-01&to=0001-02", "From")]
    [InlineData("?from=2020-01&to=2026-01", "To")]
    [InlineData("?months=3&categoryId=00000000-0000-0000-0000-000000000000", "CategoryId")]
    public async Task PeriodoInvalido_Da400NoCampo(string query, string field) =>
        await AssertInvalidAsync(Route + query, field);

    [Theory]
    [InlineData("?from=2026-01", "To")]
    [InlineData("?from=0001-01&to=0001-01", "From")]
    [InlineData("?baseFrom=2026-02&baseTo=2026-01", "BaseTo")]
    [InlineData("?baseTo=2026-01", "BaseFrom")]
    public async Task ComparacaoInvalida_Da400NoCampo(string query, string field) =>
        await AssertInvalidAsync(Comparison + query, field);

    [Fact]
    public async Task OutroUsuario_NaoVeNada_ECategoriaAlheiaDa404_EDeReceitaDa422()
    {
        var pets = await CreateCategoryAsync(_alice, "Pets");
        await ExpenseAsync(77m, "2026-05-10", pets);
        using var bob = await LoggedInSessionAsync();

        var report = await HistoryAsync("?from=2026-05&to=2026-05", bob);
        Assert.Equal(0m, report.Total);
        Assert.DoesNotContain(report.Categories, c => c.CategoryId == pets);
        var comparison = await CompareAsync("?from=2026-05&to=2026-05", bob);
        Assert.Equal(0m, comparison.Period.Total);
        Assert.DoesNotContain(comparison.Categories, c => c.CategoryId == pets);

        using var hidden = await bob.Client.GetAsync($"{Route}?months=3&categoryId={pets}");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var income = await bob.Client.GetAsync($"{Route}?months=3&categoryId={Salario}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, income.StatusCode);
    }

    [Theory]
    [InlineData(Route + "?months=3")]
    [InlineData(Comparison)]
    public async Task SemLogin_Da401(string url)
    {
        using var anonymous = _factory.CreateSession();
        using var response = await anonymous.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task CategoriaArquivada_SoApareceComMovimentoNoPeriodo()
    {
        var pets = await CreateCategoryAsync(_alice, "Pets");
        await ExpenseAsync(10m, "2026-04-10", pets);
        await PostAsync($"/api/v1/categories/{pets}/archive", new { }, HttpStatusCode.NoContent);

        Assert.True(Find(await HistoryAsync("?from=2026-04&to=2026-04"), pets).IsArchived);
        Assert.DoesNotContain((await HistoryAsync("?from=2026-05&to=2026-05")).Categories, c => c.CategoryId == pets);
        // Na comparação, basta ter movimento em um dos dois períodos.
        Assert.Contains((await CompareAsync("?from=2026-05&to=2026-05")).Categories, c => c.CategoryId == pets);
    }

    [Fact]
    public async Task DozeMeses_QuatroConsultasAgrupadas_SemNMaisUm_ESemGravar()
    {
        using var factory = new AuthApiFactory(database.ConnectionString, settings: new Dictionary<string, string?>
        {
            ["Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore.Database.Command"] = "Information",
        });
        using var session = factory.CreateSession();
        await session.RegisterAndLoginAsync();
        var before = factory.Logs.RenderAll().Count;

        await HistoryAsync("?months=12", session);

        var commands = factory.Logs.RenderAll().Skip(before)
            .Where(l => l.Contains("Executed DbCommand", StringComparison.Ordinal) && !l.Contains("[AspNet", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, commands.Count);
        Assert.All(commands, c => Assert.Contains("[UserId]", c, StringComparison.Ordinal));
        Assert.Equal(3, commands.Count(c => c.Contains("GROUP BY", StringComparison.Ordinal) && c.Contains("SUM(", StringComparison.Ordinal)));
        Assert.DoesNotContain(commands, c => c.Contains("INSERT", StringComparison.Ordinal) || c.Contains("UPDATE [", StringComparison.Ordinal));
    }

    // ---------- Apoio ----------

    private Task<Guid> ExpenseAsync(decimal amount, string date, Guid? categoryId = null) =>
        CreateAsync(new { type = "Expense", amount, date, sourceId = _bank, categoryId = categoryId ?? Alimentacao });

    private async Task<Guid> CreateAsync(object body) => await IdAsync(await PostAsync(Transactions, body, HttpStatusCode.Created));

    private async Task<HttpResponseMessage> PostAsync(string url, object body, HttpStatusCode expected)
    {
        var response = await _alice.Client.PostAsJsonAsync(url, body);
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return response;
    }

    private static async Task<Guid> IdAsync(HttpResponseMessage response)
    {
        using (response)
        {
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
    }

    private Task<ExpenseHistoryResponse> HistoryAsync(string query, ApiSession? session = null) =>
        ReadAsync<ExpenseHistoryResponse>(Route + query, session);

    private Task<ExpenseComparisonResponse> CompareAsync(string query, ApiSession? session = null) =>
        ReadAsync<ExpenseComparisonResponse>(Comparison + query, session);

    private async Task<T> ReadAsync<T>(string url, ApiSession? session)
    {
        using var response = await (session ?? _alice).Client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    private async Task AssertInvalidAsync(string url, string field)
    {
        using var response = await _alice.Client.GetAsync(url);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, body.ToString());
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), body.ToString());
    }

    private static CategoryExpenseHistory Find(ExpenseHistoryResponse report, Guid id) => report.Categories.Single(c => c.CategoryId == id);

    private static Guid GlobalId(string name) => GlobalCategorySeed.Categories.Single(c => c.Name == name).Id;

    private async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private static async Task<Guid> CreateSourceAsync(ApiSession session, string name) =>
        await IdAsync(await session.Client.PostAsJsonAsync("/api/v1/financial-sources", new { name, type = "BankAccount" }));

    private static async Task<Guid> CreateCategoryAsync(ApiSession session, string name, Guid? parentId = null) =>
        await IdAsync(await session.Client.PostAsJsonAsync("/api/v1/categories",
            parentId is null ? new { name, kind = "Expense" } : (object)new { name, parentId }));

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
