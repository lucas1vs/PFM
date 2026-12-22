using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.Application.Budgets;
using PFM.Domain.Budgets;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Planning;

/// <summary>Orçamento mensal pela API: renda, limites, consumo, fechamento e isolamento. Hoje é 15/06/2026.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class BudgetsEndpointsTests(SqlServerFixture database) : PlanningApiTest(database)
{
    private const string June = "2026-06";

    // ---------- Limites e consumo ----------

    [Fact]
    public async Task PercentualEFixo_LimiteRealizadoRestanteESituacao()
    {
        await IncomeAsync(5000m, D(2026, 6, 5));
        await ExpenseAsync(1200m, D(2026, 6, 6), Alimentacao);
        await ExpenseAsync(300m, D(2026, 6, 7), Lazer);
        await ExpenseAsync(70m, D(2026, 6, 8), GlobalId("Saúde"));

        var budget = await SetAsync(June, Percent(Alimentacao, 30m), Fixed(Lazer, 300m), Percent(Moradia, 40m));

        Assert.Equal((5000m, 5000m, false), (budget.Income.Considered, budget.Income.Confirmed, budget.Income.IsFixed));
        var food = Item(budget, Alimentacao);
        Assert.Equal((1500m, 1200m, 300m, 80m, BudgetStatus.Warning), (food.Limit, food.Realized, food.Remaining, food.ConsumedPercent, food.Status));
        Assert.Equal((300m, 100m, BudgetStatus.Reached), (Item(budget, Lazer).Limit, Item(budget, Lazer).ConsumedPercent, Item(budget, Lazer).Status));
        Assert.Equal((2000m, 0m, BudgetStatus.WithinLimit), (Item(budget, Moradia).Limit, Item(budget, Moradia).ConsumedPercent, Item(budget, Moradia).Status));
        Assert.Equal(new BudgetTotals(70m, 30m, 3800m, 1500m, 70m), budget.Totals);
        Assert.Equal(await ExpensesAsync(2026, 6), budget.Totals.Realized + budget.Totals.RealizedWithoutBudget);

        await ExpenseAsync(0.01m, D(2026, 6, 9), Lazer); // passar do limite nunca bloqueia
        Assert.Equal((BudgetStatus.Exceeded, -0.01m), (Item(await GetAsync(June), Lazer).Status, Item(await GetAsync(June), Lazer).Remaining));
    }

    [Fact]
    public async Task Renda_SoReceitaConfirmadaDoMes_ComEstornoAbatido_ESemBeneficios()
    {
        var wallet = await CreateSourceAsync(Alice, "Carteira");
        var meal = await CreateSourceAsync(Alice, "VR", "MealVoucher");
        await IncomeAsync(3000m, D(2026, 6, 5));
        await IncomeAsync(200m, D(2026, 6, 6), wallet);
        await IncomeAsync(800m, D(2026, 6, 1), meal);
        await IncomeAsync(999m, D(2026, 5, 31));
        await EntryAsync("Income", 700m, D(2026, 6, 25), pending: true);
        await ReverseAsync(await IncomeAsync(500m, D(2026, 6, 7)));
        await AssertStatusAsync(await PostAsync(Transactions, new { type = "Transfer", amount = 50m, date = D(2026, 6, 8), sourceId = Bank, destinationSourceId = wallet }), HttpStatusCode.Created);
        await AssertStatusAsync(await PostAsync(Transactions, new { type = "Adjustment", amount = 1000m, date = D(2026, 6, 8), sourceId = Bank }), HttpStatusCode.Created);
        await ExpenseAsync(60m, D(2026, 6, 9), Alimentacao, meal);
        await ExpenseAsync(40m, D(2026, 6, 9), Alimentacao);

        var budget = await SetAsync(June, Percent(Alimentacao, 10m));

        Assert.Equal((3200m, 800m), (budget.Income.Confirmed, budget.Income.Benefits));
        Assert.Equal(3200m, budget.Income.Sources.Where(s => !s.IsBenefit).Sum(s => s.Amount));
        Assert.Equal(("VR", 800m), budget.Income.Sources.Where(s => s.IsBenefit).Select(s => (s.Name, s.Amount)).Single());
        var food = Item(budget, Alimentacao);
        Assert.Equal((320m, 100m, 60m), (food.Limit, food.Realized, food.RealizedWithBenefits));
    }

    [Fact]
    public async Task PrincipalIncluiSubcategorias_EAsDuasJuntasSaoRecusadas()
    {
        var market = await CreateCategoryAsync(Alice, "Mercado", Alimentacao);
        await ExpenseAsync(30m, D(2026, 6, 1), market);
        await ExpenseAsync(20m, D(2026, 6, 1), Alimentacao);

        Assert.Equal(50m, Item(await SetAsync(June, Fixed(Alimentacao, 100m)), Alimentacao).Realized);
        await AssertRuleAsync(await PutAsync(June, Fixed(Alimentacao, 100m), Fixed(market, 10m)),
            "\"Mercado\" já está dentro do limite da categoria principal dela. Use um dos dois.");
        Assert.Equal((30m, 20m), ((await SetAsync(June, Fixed(market, 40m))).Totals.Realized, (await GetAsync(June)).Totals.RealizedWithoutBudget));
    }

    [Fact]
    public async Task PrevistoEParcelaEmAberto_AParte_CompraNoCartaoNoMesDela_EPagarAFaturaNaoConta()
    {
        await EntryAsync("Expense", 25m, D(2026, 6, 28), Lazer, pending: true);
        var plan = await ReadAsync<JsonElement>(await PostAsync(Plans, new
        {
            description = "TV", totalAmount = 300m, installments = 3, firstDueDate = D(2026, 6, 20), categoryId = Lazer, sourceId = Bank,
        }), HttpStatusCode.Created);
        var card = (await ReadAsync<JsonElement>(await PostAsync("/api/v1/credit-cards", new { name = "Nubank", limit = 1000m, closingDay = 25, dueDay = 5 }), HttpStatusCode.Created))
            .GetProperty("id").GetGuid();
        await AssertStatusAsync(await PostAsync($"/api/v1/credit-cards/{card}/purchases",
            new { description = "Jogo", totalAmount = 120m, date = D(2026, 6, 10), categoryId = Lazer, installments = 3 }), HttpStatusCode.Created);

        var item = Item(await SetAsync(June, Fixed(Lazer, 1000m)), Lazer);
        Assert.Equal((120m, 25m, 100m), (item.Realized, item.Pending, item.InstallmentsDue));

        var invoice = (await GetAsync<JsonElement>($"/api/v1/credit-cards/{card}/invoices")).EnumerateArray().First().GetProperty("id").GetGuid();
        await AssertStatusAsync(await PostAsync($"/api/v1/credit-cards/{card}/invoices/{invoice}/payments", new { sourceId = Bank, amount = 40m }), HttpStatusCode.Created);
        await AssertStatusAsync(await PostAsync($"{Plans}/{plan.GetProperty("plan").GetProperty("id").GetGuid()}/installments/1/pay"), HttpStatusCode.Created);

        item = Item(await GetAsync(June), Lazer);
        Assert.Equal((220m, 25m, 0m), (item.Realized, item.Pending, item.InstallmentsDue));
    }

    [Fact]
    public async Task SemRenda_PercentualFicaSemLimite_EFixoContinuaValendo()
    {
        await ExpenseAsync(10m, D(2026, 6, 1), Alimentacao);

        var budget = await SetAsync(June, Percent(Alimentacao, 50m), Fixed(Lazer, 10m));

        Assert.Equal((0m, null, BudgetStatus.NoIncome),
            (Item(budget, Alimentacao).Limit, Item(budget, Alimentacao).ConsumedPercent, Item(budget, Alimentacao).Status));
        Assert.Equal((10m, BudgetStatus.WithinLimit), (Item(budget, Lazer).Limit, Item(budget, Lazer).Status));
    }

    [Theory]
    [InlineData("""{}""", "Items")]
    [InlineData("""{"items":[{"categoryId":"$A","percent":60},{"categoryId":"$B","percent":40.01}]}""", "Items")]
    [InlineData("""{"items":[{"categoryId":"$A","percent":10},{"categoryId":"$A","amount":10}]}""", "Items")]
    [InlineData("""{"items":[{"categoryId":"$A","percent":10,"amount":10}]}""", "Items[0].Percent")]
    [InlineData("""{"items":[{"categoryId":"$A"}]}""", "Items[0].Percent")]
    [InlineData("""{"items":[{"categoryId":"$A","percent":0}]}""", "Items[0].Percent")]
    [InlineData("""{"items":[{"categoryId":"$A","percent":100.01}]}""", "Items[0].Percent")]
    [InlineData("""{"items":[{"categoryId":"$A","percent":10.001}]}""", "Items[0].Percent")]
    [InlineData("""{"items":[{"categoryId":"$A","amount":-1}]}""", "Items[0].Amount")]
    [InlineData("""{"items":[{"percent":10}]}""", "Items[0].CategoryId")]
    public async Task Definir_DadosInvalidos_400NoCampo(string json, string field)
    {
        json = json.Replace("$A", Alimentacao.ToString(), StringComparison.Ordinal).Replace("$B", Lazer.ToString(), StringComparison.Ordinal);
        await AssertFieldAsync(await Alice.Client.PutAsync($"{Budgets}/{June}", new StringContent(json, System.Text.Encoding.UTF8, "application/json")), field);
    }

    [Fact]
    public async Task MesesECategoriasInvalidos_EConsultaSemOrcamentoNaoCriaNada()
    {
        await AssertStatusAsync(await Alice.Client.GetAsync($"{Budgets}/{June}"), HttpStatusCode.NotFound);
        await AssertStatusAsync(await Alice.Client.GetAsync($"{Budgets}/{June}"), HttpStatusCode.NotFound);
        foreach (var month in new[] { "2026-13", "junho", "1999-12", "2026-6" })
        {
            await AssertFieldAsync(await Alice.Client.GetAsync($"{Budgets}/{month}"), "Month");
        }

        await AssertStatusAsync(await PutAsync("2027-07", Fixed(Lazer, 1m)), HttpStatusCode.UnprocessableEntity);
        await SetAsync("2027-06", Fixed(Lazer, 1m));
        await AssertRuleAsync(await PutAsync(June, Fixed(Salario, 1m)), "O orçamento exige uma categoria de despesa.");
        await AssertStatusAsync(await PutAsync(June, Fixed(Guid.NewGuid(), 1m)), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CategoriaArquivada_ContinuaNoOrcamento_MasNaoEntraEmUmNovo()
    {
        var course = await CreateCategoryAsync(Alice, "Curso");
        await SetAsync(June, Fixed(course, 100m), Fixed(Lazer, 50m));
        await AssertStatusAsync(await PostAsync($"/api/v1/categories/{course}/archive"), HttpStatusCode.NoContent);

        Assert.Equal(120m, Item(await SetAsync(June, Fixed(course, 120m)), course).Limit);
        await AssertStatusAsync(await PutAsync("2026-07", Fixed(course, 100m)), HttpStatusCode.UnprocessableEntity);
    }

    // ---------- Renda fixada, fechamento e cópia ----------

    [Fact]
    public async Task FixarRenda_PreservaOLimite_ELiberarVoltaARecalcular()
    {
        await SetAsync(June, Percent(Lazer, 10m));
        await AssertRuleAsync(await ActAsync(June, "fix-income"), "Não há renda confirmada no mês para fixar.");
        await IncomeAsync(1000m, D(2026, 6, 1));
        Assert.True((await DoAsync(June, "fix-income")).Income.IsFixed);
        await IncomeAsync(500m, D(2026, 6, 2));

        var preserved = await GetAsync(June);
        Assert.Equal((1000m, 1500m, 100m), (preserved.Income.Considered, preserved.Income.Confirmed, Item(preserved, Lazer).Limit));
        await AssertRuleAsync(await ActAsync(June, "fix-income"), "A renda do mês já está fixada.");
        Assert.Equal(150m, Item(await DoAsync(June, "release-income"), Lazer).Limit);
        await AssertRuleAsync(await ActAsync(June, "release-income"), "A renda do mês não está fixada.");
    }

    [Fact]
    public async Task Fechamento_SoPorAcao_CongelaRendaELimites_EReabrirPreservaOHistorico()
    {
        await IncomeAsync(1000m, D(2026, 6, 1));
        await SetAsync(June, Percent(Lazer, 10m));
        await AssertStatusAsync(await ActAsync(June, "close"), HttpStatusCode.UnprocessableEntity); // o mês não terminou

        // O mês termina e nada congela: lançamento retroativo ainda muda renda e limite.
        Clock.Set(2026, 7, 5);
        await IncomeAsync(1000m, D(2026, 6, 30));
        Assert.Equal((false, 200m), ((await GetAsync(June)).IsClosed, Item(await GetAsync(June), Lazer).Limit));

        var closed = await DoAsync(June, "close");
        Assert.Equal((true, 2000m, 200m), (closed.IsClosed, closed.Income.Considered, Item(closed, Lazer).Limit));

        await IncomeAsync(3000m, D(2026, 6, 29));
        await ExpenseAsync(50m, D(2026, 6, 29), Lazer);
        var frozen = await GetAsync(June);
        Assert.Equal((2000m, 5000m, 200m, 50m), (frozen.Income.Considered, frozen.Income.Confirmed, Item(frozen, Lazer).Limit, Item(frozen, Lazer).Realized));
        const string message = "O orçamento do mês está fechado. Reabra antes de alterar.";
        await AssertRuleAsync(await PutAsync(June, Fixed(Lazer, 1m)), message);
        await AssertRuleAsync(await ActAsync(June, "fix-income"), message);
        await AssertRuleAsync(await ActAsync(June, "close"), message);

        Assert.Equal(500m, Item(await DoAsync(June, "reopen"), Lazer).Limit);
        await AssertRuleAsync(await ActAsync(June, "reopen"), "O orçamento do mês não está fechado.");
        await SetAsync(June, Percent(Lazer, 20m));
        Clock.Set(2026, 7, 6);
        await DoAsync(June, "close");

        var history = await GetAsync<List<BudgetClosureResponse>>($"{Budgets}/{June}/closures");
        Assert.Equal([5000m, 2000m], history.Select(c => c.Income));
        Assert.Equal([false, true], history.Select(c => c.ReopenedAt is not null));
        Assert.Equal([1000m, 200m], history.Select(c => c.Items.Single().Limit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RendaFixa_EADataDela_EmCadaSituacaoDoMes(bool fixedByUser)
    {
        await IncomeAsync(1000m, D(2026, 6, 1));
        await SetAsync(June, Percent(Lazer, 10m));
        AssertIncome(await GetAsync(June), considered: 1000m, fixedAt: null);

        DateTimeOffset? manual = null;
        if (fixedByUser)
        {
            manual = Clock.GetUtcNow();
            AssertIncome(await DoAsync(June, "fix-income"), 1000m, manual);
        }

        // O mês termina, ainda aberto: só a fixação do usuário conta, na data dela.
        Clock.Set(2026, 7, 5);
        AssertIncome(await GetAsync(June), 1000m, manual);

        // Fechado: a renda está congelada nos dois casos, desde o fechamento.
        var closedAt = Clock.GetUtcNow();
        AssertIncome(await DoAsync(June, "close"), 1000m, closedAt);
        Clock.Set(2026, 7, 6);
        await IncomeAsync(500m, D(2026, 6, 30));
        var closed = await GetAsync(June);
        AssertIncome(closed, 1000m, closedAt);
        Assert.Equal(closedAt, closed.ClosedAt);

        // Reaberto: volta ao que era antes de fechar.
        AssertIncome(await DoAsync(June, "reopen"), fixedByUser ? 1000m : 1500m, manual);
    }

    [Fact]
    public async Task Copiar_LevaOsLimites_PulaArquivada_ENaoSobrescreve()
    {
        var course = await CreateCategoryAsync(Alice, "Curso");
        await SetAsync(June, Percent(Lazer, 10m), Fixed(course, 100m));
        await AssertStatusAsync(await PostAsync($"/api/v1/categories/{course}/archive"), HttpStatusCode.NoContent);

        var copy = await ReadAsync<CopyBudgetResponse>(await ActAsync("2026-07", "copy"), HttpStatusCode.Created);

        Assert.Equal(["Curso"], copy.SkippedCategories);
        Assert.Equal((Lazer, 10m), (copy.Budget.Items.Single().CategoryId, copy.Budget.Items.Single().Percent));
        Assert.Equal(2, (await GetAsync(June)).Items.Count);
        await AssertRuleAsync(await ActAsync("2026-07", "copy"), "O mês já tem orçamento. Altere os limites dele.");
        await AssertStatusAsync(await ActAsync("2026-09", "copy"), HttpStatusCode.NotFound); // agosto não tem
        await AssertStatusAsync(await PostAsync($"{Budgets}/2026-09/copy", new { from = June }), HttpStatusCode.Created);
    }

    // ---------- Segurança e concorrência ----------

    [Fact]
    public async Task OutroUsuario_NaoVeNemAltera_ECadaUmTemOProprioMes()
    {
        var mine = await CreateCategoryAsync(Alice, "Minha");
        await IncomeAsync(1000m, D(2026, 6, 1));
        await SetAsync(June, Percent(mine, 10m));
        using var bob = await LoggedInSessionAsync();

        await AssertStatusAsync(await bob.Client.GetAsync($"{Budgets}/{June}"), HttpStatusCode.NotFound);
        await AssertStatusAsync(await bob.Client.GetAsync($"{Budgets}/{June}/closures"), HttpStatusCode.NotFound);
        foreach (var action in new[] { "fix-income", "release-income", "close", "reopen" })
        {
            await AssertStatusAsync(await bob.Client.PostAsJsonAsync($"{Budgets}/{June}/{action}", new { }), HttpStatusCode.NotFound);
        }

        await AssertStatusAsync(await bob.Client.PostAsJsonAsync($"{Budgets}/2026-07/copy", new { }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await bob.Client.PutAsJsonAsync($"{Budgets}/{June}", new { items = new[] { Percent(mine, 5m) } }), HttpStatusCode.NotFound);
        var own = await ReadAsync<BudgetResponse>(await bob.Client.PutAsJsonAsync($"{Budgets}/{June}", new { items = new[] { Percent(Lazer, 5m) } }), HttpStatusCode.OK);
        Assert.Equal(0m, own.Income.Confirmed);
        Assert.Equal(mine, (await GetAsync(June)).Items.Single().CategoryId);

        using var anonymous = CreateAnonymousSession();
        await AssertStatusAsync(await anonymous.Client.GetAsync($"{Budgets}/{June}"), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AlteracoesSimultaneas_UmaPassaEAOutraDa409()
    {
        await AssertOneWinsAsync(() => PutAsync("2026-05", Fixed(Lazer, 1m)), () => PutAsync("2026-05", Fixed(Lazer, 2m))); // criação
        await AssertOneWinsAsync(() => PutAsync("2026-05", Fixed(Lazer, 3m)), () => PutAsync("2026-05", Fixed(Moradia, 4m)));
        await AssertOneWinsAsync(() => ActAsync("2026-05", "close"), () => PutAsync("2026-05", Fixed(Lazer, 5m)));

        Assert.Single((await GetAsync("2026-05")).Items);
    }

    [Fact]
    public async Task FecharDuasVezesAoMesmoTempo_SoUmFechamentoEmVigor()
    {
        await SetAsync("2026-05", Fixed(Lazer, 1m));
        await AssertOneWinsAsync(() => ActAsync("2026-05", "close"), () => ActAsync("2026-05", "close"));
        Assert.Single(await GetAsync<List<BudgetClosureResponse>>($"{Budgets}/2026-05/closures"));
    }

    // ---------- Apoio ----------

    private static void AssertIncome(BudgetResponse budget, decimal considered, DateTimeOffset? fixedAt) =>
        Assert.Equal((considered, fixedAt is not null, fixedAt), (budget.Income.Considered, budget.Income.IsFixed, budget.Income.FixedAt));

    private static object Percent(Guid categoryId, decimal percent) => new { categoryId, percent };

    private static object Fixed(Guid categoryId, decimal amount) => new { categoryId, amount };

    private Task<HttpResponseMessage> PutAsync(string month, params object[] items) => Alice.Client.PutAsJsonAsync($"{Budgets}/{month}", new { items });

    private async Task<BudgetResponse> SetAsync(string month, params object[] items) =>
        await ReadAsync<BudgetResponse>(await PutAsync(month, items), HttpStatusCode.OK);

    private Task<BudgetResponse> GetAsync(string month) => GetAsync<BudgetResponse>($"{Budgets}/{month}");

    private Task<HttpResponseMessage> ActAsync(string month, string action) => PostAsync($"{Budgets}/{month}/{action}");

    private async Task<BudgetResponse> DoAsync(string month, string action) => await ReadAsync<BudgetResponse>(await ActAsync(month, action), HttpStatusCode.OK);

    private static BudgetItemResponse Item(BudgetResponse budget, Guid categoryId) => budget.Items.Single(i => i.CategoryId == categoryId);
}
