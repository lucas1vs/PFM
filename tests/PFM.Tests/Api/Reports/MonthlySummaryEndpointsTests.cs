using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PFM.Application.Reports;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Reports;

/// <summary>Resumo mensal (/api/v1/reports/monthly-summary) pela API real, com SQL Server real (Testcontainers).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MonthlySummaryEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/reports/monthly-summary";
    private const string Transactions = "/api/v1/transactions";
    private const string Categories = "/api/v1/categories";

    private static readonly Guid Alimentacao = GlobalId("Alimentação");
    private static readonly Guid Moradia = GlobalId("Moradia");
    private static readonly Guid Salario = GlobalId("Salário");

    private AuthApiFactory _factory = null!;
    private ApiSession _alice = null!;
    private Guid _bank;
    private Guid _wallet;

    public async Task InitializeAsync()
    {
        _factory = new AuthApiFactory(database.ConnectionString);
        _alice = await LoggedInSessionAsync();
        _bank = await CreateSourceAsync(_alice, "Banco");
        _wallet = await CreateSourceAsync(_alice, "Carteira", "Cash");
    }

    public Task DisposeAsync()
    {
        _alice.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // ---------- Período ----------

    [Fact]
    public async Task MesSemMovimentacao_TudoZero_EAsCategoriasAtivasAparecemZeradas()
    {
        var pets = await CreateCategoryAsync(_alice, new { name = "Pets", kind = "Expense" });

        var summary = await SummaryAsync(_alice, 2025, 1);

        Assert.Equal((2025, 1), (summary.Period.Year, summary.Period.Month));
        Assert.Equal((0m, 0m, 0m), (summary.Realized.Income, summary.Realized.Expenses, summary.Realized.Result));
        Assert.Equal((0m, 0m), (summary.Pending.Income, summary.Pending.Expenses));
        Assert.Equal(GlobalCategorySeed.Categories.Count(c => c.Kind.ToString() == "Income"), summary.Categories.Income.Count);
        Assert.Equal(GlobalCategorySeed.Categories.Count(c => c.Kind.ToString() == "Expense") + 1, summary.Categories.Expenses.Count);
        Assert.All(All(summary), c => Assert.Equal((0m, 0m, 0m, 0m),
            (c.RealizedDirectAmount, c.RealizedTotalAmount, c.PendingDirectAmount, c.PendingTotalAmount)));
        Assert.Contains(summary.Categories.Expenses, c => c.CategoryId == pets && c.Name == "Pets" && !c.IsArchived);
    }

    [Fact]
    public async Task PrimeiroEUltimoDiaDoMesEntram_EOutrosMesesNao()
    {
        await CreateAsync(Income(100m, new DateOnly(2025, 3, 1)));
        await CreateAsync(Expense(40m, new DateOnly(2025, 3, 31)));
        await CreateAsync(Expense(999m, new DateOnly(2025, 2, 28)));
        await CreateAsync(Income(777m, new DateOnly(2025, 4, 1)));

        var march = await SummaryAsync(_alice, 2025, 3);

        Assert.Equal((100m, 40m, 60m), (march.Realized.Income, march.Realized.Expenses, march.Realized.Result));
        Assert.Equal((999m, 777m), ((await SummaryAsync(_alice, 2025, 2)).Realized.Expenses, (await SummaryAsync(_alice, 2025, 4)).Realized.Income));
    }

    [Fact]
    public async Task AnoBissexto_29DeFevereiroEntraEmFevereiro()
    {
        await CreateAsync(Expense(10m, new DateOnly(2024, 2, 29)));
        await CreateAsync(Expense(5m, new DateOnly(2024, 3, 1)));

        Assert.Equal(10m, (await SummaryAsync(_alice, 2024, 2)).Realized.Expenses);
        Assert.Equal(5m, (await SummaryAsync(_alice, 2024, 3)).Realized.Expenses);
        Assert.Equal(0m, (await SummaryAsync(_alice, 2023, 2)).Realized.Expenses);
    }

    [Theory]
    [InlineData("", "Year", "Informe o ano (year).")]
    [InlineData("?year=2025", "Month", "Informe o mês (month).")]
    [InlineData("?year=2025&month=0", "Month", "O mês deve estar entre 1 e 12.")]
    [InlineData("?year=2025&month=13", "Month", "O mês deve estar entre 1 e 12.")]
    [InlineData("?year=0&month=1", "Year", "O ano deve estar entre 1 e 9999.")]
    [InlineData("?year=10000&month=1", "Year", "O ano deve estar entre 1 e 9999.")]
    public async Task ParametrosInvalidos_Dao400ComOCampoEAMensagem(string query, string field, string message)
    {
        using var response = await _alice.Client.GetAsync(Route + query);
        using var json = await ProblemAsync(response, HttpStatusCode.BadRequest);

        Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    [Theory]
    [InlineData("?year=abc&month=1")]
    [InlineData("?year=2025&month=dez")]
    public async Task ParametroQueNaoEhNumero_Da400(string query)
    {
        using var response = await _alice.Client.GetAsync(Route + query);
        (await ProblemAsync(response, HttpStatusCode.BadRequest)).Dispose();
    }

    [Fact]
    public async Task LimitesDoCalendario_PrimeiroEUltimoMesPossiveis_Respondem200()
    {
        Assert.Equal(0m, (await SummaryAsync(_alice, 1, 1)).Realized.Result);
        Assert.Equal(0m, (await SummaryAsync(_alice, 9999, 12)).Realized.Result);
    }

    // ---------- Lançamentos ----------

    [Fact]
    public async Task RealizadoEPrevistoSeparados_CanceladoTransferenciaEAjusteFicamDeFora()
    {
        var day = new DateOnly(2025, 5, 10);
        await CreateAsync(Income(1000m, day));
        await CreateAsync(Expense(300m, day));
        await CreateAsync(Income(200m, day, pending: true));
        await CreateAsync(Expense(50m, day, pending: true));
        var canceled = await CreateAsync(Expense(999m, day, pending: true));
        await PostAsync($"{Transactions}/{canceled}/cancel", HttpStatusCode.OK);
        await CreateAsync(new { type = "Transfer", amount = 500m, date = day, sourceId = _bank, destinationSourceId = _wallet });
        await CreateAsync(new { type = "Adjustment", amount = 70m, date = day, sourceId = _bank });
        await CreateAsync(new { type = "Adjustment", amount = -20m, date = day, sourceId = _wallet });

        var summary = await SummaryAsync(_alice, 2025, 5);

        Assert.Equal((1000m, 300m, 700m), (summary.Realized.Income, summary.Realized.Expenses, summary.Realized.Result));
        Assert.Equal((200m, 50m), (summary.Pending.Income, summary.Pending.Expenses));
        var salario = Find(summary, Salario);
        Assert.Equal((1000m, 1000m, 200m, 200m), (salario.RealizedDirectAmount, salario.RealizedTotalAmount, salario.PendingDirectAmount, salario.PendingTotalAmount));
        var alimentacao = Find(summary, Alimentacao);
        Assert.Equal((300m, 50m), (alimentacao.RealizedDirectAmount, alimentacao.PendingDirectAmount));
    }

    [Fact]
    public async Task EstornoNoMesmoMes_ZeraOEfeito_SemContarDuasVezes()
    {
        var pizza = await CreateAsync(Expense(80m, new DateOnly(2025, 5, 10)));
        await CreateAsync(Expense(20m, new DateOnly(2025, 5, 11)));
        await ReverseAsync(pizza, new DateOnly(2025, 5, 20));

        var summary = await SummaryAsync(_alice, 2025, 5);

        Assert.Equal((0m, 20m, -20m), (summary.Realized.Income, summary.Realized.Expenses, summary.Realized.Result));
        Assert.Equal(20m, Find(summary, Alimentacao).RealizedDirectAmount);
    }

    [Fact]
    public async Task EstornoEmOutroMes_ContaNoMesDoEstorno_ComEfeitoInverso_EOOriginalNaoMuda()
    {
        var pizza = await CreateAsync(Expense(80m, new DateOnly(2025, 6, 30)));
        var salary = await CreateAsync(Income(1000m, new DateOnly(2025, 6, 15)));
        await ReverseAsync(pizza, new DateOnly(2025, 7, 1));
        await ReverseAsync(salary, new DateOnly(2025, 7, 2));

        var june = await SummaryAsync(_alice, 2025, 6);
        var july = await SummaryAsync(_alice, 2025, 7);

        Assert.Equal((1000m, 80m, 920m), (june.Realized.Income, june.Realized.Expenses, june.Realized.Result));
        Assert.Equal((-1000m, -80m, -920m), (july.Realized.Income, july.Realized.Expenses, july.Realized.Result));
        Assert.Equal(-80m, Find(july, Alimentacao).RealizedDirectAmount);
        Assert.Equal(-1000m, Find(july, Salario).RealizedDirectAmount);
        Assert.Equal(80m, Find(june, Alimentacao).RealizedDirectAmount);
    }

    [Fact]
    public async Task FontesDiferentes_SaoConsolidadas_NosTotaisENasCategorias()
    {
        var day = new DateOnly(2025, 10, 10);
        await CreateAsync(Income(1000m, day));
        await CreateAsync(new { type = "Income", amount = 250m, date = day, sourceId = _wallet, categoryId = Salario });
        await CreateAsync(Expense(300m, day));
        await CreateAsync(new { type = "Expense", amount = 45.50m, date = day, sourceId = _wallet, categoryId = Alimentacao });

        var summary = await SummaryAsync(_alice, 2025, 10);

        Assert.Equal((1250m, 345.50m, 904.50m), (summary.Realized.Income, summary.Realized.Expenses, summary.Realized.Result));
        Assert.Equal((1250m, 1250m), (Find(summary, Salario).RealizedDirectAmount, Find(summary, Salario).RealizedTotalAmount));
        Assert.Equal((345.50m, 345.50m), (Find(summary, Alimentacao).RealizedDirectAmount, Find(summary, Alimentacao).RealizedTotalAmount));
    }

    // ---------- Categorias ----------

    [Fact]
    public async Task Hierarquia_DiretoEConsolidado_ETotalGeralSemDuplicar()
    {
        var day = new DateOnly(2025, 8, 5);
        var casa = await CreateCategoryAsync(_alice, new { name = "Casa", kind = "Expense" });
        var luz = await CreateCategoryAsync(_alice, new { name = "Luz", parentId = casa });
        var agua = await CreateCategoryAsync(_alice, new { name = "Água", parentId = casa });
        var mercado = await CreateCategoryAsync(_alice, new { name = "Mercado", parentId = Alimentacao });
        await CreateAsync(Expense(100m, day, categoryId: casa));
        await CreateAsync(Expense(50m, day, categoryId: luz));
        await CreateAsync(Expense(30m, day, categoryId: agua, pending: true));
        await CreateAsync(Expense(20m, day, categoryId: mercado));
        await CreateAsync(Expense(10m, day));

        var summary = await SummaryAsync(_alice, 2025, 8);

        var casaNode = Find(summary, casa);
        Assert.Equal((100m, 150m, 0m, 30m), (casaNode.RealizedDirectAmount, casaNode.RealizedTotalAmount, casaNode.PendingDirectAmount, casaNode.PendingTotalAmount));
        Assert.Equal(["Água", "Luz"], casaNode.Children.Select(c => c.Name));
        Assert.All(casaNode.Children, c => Assert.Equal(casa, c.ParentCategoryId));
        Assert.Equal((50m, 50m), (Find(summary, luz).RealizedDirectAmount, Find(summary, luz).RealizedTotalAmount));
        var alimentacao = Find(summary, Alimentacao);
        Assert.Equal((10m, 30m), (alimentacao.RealizedDirectAmount, alimentacao.RealizedTotalAmount));
        Assert.Equal([mercado], alimentacao.Children.Select(c => c.CategoryId));
        Assert.Equal(Moradia, Find(summary, Moradia).CategoryId);

        // O total geral vem dos diretos, uma vez só: 100 + 50 + 20 + 10 (e não 150 + 50 + 30 + 20...).
        Assert.Equal(180m, summary.Realized.Expenses);
        Assert.Equal(30m, summary.Pending.Expenses);
        Assert.Equal(summary.Realized.Expenses, All(summary).Where(c => c.ParentCategoryId is null && IsExpense(summary, c)).Sum(c => c.RealizedTotalAmount));
        Assert.Equal(summary.Realized.Expenses, All(summary).Where(c => IsExpense(summary, c)).Sum(c => c.RealizedDirectAmount));
    }

    [Fact]
    public async Task ReceitasSoNaArvoreDeReceitas_DespesasSoNaDeDespesas_ETipoTrocadoEhRecusado()
    {
        var day = new DateOnly(2025, 8, 20);
        var bonus = await CreateCategoryAsync(_alice, new { name = "Bônus", parentId = Salario });
        var mercado = await CreateCategoryAsync(_alice, new { name = "Mercado", parentId = Alimentacao });
        await CreateAsync(Income(500m, day, categoryId: bonus));
        await CreateAsync(Income(70m, day, pending: true));
        await CreateAsync(Expense(120m, day, categoryId: mercado));
        await CreateAsync(Expense(30m, day, pending: true));

        // Os fluxos normais não deixam misturar: receita com categoria de despesa (e o contrário) dá 422.
        await AssertStatusAsync(await _alice.Client.PostAsJsonAsync(Transactions, Income(9m, day, categoryId: mercado)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(await _alice.Client.PostAsJsonAsync(Transactions, Expense(9m, day, categoryId: bonus)), HttpStatusCode.UnprocessableEntity);

        var summary = await SummaryAsync(_alice, 2025, 8);

        var incomeIds = Flatten(summary.Categories.Income).Select(c => c.CategoryId).ToHashSet();
        var expenseIds = Flatten(summary.Categories.Expenses).Select(c => c.CategoryId).ToHashSet();
        Assert.Empty(incomeIds.Intersect(expenseIds));
        Assert.Contains(bonus, incomeIds);
        Assert.Contains(mercado, expenseIds);
        Assert.DoesNotContain(bonus, expenseIds);
        Assert.DoesNotContain(mercado, incomeIds);

        // Cada árvore soma exatamente o seu total geral, sem levar nada da outra.
        Assert.Equal((500m, 70m), (summary.Realized.Income, summary.Pending.Income));
        Assert.Equal((120m, 30m), (summary.Realized.Expenses, summary.Pending.Expenses));
        Assert.Equal(summary.Realized.Income, summary.Categories.Income.Sum(c => c.RealizedTotalAmount));
        Assert.Equal(summary.Pending.Income, summary.Categories.Income.Sum(c => c.PendingTotalAmount));
        Assert.Equal(summary.Realized.Expenses, summary.Categories.Expenses.Sum(c => c.RealizedTotalAmount));
        Assert.Equal(summary.Pending.Expenses, summary.Categories.Expenses.Sum(c => c.PendingTotalAmount));
    }

    [Fact]
    public async Task Hierarquia_TemNoMaximoDoisNiveis_ETerceiroNivelEhRecusado()
    {
        var day = new DateOnly(2025, 8, 25);
        var carro = await CreateCategoryAsync(_alice, new { name = "Carro", kind = "Expense" });
        var combustivel = await CreateCategoryAsync(_alice, new { name = "Combustível", parentId = carro });
        await CreateAsync(Expense(200m, day, categoryId: combustivel));

        // Subcategoria de subcategoria: o domínio recusa (422) e nada é criado.
        await AssertStatusAsync(await _alice.Client.PostAsJsonAsync(Categories, new { name = "Gasolina", parentId = combustivel }), HttpStatusCode.UnprocessableEntity);

        var summary = await SummaryAsync(_alice, 2025, 8);

        Assert.Equal(2, Depth(summary.Categories.Expenses));
        Assert.True(Depth(summary.Categories.Income) <= 2);
        Assert.All(All(summary).Where(c => c.ParentCategoryId is not null), sub => Assert.Empty(sub.Children));
        Assert.All(All(summary).Where(c => c.ParentCategoryId is null), root =>
            Assert.All(root.Children, child => Assert.Equal(root.CategoryId, child.ParentCategoryId)));
        Assert.Equal([combustivel], Find(summary, carro).Children.Select(c => c.CategoryId));
        Assert.DoesNotContain(All(summary), c => c.Name == "Gasolina");
    }

    [Fact]
    public async Task Arquivadas_ComMovimentoAparecem_SemMovimentoSomem_EPrincipalArquivadaViraNoEstrutural()
    {
        var day = new DateOnly(2025, 9, 9);
        var velha = await CreateCategoryAsync(_alice, new { name = "Velha", kind = "Expense" });
        var morta = await CreateCategoryAsync(_alice, new { name = "Morta", kind = "Expense" });
        var hobby = await CreateCategoryAsync(_alice, new { name = "Hobby", kind = "Expense" });
        var pesca = await CreateCategoryAsync(_alice, new { name = "Pesca", parentId = hobby });
        var lazer = await CreateCategoryAsync(_alice, new { name = "Antigos", kind = "Expense" });
        var subArquivada = await CreateCategoryAsync(_alice, new { name = "Discos", parentId = lazer });
        await CreateAsync(Expense(15m, day, categoryId: velha));
        await CreateAsync(Expense(40m, day, categoryId: pesca));
        foreach (var id in new[] { velha, morta, hobby, subArquivada })
        {
            await PostAsync($"{Categories}/{id}/archive", HttpStatusCode.NoContent);
        }

        var summary = await SummaryAsync(_alice, 2025, 9);

        Assert.True(Find(summary, velha).IsArchived);
        Assert.Equal(15m, Find(summary, velha).RealizedDirectAmount);
        Assert.DoesNotContain(All(summary), c => c.CategoryId == morta || c.CategoryId == subArquivada);

        var hobbyNode = Find(summary, hobby);
        Assert.True(hobbyNode.IsArchived);
        Assert.Equal((0m, 40m), (hobbyNode.RealizedDirectAmount, hobbyNode.RealizedTotalAmount));
        Assert.Equal([pesca], hobbyNode.Children.Select(c => c.CategoryId));
        Assert.Empty(Find(summary, lazer).Children);

        // Em outro mês, sem movimento: a arquivada some, e a principal arquivada continua só por causa da subcategoria ativa.
        var october = await SummaryAsync(_alice, 2025, 10);
        Assert.DoesNotContain(All(october), c => c.CategoryId == velha);
        Assert.Equal([pesca], Find(october, hobby).Children.Select(c => c.CategoryId));
    }

    [Fact]
    public async Task PrincipalESubcategoriaArquivadas_ComMovimentoNaSub_MostraAsDuas()
    {
        var day = new DateOnly(2025, 9, 9);
        var viagem = await CreateCategoryAsync(_alice, new { name = "Viagem", kind = "Expense" });
        var hotel = await CreateCategoryAsync(_alice, new { name = "Hotel", parentId = viagem });
        await CreateAsync(Expense(300m, day, categoryId: hotel));
        await PostAsync($"{Categories}/{hotel}/archive", HttpStatusCode.NoContent);
        await PostAsync($"{Categories}/{viagem}/archive", HttpStatusCode.NoContent);

        var summary = await SummaryAsync(_alice, 2025, 9);

        var node = Find(summary, viagem);
        Assert.Equal((true, 0m, 300m), (node.IsArchived, node.RealizedDirectAmount, node.RealizedTotalAmount));
        Assert.True(Assert.Single(node.Children).IsArchived);
        Assert.DoesNotContain(All(await SummaryAsync(_alice, 2025, 10)), c => c.CategoryId == viagem || c.CategoryId == hotel);
    }

    [Fact]
    public async Task CategoriaRenomeada_AparecePeloNomeAtual()
    {
        var antiga = await CreateCategoryAsync(_alice, new { name = "Antigo nome", kind = "Income" });
        await CreateAsync(Income(10m, new DateOnly(2025, 1, 10), categoryId: antiga));
        using (var renamed = await _alice.Client.PatchAsJsonAsync($"{Categories}/{antiga}", new { name = "Freelas" }))
        {
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        }

        var node = Find(await SummaryAsync(_alice, 2025, 1), antiga);

        Assert.Equal(("Freelas", 10m), (node.Name, node.RealizedDirectAmount));
    }

    // ---------- Segurança e integridade ----------

    [Fact]
    public async Task OutroUsuario_NaoVeLancamentosNemCategoriasDoOutro()
    {
        using var bob = await LoggedInSessionAsync();
        var bobBank = await CreateSourceAsync(bob, "Banco do Bob");
        var bobCategory = await CreateCategoryAsync(bob, new { name = "Segredo do Bob", kind = "Expense" });
        var bobSub = await CreateCategoryAsync(bob, new { name = "Sub do Bob", parentId = Alimentacao });
        var day = new DateOnly(2025, 11, 11);
        await CreateAsync(bob, new { type = "Expense", amount = 5000m, date = day, sourceId = bobBank, categoryId = bobCategory });
        await CreateAsync(bob, new { type = "Expense", amount = 700m, date = day, sourceId = bobBank, categoryId = bobSub });
        await CreateAsync(bob, new { type = "Expense", amount = 900m, date = day, sourceId = bobBank, categoryId = Alimentacao, pending = true });
        await CreateAsync(Expense(12m, day));

        var alice = await SummaryAsync(_alice, 2025, 11);

        Assert.Equal((12m, 0m), (alice.Realized.Expenses, alice.Pending.Expenses));
        Assert.DoesNotContain(All(alice), c => c.CategoryId == bobCategory || c.CategoryId == bobSub);
        Assert.Equal((12m, 12m, 0m), (Find(alice, Alimentacao).RealizedDirectAmount, Find(alice, Alimentacao).RealizedTotalAmount, Find(alice, Alimentacao).PendingTotalAmount));

        var bobs = await SummaryAsync(bob, 2025, 11);
        Assert.Equal((5700m, 900m), (bobs.Realized.Expenses, bobs.Pending.Expenses));
        Assert.Equal((0m, 700m), (Find(bobs, Alimentacao).RealizedDirectAmount, Find(bobs, Alimentacao).RealizedTotalAmount));
    }

    [Fact]
    public async Task SemLogin_Da401()
    {
        using var anonymous = _factory.CreateSession();
        using var response = await anonymous.Client.GetAsync($"{Route}?year=2025&month=1");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Consulta_NaoAlteraLancamentosNemSaldos()
    {
        var day = new DateOnly(2025, 12, 1);
        var expense = await CreateAsync(Expense(80m, day));
        await CreateAsync(Income(500m, day, pending: true));
        await ReverseAsync(expense, day);
        var before = (await RawAsync($"{Transactions}?from=2025-12-01&to=2025-12-31"), await RawAsync($"/api/v1/financial-sources/{_bank}"));

        await SummaryAsync(_alice, 2025, 12);
        await SummaryAsync(_alice, 2025, 12);

        Assert.Equal(before, (await RawAsync($"{Transactions}?from=2025-12-01&to=2025-12-31"), await RawAsync($"/api/v1/financial-sources/{_bank}")));
    }

    [Fact]
    public async Task Consultas_SomamNoSqlServer_ComFiltroDeUsuario_SemCarregarLancamentos()
    {
        // Liga o log de comandos do EF Core (mesmo mecanismo do Serilog do projeto) só nesta fábrica.
        using var factory = new AuthApiFactory(database.ConnectionString, settings: new Dictionary<string, string?>
        {
            ["Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore.Database.Command"] = "Information",
        });
        using var session = factory.CreateSession();
        await session.RegisterAndLoginAsync();
        var bank = await CreateSourceAsync(session, "Banco");
        await CreateAsync(session, new { type = "Expense", amount = 10m, date = new DateOnly(2025, 3, 3), sourceId = bank, categoryId = Alimentacao });
        var before = factory.Logs.RenderAll().Count;

        await SummaryAsync(session, 2025, 3);

        var commands = factory.Logs.RenderAll().Skip(before).Where(l => l.Contains("Executed DbCommand", StringComparison.Ordinal)).ToList();
        var transactions = commands.Where(c => c.Contains("FROM [Transactions]", StringComparison.Ordinal)).ToList();
        var categories = commands.Where(c => c.Contains("FROM [Categories]", StringComparison.Ordinal)
            && !c.Contains("FROM [Transactions]", StringComparison.Ordinal)).ToList();

        var aggregate = Assert.Single(transactions);
        Assert.Contains("GROUP BY", aggregate, StringComparison.Ordinal);
        Assert.Contains("SUM(", aggregate, StringComparison.Ordinal);
        Assert.Contains("[UserId]", aggregate, StringComparison.Ordinal);
        Assert.DoesNotContain("[Description]", aggregate, StringComparison.Ordinal);

        // Cartão: uma soma das compras e uma dos estornos, também agrupadas no banco e filtradas por usuário.
        var cardSums = commands.Where(c => c.Contains("FROM [CardPurchases]", StringComparison.Ordinal)
            || c.Contains("FROM [CardRefunds]", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, cardSums.Count);
        Assert.All(cardSums, c =>
        {
            Assert.Contains("GROUP BY", c, StringComparison.Ordinal);
            Assert.Contains("SUM(", c, StringComparison.Ordinal);
            Assert.Contains("[UserId]", c, StringComparison.Ordinal);
        });
        Assert.Contains("[UserId]", Assert.Single(categories), StringComparison.Ordinal);
        Assert.DoesNotContain(commands, c => c.Contains("INSERT", StringComparison.Ordinal)
            || c.Contains("UPDATE [", StringComparison.Ordinal) || c.Contains("DELETE", StringComparison.Ordinal));
    }

    // ---------- Apoio ----------

    private object Expense(decimal amount, DateOnly date, Guid? categoryId = null, bool pending = false) =>
        new { type = "Expense", amount, date, sourceId = _bank, categoryId = categoryId ?? Alimentacao, pending };

    private object Income(decimal amount, DateOnly date, Guid? categoryId = null, bool pending = false) =>
        new { type = "Income", amount, date, sourceId = _bank, categoryId = categoryId ?? Salario, pending };

    private Task<Guid> CreateAsync(object body) => CreateAsync(_alice, body);

    private static async Task<Guid> CreateAsync(ApiSession session, object body)
    {
        using var response = await session.Client.PostAsJsonAsync(Transactions, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task ReverseAsync(Guid id, DateOnly date)
    {
        using var response = await _alice.Client.PostAsJsonAsync($"{Transactions}/{id}/reverse", new { date });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    private async Task PostAsync(string url, HttpStatusCode expected)
    {
        using var response = await _alice.Client.PostAsync(url, null);
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    private async Task<string> RawAsync(string url)
    {
        using var response = await _alice.Client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<MonthlySummaryResponse> SummaryAsync(ApiSession session, int year, int month)
    {
        using var response = await session.Client.GetAsync($"{Route}?year={year}&month={month}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<MonthlySummaryResponse>(JsonOptions))!;
    }

    /// <summary>Todos os nós, em qualquer profundidade (não esconde um eventual terceiro nível).</summary>
    private static IEnumerable<CategorySummary> All(MonthlySummaryResponse summary) =>
        Flatten(summary.Categories.Income).Concat(Flatten(summary.Categories.Expenses));

    private static IEnumerable<CategorySummary> Flatten(IEnumerable<CategorySummary> nodes) =>
        nodes.SelectMany(node => Flatten(node.Children).Prepend(node));

    private static int Depth(IReadOnlyList<CategorySummary> nodes) =>
        nodes.Count == 0 ? 0 : 1 + nodes.Max(node => Depth(node.Children));

    private static bool IsExpense(MonthlySummaryResponse summary, CategorySummary category) =>
        Flatten(summary.Categories.Expenses).Any(c => c.CategoryId == category.CategoryId);

    private static CategorySummary Find(MonthlySummaryResponse summary, Guid id) => All(summary).Single(c => c.CategoryId == id);

    private static Guid GlobalId(string name) => GlobalCategorySeed.Categories.Single(c => c.Name == name).Id;

    private async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private static async Task<Guid> CreateSourceAsync(ApiSession session, string name, string type = "BankAccount")
    {
        using var response = await session.Client.PostAsJsonAsync("/api/v1/financial-sources", new { name, type });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateCategoryAsync(ApiSession session, object body)
    {
        using var response = await session.Client.PostAsJsonAsync(Categories, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonDocument> ProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(body);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
