using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.Application.Budgets;
using PFM.Application.CreditCards;
using PFM.Application.Dashboard;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Application.Recurrences;
using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Domain.Accounts;
using PFM.Domain.Budgets;
using PFM.Domain.Transactions;
using PFM.Tests.Api.Planning;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Dashboard;

/// <summary>
/// Dashboard pela API real, com SQL Server real. Toda leitura (<see cref="OverviewAsync"/>) confere cada seção com a rota do
/// módulo de origem. Hoje é 15/06/2026.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class DashboardEndpointsTests(SqlServerFixture database) : PlanningApiTest(database)
{
    private const string Route = "/api/v1/dashboard/overview";
    private const string Boxes = "/api/v1/savings-boxes";
    private const string Cards = "/api/v1/credit-cards";
    private const string Recurrences = "/api/v1/recurrences";
    private const string NetWorth = "/api/v1/reports/net-worth";

    private static readonly DateOnly Today = D(2026, 6, 15);

    // ---------- Resumo mensal ----------

    [Fact]
    public async Task Mes_ConfirmadosNoRealizado_PrevistosAParte_CanceladosTransferenciasEAjustesFora()
    {
        await IncomeAsync(3_000m, D(2026, 6, 5));
        await ExpenseAsync(800m, D(2026, 6, 10));
        await EntryAsync("Income", 400m, D(2026, 6, 25), pending: true);
        await EntryAsync("Expense", 150m, D(2026, 6, 20), pending: true);
        var canceled = await EntryAsync("Expense", 70m, Today, pending: true);
        await AssertStatusAsync(await PostAsync($"{Transactions}/{canceled}/cancel"), HttpStatusCode.OK);
        await AdjustAsync(9_000m);
        await AssertStatusAsync(await PostAsync(Transactions, new
        {
            type = "Transfer", amount = 500m, date = Today, sourceId = Bank, destinationSourceId = await CreateSourceAsync(Alice, "Carteira", "Cash"),
        }), HttpStatusCode.Created);

        var period = (await OverviewAsync()).Period;

        Assert.Equal(("2026-06", true), (period.Month, period.IsPartial));
        Assert.Equal(new RealizedSummary(3_000m, 800m, 2_200m), period.Summary.Realized);
        Assert.Equal(new PendingSummary(400m, 150m), period.Summary.Pending);
    }

    [Fact]
    public async Task Mes_ComparadoComOAnterior_PelosMesmosCriterios()
    {
        await IncomeAsync(2_000m, D(2026, 5, 5));
        await ExpenseAsync(1_000m, D(2026, 5, 10));
        await EntryAsync("Expense", 999m, D(2026, 5, 31), pending: true);
        await IncomeAsync(3_000m, D(2026, 6, 1));
        await ExpenseAsync(750m, D(2026, 6, 10));

        var previous = (await OverviewAsync(2026, 6)).Period.Summary.Previous;

        Assert.Equal(("2026-05", new RealizedSummary(2_000m, 1_000m, 1_000m)), (previous.Month, previous.Realized));
        Assert.Equal(new ExpenseChange(1_000m, 50m), previous.IncomeChange);
        Assert.Equal(new ExpenseChange(-250m, -25m), previous.ExpensesChange);
        Assert.Equal(new ExpenseChange(1_250m, 125m), previous.ResultChange);

        // Janeiro compara com dezembro do ano anterior; sem valor de partida, não há percentual.
        var january = (await OverviewAsync(2026, 1)).Period;
        Assert.Equal(("2025-12", false, new ExpenseChange(0m, null)), (january.Summary.Previous.Month, january.IsPartial, january.Summary.Previous.IncomeChange));
    }

    [Fact]
    public async Task Mes_EstornoContaNoMesDele_EPagarFaturaNaoEhSegundaDespesa()
    {
        var expense = await ExpenseAsync(100m, D(2026, 5, 10));
        await ReverseAsync(expense, D(2026, 6, 3));
        var card = await CardAsync();
        await BuyAsync(card, 600m, D(2026, 6, 4), installments: 3);
        await PayInvoiceAsync(card, 200m);

        var summary = (await OverviewAsync()).Period.Summary;

        Assert.Equal((500m, 100m), (summary.Realized.Expenses, summary.Previous.Realized.Expenses)); // 600 − 100; a fatura paga não conta
    }

    [Fact]
    public async Task MesEscolhido_MudaSoOPeriodo_NuncaASituacaoAtual()
    {
        await IncomeAsync(1_000m, D(2026, 3, 10));
        await ExpenseAsync(200m, D(2026, 6, 10));
        await BoxAsync("Reserva", 50m);
        await PlanAsync(300m, 3, D(2026, 7, 10));
        await BuyAsync(await CardAsync(), 90m);

        var current = await OverviewAsync();
        var march = await OverviewAsync(2026, 3);
        var future = await OverviewAsync(2026, 9);

        Assert.Equal((1_000m, 0m), (march.Period.Summary.Realized.Income, march.Period.Summary.Realized.Expenses));
        Assert.Equal((0m, true), (future.Period.Summary.Realized.Income, future.Period.IsPartial));
        var expected = JsonSerializer.Serialize(current.Current);
        Assert.Equal(Today, current.Current.ReferenceDate);
        Assert.Equal(expected, JsonSerializer.Serialize(march.Current));
        Assert.Equal(expected, JsonSerializer.Serialize(future.Current));
    }

    // ---------- Disponibilidade ----------

    [Fact]
    public async Task Disponibilidade_LivreBeneficiosECaixinhas_SemDuplicar()
    {
        await AdjustAsync(1_000m);
        await AdjustAsync(-30m, await CreateSourceAsync(Alice, "Carteira", "Cash"));
        await AdjustAsync(300m, await CreateSourceAsync(Alice, "VR", "MealVoucher"));
        await AdjustAsync(200m, await CreateSourceAsync(Alice, "VA", "FoodVoucher"));
        await AdjustAsync(50m, await CreateSourceAsync(Alice, "VT", "TransportVoucher"));
        var box = await BoxAsync("Viagem", 0m);
        await DepositAsync(box, 400m);

        var overview = await OverviewAsync();
        var availability = overview.Current.Availability;

        Assert.Equal((570m, 550m, 1_120m, 400m),
            (availability.FreeMoney.Total, availability.Benefits.Total, availability.SourcesTotal, availability.Reserved));
        Assert.Equal([("Banco", 600m), ("Carteira", -30m)], availability.FreeMoney.Sources.Select(s => (s.Name, s.Balance)));
        Assert.Equal(1_520m, overview.Current.NetWorth.NetWorth); // fontes + caixinhas, uma vez cada
        Assert.Equal(new RealizedSummary(0m, 0m, 0m), overview.Period.Summary.Realized); // depósito não é despesa
    }

    // ---------- Compromissos ----------

    [Fact]
    public async Task Compromissos_CartaoPorFatura_ComOQueFaltaPagar_SemRepetirAsParcelas()
    {
        await AdjustAsync(5_000m);
        var card = await CardAsync();
        await BuyAsync(card, 100m, D(2026, 4, 10)); // fecha em 25/04, vence em 05/05: vencida
        await BuyAsync(card, 300m, installments: 3); // faturas de junho (aberta), julho e agosto
        await PayInvoiceAsync(card, 40m);

        var commitments = (await OverviewAsync()).Current.Commitments;

        Assert.Equal((360m, 4, 60m), (commitments.CardInvoices.Total, commitments.CardInvoices.Count, commitments.CardInvoices.OverdueTotal));
        Assert.Equal(
            [("Nubank", 60m, D(2026, 5, 5), true), ("Nubank", 100m, D(2026, 7, 5), false), ("Nubank", 100m, D(2026, 8, 5), false), ("Nubank", 100m, D(2026, 9, 5), false)],
            commitments.CardInvoices.Items.Select(i => (i.Description, i.Amount, i.DueDate, i.IsOverdue)));
        Assert.All(commitments.CardInvoices.Items, i => Assert.Equal((CommitmentOrigin.CardInvoice, card), (i.Origin, i.OriginId)));
        Assert.Equal((360m, 0m, 0), (commitments.TotalPayable, commitments.TotalReceivable, commitments.Installments.Count));
    }

    [Fact]
    public async Task Compromissos_FaturaPagaOuCompraEstornada_Sai_ECartaoArquivadoComDividaFica()
    {
        await AdjustAsync(5_000m);
        var paid = await CardAsync("Pago");
        await BuyAsync(paid, 100m);
        await PayInvoiceAsync(paid, 100m);
        var refunded = await CardAsync("Estornado");
        var purchase = await BuyAsync(refunded, 80m);
        await AssertStatusAsync(await PostAsync($"{Cards}/{refunded}/purchases/{purchase}/refunds"), HttpStatusCode.Created);
        var archived = await CardAsync("Arquivado");
        await BuyAsync(archived, 70m);
        await AssertStatusAsync(await PostAsync($"{Cards}/{archived}/archive"), HttpStatusCode.NoContent);

        var item = Assert.Single((await OverviewAsync()).Current.Commitments.CardInvoices.Items);

        Assert.Equal((archived, 70m), (item.OriginId, item.Amount));
    }

    [Fact]
    public async Task Compromissos_ParcelasNaoPagas_NaoSaoDespesa_EPagasCanceladasOuEncerradasSaem()
    {
        await AdjustAsync(5_000m);
        var plan = await PlanAsync(400m, 4, D(2026, 6, 10));
        var ended = await PlanAsync(500m, 5, D(2026, 6, 20));
        await AssertStatusAsync(await PostAsync($"{Plans}/{ended}/end"), HttpStatusCode.OK);
        var before = await OverviewAsync();
        Assert.Equal((400m, 4, 100m), before.Current.Commitments.Installments is var g ? (g.Total, g.Count, g.OverdueTotal) : default);
        Assert.Equal(0m, before.Period.Summary.Realized.Expenses);

        await AssertStatusAsync(await PostAsync($"{Plans}/{plan}/installments/1/pay"), HttpStatusCode.Created);
        await AssertStatusAsync(await PostAsync($"{Plans}/{plan}/installments/3/cancel"), HttpStatusCode.OK);

        var after = await OverviewAsync();
        Assert.Equal([(2, 4, "Curso", D(2026, 7, 10)), (4, 4, "Curso", D(2026, 9, 10))],
            after.Current.Commitments.Installments.Items.Select(i => (i.InstallmentNumber!.Value, i.InstallmentCount!.Value, i.Description, i.DueDate)));
        Assert.Equal((200m, 100m), (after.Current.Commitments.TotalPayable, after.Period.Summary.Realized.Expenses));
    }

    [Fact]
    public async Task Compromissos_Recorrencias_ReceitasEDespesasPrevistas_SemRepetirNemContarOutrosPrevistos()
    {
        await RecurrenceAsync("Expense", 100m, D(2026, 6, 10), "Internet"); // 10/06 (vencida) e 10/07
        await RecurrenceAsync("Income", 5_000m, D(2026, 7, 1), description: null);
        await EntryAsync("Expense", 33m, D(2026, 6, 20), pending: true); // previsto avulso: só no resumo
        var box = await BoxAsync("Viagem", 0m);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box}/recurring-deposits",
            new { amount = 50m, sourceId = Bank, frequency = "Monthly", startDate = Today }), HttpStatusCode.Created);

        var overview = await OverviewAsync();
        var commitments = overview.Current.Commitments;

        Assert.Equal([("Internet", 100m, D(2026, 6, 10), true), ("Internet", 100m, D(2026, 7, 10), false)],
            commitments.RecurringExpenses.Items.Select(i => (i.Description, i.Amount, i.DueDate, i.IsOverdue)));
        Assert.Equal(("Salário", D(2026, 7, 1)), Assert.Single(commitments.RecurringIncome.Items) is var i ? (i.Description, i.DueDate) : default);
        Assert.Equal((200m, 5_000m), (commitments.TotalPayable, commitments.TotalReceivable));
        Assert.Equal((0m, 133m), (overview.Period.Summary.Realized.Expenses, overview.Period.Summary.Pending.Expenses));
    }

    [Fact]
    public async Task Compromissos_Recorrencia_ConfirmadaCanceladaOuIgnorada_Sai()
    {
        await AdjustAsync(1_000m);
        var recurrence = await RecurrenceAsync("Expense", 10m, Today, "Academia", "Weekly"); // 15, 22, 29/06, 06 e 13/07
        var occurrences = await GetAsync<List<OccurrenceResponse>>($"{Recurrences}/{recurrence}/occurrences");
        Assert.Equal(5, (await OverviewAsync()).Current.Commitments.RecurringExpenses.Count);

        foreach (var (index, action) in new[] { (0, "confirm"), (1, "cancel"), (2, "skip") })
        {
            await AssertStatusAsync(await PostAsync($"{Recurrences}/{recurrence}/occurrences/{occurrences[index].Id}/{action}"), HttpStatusCode.OK);
        }

        var overview = await OverviewAsync();
        Assert.Equal([D(2026, 7, 6), D(2026, 7, 13)], overview.Current.Commitments.RecurringExpenses.Items.Select(i => i.DueDate));
        Assert.Equal(10m, overview.Period.Summary.Realized.Expenses);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Compromissos_RecorrenciaEncerrada_SegueAEscolhaDoUsuarioSobreAsPrevistas(bool cancelPending, int remaining)
    {
        var recurrence = await RecurrenceAsync("Expense", 10m, D(2026, 6, 20), "Academia");
        await AssertStatusAsync(await PostAsync($"{Recurrences}/{recurrence}/end", new { cancelPending }), HttpStatusCode.OK);

        Assert.Equal(remaining, (await OverviewAsync()).Current.Commitments.RecurringExpenses.Count);
    }

    // ---------- Orçamento ----------

    [Fact]
    public async Task Orcamento_PercentualEFixo_ComPertoDoLimiteEUltrapassado()
    {
        Assert.Null((await OverviewAsync()).Period.Budget);
        await IncomeAsync(1_000m, D(2026, 6, 1));
        await ExpenseAsync(170m, Today, Alimentacao);
        await ExpenseAsync(120m, Today, Lazer);
        await ExpenseAsync(40m, Today, Moradia);
        await AssertStatusAsync(await Alice.Client.PutAsJsonAsync($"{Budgets}/2026-06",
            new { items = new object[] { new { categoryId = Alimentacao, percent = 20m }, new { categoryId = Lazer, amount = 100m } } }), HttpStatusCode.OK);

        var budget = (await OverviewAsync()).Period.Budget!;

        Assert.Equal((false, 300m, 290m, 40m), (budget.IsClosed, budget.Planned, budget.Realized, budget.RealizedWithoutBudget));
        Assert.Equal(
        [
            ("Alimentação", 20m, null, 200m, 170m, 85m, 30m, BudgetStatus.Warning),
            ("Lazer", null, 100m, 100m, 120m, 120m, -20m, BudgetStatus.Exceeded),
        ], budget.Items.Select(i => (i.Name, i.Percent, i.FixedAmount, i.Limit, i.Realized, i.ConsumedPercent!.Value, i.Remaining, i.Status)));
        Assert.Null((await OverviewAsync(2026, 5)).Period.Budget);
    }

    // ---------- Caixinhas ----------

    [Fact]
    public async Task Caixinhas_ComESemMeta_PertoDaMeta_EEncerradaFora()
    {
        await BoxAsync("Casa", 85m, target: 100m);
        await BoxAsync("Livre", 10m);
        await BoxAsync("Pronta", 120m, target: 100m);
        await BoxAsync("Viagem", 50m, target: 100m);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{await BoxAsync("Velha", 0m)}/close"), HttpStatusCode.OK);

        var boxes = (await OverviewAsync()).Current.SavingsBoxes;

        Assert.Equal((265m, 4), (boxes.TotalReserved, boxes.ActiveBoxes));
        Assert.Equal([("Casa", 85m, true), ("Livre", null, false), ("Pronta", 120m, false), ("Viagem", 50m, false)],
            boxes.Items.Select(b => (b.Name, b.Goal?.Percent, b.IsNearGoal)));
    }

    // ---------- Patrimônio ----------

    [Fact]
    public async Task Patrimonio_IgualAoDoModulo_ComAUltimaEvolucaoRegistrada()
    {
        await AdjustAsync(1_000m, date: D(2026, 3, 10));
        await IncomeAsync(200m, D(2026, 5, 10));
        await BuyAsync(await CardAsync(), 300m);
        await PlanAsync(100m, 2, D(2026, 6, 20));
        var worth = (await OverviewAsync()).Current.NetWorth;
        Assert.Equal(new DashboardNetWorth(800m, 1_200m, 400m, null), worth);

        await AssertStatusAsync(await PostAsync($"{NetWorth}/snapshots", new { month = "2026-03" }), HttpStatusCode.Created);
        Assert.Equal(new NetWorthEvolution("2026-03", 1_000m, null, null, null), (await OverviewAsync()).Current.NetWorth.LatestEvolution);

        await AssertStatusAsync(await PostAsync($"{NetWorth}/snapshots", new { month = "2026-05" }), HttpStatusCode.Created);
        Assert.Equal(new NetWorthEvolution("2026-05", 1_200m, "2026-03", 1_000m, new ExpenseChange(200m, 20m)),
            (await OverviewAsync()).Current.NetWorth.LatestEvolution);

        // Corrigido, vale o valor em vigor.
        await ExpenseAsync(100m, D(2026, 5, 20));
        await AssertStatusAsync(await PostAsync($"{NetWorth}/snapshots/2026-05/corrections"), HttpStatusCode.Created);
        Assert.Equal((1_100m, new ExpenseChange(100m, 10m)),
            (await OverviewAsync()).Current.NetWorth.LatestEvolution is { } evolution ? (evolution.NetWorth, evolution.Change) : default);
    }

    // ---------- Segurança e consistência ----------

    [Fact]
    public async Task UsuarioSemDados_TudoZero()
    {
        using var bob = await LoggedInSessionAsync();

        var overview = await ReadAsync<DashboardOverviewResponse>(await bob.Client.GetAsync(Route), HttpStatusCode.OK);

        AssertEmpty(overview);
    }

    [Fact]
    public async Task OutroUsuario_NaoVeNada_NemPassandoODono()
    {
        await FullScenarioAsync(1);
        using var bob = await LoggedInSessionAsync();

        AssertEmpty(await ReadAsync<DashboardOverviewResponse>(await bob.Client.GetAsync($"{Route}?year=2026&month=6&userId={Guid.NewGuid()}"), HttpStatusCode.OK));

        // E o que o outro faz não aparece para a Alice.
        var before = await Alice.Client.GetStringAsync(Route);
        var bobBank = await CreateSourceAsync(bob, "Banco do Bob");
        await AssertStatusAsync(await bob.Client.PostAsJsonAsync(Transactions,
            new { type = "Income", amount = 77m, date = Today, sourceId = bobBank, categoryId = Salario }), HttpStatusCode.Created);
        Assert.Equal(before, await Alice.Client.GetStringAsync(Route));
    }

    [Fact]
    public async Task SemLogin_401()
    {
        using var anonymous = CreateAnonymousSession();
        await AssertStatusAsync(await anonymous.Client.GetAsync(Route), HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("year=2026", "Month")]
    [InlineData("month=6", "Year")]
    [InlineData("year=1999&month=6", "Year")]
    [InlineData("year=2100&month=6", "Year")]
    [InlineData("year=2026&month=0", "Month")]
    [InlineData("year=2026&month=13", "Month")]
    [InlineData("year=abc&month=6", "year")]
    public async Task ParametrosInvalidos_400(string query, string field) =>
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Route}?{query}"), field);

    [Fact]
    public async Task Consultar_SoLe_EOsDadosNaoMudam()
    {
        await FullScenarioAsync(1);
        string[] routes =
        [
            $"{Transactions}?from=2026-01-01&to=2026-12-31", "/api/v1/financial-sources", Boxes, Cards, Plans, Recurrences,
            $"{Budgets}/2026-06", $"{NetWorth}/history?from=2026-01&to=2026-12",
        ];
        var before = await ContentsAsync();

        var commands = await CommandsOfAsync(() => Alice.Client.GetStringAsync(Route));

        Assert.NotEmpty(commands);
        Assert.All(commands, text => Assert.DoesNotMatch(@"\b(INSERT|UPDATE|DELETE|MERGE)\b", text));
        Assert.Equal(before, await ContentsAsync());

        async Task<List<string>> ContentsAsync()
        {
            var contents = new List<string>();
            foreach (var route in routes)
            {
                contents.Add(await Alice.Client.GetStringAsync(route));
            }

            return contents;
        }
    }

    /// <summary>Sem N+1: três vezes mais cartões, compromissos, recorrências e caixinhas, e as mesmas consultas.</summary>
    [Fact]
    public async Task QuantidadeDeConsultas_NaoCresceComOsDados()
    {
        await FullScenarioAsync(1);
        var few = await CommandsOfAsync(() => Alice.Client.GetStringAsync(Route));
        await FullScenarioAsync(2);
        await FullScenarioAsync(3);
        var many = await CommandsOfAsync(() => Alice.Client.GetStringAsync(Route));

        Assert.Equal(few.Count, many.Count);
        await OverviewAsync();
    }

    /// <summary>Uma fatura é paga no meio da leitura: o saldo e o compromisso são os dois de antes ou os dois de depois.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(9)]
    public async Task PagamentoNoMeioDaLeitura_NuncaMisturaDoisMomentos(int afterQuery)
    {
        await AdjustAsync(5_000m);
        var card = await CardAsync();
        await BuyAsync(card, 1_000m);
        var invoice = (await GetAsync<List<CardInvoiceResponse>>($"{Cards}/{card}/invoices")).Single(i => i.RemainingAmount > 0m);

        var (paused, release) = PauseAfterQuery("[Transactions]", afterQuery);
        var reading = Alice.Client.GetAsync(Route);
        await paused.WaitAsync(TimeSpan.FromSeconds(30));
        var writing = PostAsync($"{Cards}/{card}/invoices/{invoice.Id}/payments", new { sourceId = Bank, amount = 1_000m });
        await Task.WhenAny(writing, Task.Delay(TimeSpan.FromSeconds(1)));
        release.SetResult();
        await AssertStatusAsync(await writing, HttpStatusCode.Created);

        var current = (await ReadAsync<DashboardOverviewResponse>(await reading, HttpStatusCode.OK)).Current;
        Assert.Contains((current.Availability.FreeMoney.Total, current.Commitments.TotalPayable, current.NetWorth.TotalLiabilities),
            new[] { (5_000m, 1_000m, 1_000m), (4_000m, 0m, 0m) });
        Assert.Equal(4_000m, (await OverviewAsync()).Current.Availability.FreeMoney.Total);
    }

    // ---------- Apoio ----------

    /// <summary>O dashboard, com cada seção conferida contra a rota do módulo dela.</summary>
    private async Task<DashboardOverviewResponse> OverviewAsync(int? year = null, int? month = null)
    {
        var overview = await GetAsync<DashboardOverviewResponse>(year is null ? Route : $"{Route}?year={year}&month={month}");
        var (period, current) = (overview.Period, overview.Current);

        var first = new DateOnly(year ?? 2026, month ?? 6, 1);
        var (summary, previous) = (await SummaryAsync(first), await SummaryAsync(first.AddMonths(-1)));
        Assert.Equal((summary.Realized, summary.Pending, previous.Realized),
            (period.Summary.Realized, period.Summary.Pending, period.Summary.Previous.Realized));

        using var budget = await Alice.Client.GetAsync($"{Budgets}/{first:yyyy-MM}");
        Assert.Equal(budget.StatusCode == HttpStatusCode.NotFound, period.Budget is null);
        if (period.Budget is not null)
        {
            var expected = await GetAsync<BudgetResponse>($"{Budgets}/{first:yyyy-MM}");
            Assert.Equal(expected.Items.Select(i => (i.CategoryId, i.Limit, i.Realized, i.Remaining, i.ConsumedPercent, i.Status)),
                period.Budget.Items.Select(i => (i.CategoryId, i.Limit, i.Realized, i.Remaining, i.ConsumedPercent, i.Status)));
            Assert.Equal(summary.Realized.Expenses, period.Budget.Realized + period.Budget.RealizedWithoutBudget);
        }

        var sources = await GetAsync<List<FinancialSourceResponse>>("/api/v1/financial-sources?includeArchived=true");
        var benefits = sources.Where(s => FinancialSourceTypes.Benefits.Contains(s.Type)).Sum(s => s.Balance);
        var available = current.Availability;
        Assert.Equal((sources.Sum(s => s.Balance), benefits, sources.Sum(s => s.Balance) - benefits),
            (available.SourcesTotal, available.Benefits.Total, available.FreeMoney.Total));

        var boxes = await GetAsync<List<SavingsBoxResponse>>(Boxes);
        Assert.Equal(boxes.Select(b => (b.Id, b.Balance, b.Goal)), current.SavingsBoxes.Items.Select(b => (b.Id, b.Balance, b.Goal)));
        Assert.Equal((boxes.Sum(b => b.Balance), current.SavingsBoxes.TotalReserved), (current.SavingsBoxes.TotalReserved, available.Reserved));

        var commitments = current.Commitments;
        var invoices = new List<CardInvoiceResponse>();
        foreach (var card in await GetAsync<List<CreditCardResponse>>($"{Cards}?includeArchived=true"))
        {
            invoices.AddRange(await GetAsync<List<CardInvoiceResponse>>($"{Cards}/{card.Id}/invoices"));
        }

        Assert.Equal((invoices.Sum(i => i.RemainingAmount), invoices.Count(i => i.RemainingAmount > 0m)),
            (commitments.CardInvoices.Total, commitments.CardInvoices.Count));
        var plans = await GetAsync<InstallmentSummaryResponse>($"{Plans}/summary");
        Assert.Equal((plans.Remaining, plans.OpenInstallments, plans.OverdueAmount),
            (commitments.Installments.Total, commitments.Installments.Count, commitments.Installments.OverdueTotal));
        var pending = new List<PFM.Application.Transactions.TransactionResponse>();
        foreach (var recurrence in await GetAsync<List<RecurrenceResponse>>(Recurrences))
        {
            pending.AddRange((await GetAsync<List<OccurrenceResponse>>($"{Recurrences}/{recurrence.Id}/occurrences"))
                .Select(o => o.Transaction!).Where(t => t.Status == TransactionStatus.Pending));
        }

        Assert.Equal((pending.Where(t => t.Type == TransactionType.Expense).Sum(t => t.Amount), pending.Where(t => t.Type == TransactionType.Income).Sum(t => t.Amount)),
            (commitments.RecurringExpenses.Total, commitments.RecurringIncome.Total));

        var worth = await GetAsync<NetWorthResponse>(NetWorth);
        Assert.Equal((worth.NetWorth, worth.Assets.Total, worth.Liabilities.Total),
            (current.NetWorth.NetWorth, current.NetWorth.TotalAssets, current.NetWorth.TotalLiabilities));
        Assert.Equal(worth.Assets.Total - worth.Assets.CardCredits.Total - worth.Liabilities.OtherObligations.Total,
            available.SourcesTotal + available.Reserved);
        return overview;
    }

    private static void AssertEmpty(DashboardOverviewResponse overview)
    {
        var (period, current) = (overview.Period, overview.Current);
        var zero = new RealizedSummary(0m, 0m, 0m);
        Assert.Equal((zero, new PendingSummary(0m, 0m), zero), (period.Summary.Realized, period.Summary.Pending, period.Summary.Previous.Realized));
        Assert.Null(period.Budget);
        Assert.Equal((0m, 0m), (current.Availability.SourcesTotal, current.Availability.Reserved));
        Assert.Empty(current.Availability.FreeMoney.Sources);
        Assert.Empty(current.Availability.Benefits.Sources);
        CommitmentGroup[] groups =
            [current.Commitments.CardInvoices, current.Commitments.Installments, current.Commitments.RecurringExpenses, current.Commitments.RecurringIncome];
        Assert.All(groups, g => Assert.Equal((0m, 0, 0), (g.Total, g.Count, g.Items.Count)));
        Assert.Equal((0m, 0), (current.SavingsBoxes.TotalReserved, current.SavingsBoxes.ActiveBoxes));
        Assert.Equal(new DashboardNetWorth(0m, 0m, 0m, null), current.NetWorth);
    }

    /// <summary>Um pouco de cada módulo. <paramref name="number"/> diferencia os nomes, para poder repetir.</summary>
    private async Task FullScenarioAsync(int number)
    {
        await AdjustAsync(5_000m, date: D(2026, 5, 1));
        await AdjustAsync(100m, await CreateSourceAsync(Alice, $"VR {number}", "MealVoucher"));
        await DepositAsync(await BoxAsync($"Caixinha {number}", 10m, target: 500m), 100m);
        var card = await CardAsync($"Cartão {number}");
        await BuyAsync(card, 300m, installments: 3);
        await PayInvoiceAsync(card, 50m);
        await PlanAsync(200m, 2, Today);
        await RecurrenceAsync("Expense", 30m, Today, "Internet");
        await RecurrenceAsync("Income", 900m, Today, "Salário");
        await AssertStatusAsync(await Alice.Client.PutAsJsonAsync($"{Budgets}/2026-06",
            new { items = new[] { new { categoryId = Alimentacao, amount = 400m } } }), HttpStatusCode.OK);
        using var snapshot = await PostAsync($"{NetWorth}/snapshots", new { month = "2026-05" });
        Assert.True(snapshot.IsSuccessStatusCode); // 201 na primeira vez, 200 nas outras
    }

    private Task<MonthlySummaryResponse> SummaryAsync(DateOnly month) =>
        GetAsync<MonthlySummaryResponse>($"/api/v1/reports/monthly-summary?year={month.Year}&month={month.Month}");

    private async Task AdjustAsync(decimal amount, Guid? source = null, DateOnly? date = null) => await AssertStatusAsync(
        await PostAsync(Transactions, new { type = "Adjustment", amount, date = date ?? Today, sourceId = source ?? Bank }), HttpStatusCode.Created);

    private async Task<Guid> BoxAsync(string name, decimal initial, decimal? target = null) => await IdOfAsync(await PostAsync(Boxes, initial == 0m
        ? new { name, targetAmount = target }
        : (object)new { name, targetAmount = target, initialBalance = initial, initialBalanceOutsideSources = true }));

    private async Task DepositAsync(Guid box, decimal amount) =>
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box}/deposits", new { amount, sourceId = Bank }), HttpStatusCode.Created);

    private async Task<Guid> CardAsync(string name = "Nubank") =>
        await IdOfAsync(await PostAsync(Cards, new { name, limit = 10_000m, closingDay = 25, dueDay = 5 }));

    private async Task<Guid> BuyAsync(Guid card, decimal totalAmount, DateOnly? date = null, int installments = 1) =>
        (await ReadAsync<CardPurchaseDetailResponse>(await PostAsync($"{Cards}/{card}/purchases",
            new { description = "Compra", totalAmount, date = date ?? Today, categoryId = Alimentacao, installments }), HttpStatusCode.Created)).Purchase.Id;

    /// <summary>Paga a fatura mais antiga que ainda deve.</summary>
    private async Task PayInvoiceAsync(Guid card, decimal amount)
    {
        var invoice = (await GetAsync<List<CardInvoiceResponse>>($"{Cards}/{card}/invoices")).First(i => i.RemainingAmount > 0m);
        await AssertStatusAsync(await PostAsync($"{Cards}/{card}/invoices/{invoice.Id}/payments", new { sourceId = Bank, amount }), HttpStatusCode.Created);
    }

    private async Task<Guid> PlanAsync(decimal totalAmount, int installments, DateOnly firstDueDate) =>
        (await ReadAsync<InstallmentPlanDetailResponse>(await PostAsync(Plans,
            new { description = "Curso", totalAmount, installments, firstDueDate, categoryId = Lazer, sourceId = Bank }), HttpStatusCode.Created)).Plan.Id;

    private async Task<Guid> RecurrenceAsync(string type, decimal amount, DateOnly startDate, string? description, string frequency = "Monthly") =>
        await IdOfAsync(await PostAsync(Recurrences, new
        {
            type, amount, description, sourceId = Bank, categoryId = type == "Income" ? Salario : Moradia, frequency, startDate,
        }));

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response) =>
        (await ReadAsync<JsonElement>(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
}
