using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.Application.CreditCards;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Domain.Accounts;
using PFM.Domain.NetWorth;
using PFM.Tests.Api.Planning;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Reports;

/// <summary>
/// Patrimônio líquido pela API real, com SQL Server real: cálculo com todos os módulos, registros mensais, correções,
/// concorrência e isolamento. Toda leitura do cálculo confere também com os saldos, limites e restantes das outras rotas.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class NetWorthEndpointsTests(SqlServerFixture database) : PlanningApiTest(database)
{
    private const string Route = "/api/v1/reports/net-worth";
    private const string Snapshots = $"{Route}/snapshots";
    private const string Boxes = "/api/v1/savings-boxes";
    private const string Cards = "/api/v1/credit-cards";

    private static readonly DateOnly Today = D(2026, 6, 15);

    // ---------- Cálculo ----------

    [Fact]
    public async Task SemMovimentacoes_TudoZero_NaDataDeHoje()
    {
        var empty = await NetWorthAsync();

        Assert.Equal((Today, 0m, 0m, 0m), (empty.ReferenceDate, empty.Assets.Total, empty.Liabilities.Total, empty.NetWorth));
        Assert.Empty(empty.Assets.GeneralMoney.Items);
    }

    [Fact]
    public async Task ExemploDaEspecificacao_PagarAFatura_NaoMudaOPatrimonio_NemDuplicaADespesa()
    {
        await AdjustAsync(5_000m);
        await BoxAsync("Reserva", 500m);
        var card = await CardAsync();
        await BuyAsync(card, 1_000m);
        Assert.Equal((5_500m, 1_000m, 4_500m), await SummaryAsync());
        var expenses = await ExpensesAsync(2026, 6);

        await PayInvoiceAsync(card, 1_000m);

        Assert.Equal((4_500m, 0m, 4_500m), await SummaryAsync());
        Assert.Equal((1_000m, 1_000m), (expenses, await ExpensesAsync(2026, 6)));
    }

    [Fact]
    public async Task Confirmados_Contam_PrevistosECanceladosNao()
    {
        await AdjustAsync(1_000m);
        await IncomeAsync(200m, Today);
        await ExpenseAsync(50m, Today);
        Assert.Equal((1_150m, 0m, 1_150m), await SummaryAsync());

        var pending = await EntryAsync("Expense", 500m, Today, pending: true);
        await EntryAsync("Income", 900m, D(2026, 7, 1), pending: true);
        var canceled = await EntryAsync("Expense", 70m, Today, pending: true);
        await AssertStatusAsync(await PostAsync($"{Transactions}/{canceled}/cancel"), HttpStatusCode.OK);
        Assert.Equal((1_150m, 0m, 1_150m), await SummaryAsync());

        await AssertStatusAsync(await PostAsync($"{Transactions}/{pending}/confirm"), HttpStatusCode.OK);
        Assert.Equal((650m, 0m, 650m), await SummaryAsync());
    }

    [Fact]
    public async Task Ativos_SeparadosPorGrupo_ComOQueCompoeCadaUm()
    {
        await AdjustAsync(1_000m);
        await AdjustAsync(100m, await CreateSourceAsync(Alice, "Carteira", "Cash"));
        await AdjustAsync(10m, await CreateSourceAsync(Alice, "Corretora", "Other"));
        await AdjustAsync(300m, await CreateSourceAsync(Alice, "VR", "MealVoucher"));
        await AdjustAsync(200m, await CreateSourceAsync(Alice, "VA", "FoodVoucher"));
        await AdjustAsync(50m, await CreateSourceAsync(Alice, "VT", "TransportVoucher"));
        await BoxAsync("Viagem", 80m);

        var result = await NetWorthAsync();

        Assert.Equal((1_110m, 550m, 80m, 1_740m),
            (result.Assets.GeneralMoney.Total, result.Assets.Benefits.Total, result.Assets.SavingsBoxes.Total, result.Assets.Total));
        Assert.Equal([("Banco", 1_000m, FinancialSourceType.BankAccount), ("Carteira", 100m, FinancialSourceType.Cash), ("Corretora", 10m, FinancialSourceType.Other)],
            result.Assets.GeneralMoney.Items.Select(i => (i.Name, i.Amount, i.SourceType!.Value)));
        Assert.Equal(["VA", "VR", "VT"], result.Assets.Benefits.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Caixinhas_IndependenteEIntegrada_NaoDuplicamODinheiro()
    {
        await AdjustAsync(1_000m);
        var independent = await BoxAsync("Independente", 0m);
        var linked = (await ReadAsync<SavingsBoxResponse>(
            await PostAsync(Boxes, new { name = "Integrada", linkedSourceId = Bank }), HttpStatusCode.Created)).Id;
        await DepositAsync(independent, 300m);
        await DepositAsync(linked, 200m);

        var result = await NetWorthAsync();
        Assert.Equal((500m, 500m, 1_000m), (result.Assets.GeneralMoney.Total, result.Assets.SavingsBoxes.Total, result.NetWorth));

        await AssertStatusAsync(await PostAsync($"{Boxes}/{linked}/withdrawals", new { amount = 150m }), HttpStatusCode.Created);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{independent}/transfers", new { destinationBoxId = linked, amount = 100m }), HttpStatusCode.Created);
        result = await NetWorthAsync();
        Assert.Equal((650m, 350m, 1_000m), (result.Assets.GeneralMoney.Total, result.Assets.SavingsBoxes.Total, result.NetWorth));
    }

    [Fact]
    public async Task PatrimonioNegativo_EContaNoVermelho_EhObrigacao()
    {
        await ExpenseAsync(300m, Today);
        await AdjustAsync(100m, await CreateSourceAsync(Alice, "Carteira", "Cash"));
        await BuyAsync(await CardAsync(), 50m);

        var result = await NetWorthAsync();

        Assert.Equal((100m, 350m, -250m), (result.Assets.Total, result.Liabilities.Total, result.NetWorth));
        Assert.Equal(("Banco", 300m), Assert.Single(result.Liabilities.OtherObligations.Items) is var item ? (item.Name, item.Amount) : default);
    }

    [Fact]
    public async Task FonteECartaoArquivados_ContinuamContando()
    {
        await AdjustAsync(100m);
        var card = await CardAsync();
        await BuyAsync(card, 30m);
        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{Bank}/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PostAsync($"{Cards}/{card}/archive"), HttpStatusCode.NoContent);

        Assert.Equal((100m, 30m, 70m), await SummaryAsync());
    }

    // ---------- Cartões ----------

    [Fact]
    public async Task Cartao_CompraParcelada_CiclosDiferentes_PagamentoParcialEEstorno()
    {
        await AdjustAsync(5_000m);
        var card = await CardAsync();
        await BuyAsync(card, 100m, D(2026, 5, 10)); // fatura de maio, fechada
        await BuyAsync(card, 50m); // fatura aberta
        await BuyAsync(card, 1_200m, installments: 12); // a dívida toda, inclusive as faturas futuras
        Assert.Equal((5_000m, 1_350m, 3_650m), await SummaryAsync());

        var payment = await PayInvoiceAsync(card, 40m);
        Assert.Equal((4_960m, 1_310m, 3_650m), await SummaryAsync());
        await PayInvoiceAsync(card, 60m);
        Assert.Equal((4_900m, 1_250m, 3_650m), await SummaryAsync());

        await ReverseAsync(payment);
        Assert.Equal((4_940m, 1_290m, 3_650m), await SummaryAsync());
        Assert.Equal(1_290m, Assert.Single((await NetWorthAsync()).Liabilities.CreditCards.Items).Amount);
    }

    [Fact]
    public async Task Cartao_EstornoDaCompra_AbateADivida_EOCreditoFicaAParte()
    {
        await AdjustAsync(1_000m);
        var card = await CardAsync();
        var other = await CardAsync("Outro");
        await BuyAsync(other, 10m);
        var old = await BuyAsync(card, 100m, D(2026, 5, 10));

        // A fatura de maio continua a pagar, mas o estorno em junho zera o que se deve no cartão.
        await RefundAsync(card, old);
        Assert.Equal((1_000m, 10m, 990m), await SummaryAsync());

        // Paga e depois estornada: sobra crédito, que não é dinheiro disponível nem abate o outro cartão.
        await PayInvoiceAsync(card, 100m);
        var result = await NetWorthAsync();
        Assert.Equal((900m, 10m, 890m, 100m), (result.Assets.Total, result.Liabilities.Total, result.NetWorth, result.CardCredits.Total));
    }

    // ---------- Parcelamentos ----------

    [Fact]
    public async Task Parcelamento_SoAsParcelasEmAberto_NuncaOTotalOriginal()
    {
        await AdjustAsync(1_000m);
        var plan = await PlanAsync(400m, 4, D(2026, 6, 20));
        Assert.Equal((1_000m, 400m, 600m), await SummaryAsync());

        var payment = await PayInstallmentAsync(plan, 1);
        Assert.Equal((900m, 300m, 600m), await SummaryAsync());

        await AssertStatusAsync(await PostAsync($"{Plans}/{plan}/installments/2/cancel"), HttpStatusCode.OK);
        Assert.Equal((900m, 200m, 700m), await SummaryAsync());

        await ReverseAsync(payment);
        Assert.Equal((1_000m, 300m, 700m), await SummaryAsync());

        await AssertStatusAsync(await PostAsync($"{Plans}/{plan}/end"), HttpStatusCode.OK);
        Assert.Equal((1_000m, 0m, 1_000m), await SummaryAsync());

        // Pagas antes do PFM não são dívida; quitação com desconto zera o restante.
        var second = await PlanAsync(300m, 3, D(2026, 5, 20), paid: 1);
        Assert.Equal((1_000m, 200m, 800m), await SummaryAsync());
        await AssertStatusAsync(await PostAsync($"{Plans}/{second}/pay-off", new { amount = 150m }), HttpStatusCode.Created);
        Assert.Equal((850m, 0m, 850m), await SummaryAsync());
    }

    // ---------- Registros mensais ----------

    [Fact]
    public async Task Registrar_PrimeiroRegistro_201_ERepetir_200ComOMesmo_SemRecalcular()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        await IncomeAsync(500m, Today); // junho: fora do fim de maio

        using var response = await PostAsync(Snapshots, new { month = "2026-05" });
        var location = response.Headers.Location?.AbsolutePath;
        var created = await ReadAsync<NetWorthSnapshotResponse>(response, HttpStatusCode.Created);
        Assert.Equal($"{Snapshots}/2026-05", location);
        Assert.Equal(("2026-05", D(2026, 5, 31), Clock.GetUtcNow(), false, 1_000m),
            (created.Month, created.ReferenceDate, created.GeneratedAt, created.IsCorrected, created.Values.NetWorth));
        Assert.Equal(created.Original, created.Values);

        await ExpenseAsync(100m, D(2026, 5, 20)); // retroativo
        var again = await ReadAsync<NetWorthSnapshotResponse>(await PostAsync(Snapshots, new { month = "2026-05" }), HttpStatusCode.OK);
        Assert.Equal((created.Id, 1_000m), (again.Id, again.Values.NetWorth));
        Assert.Equal(1_000m, (await SnapshotAsync("2026-05")).Values.NetWorth);
        Assert.Single(await HistoryAsync("2026-01", "2026-12"));
    }

    [Fact]
    public async Task Registrar_DuasRequisicoesSimultaneas_UmRegistroSo_EAsDuasRespondemOMesmo()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));

        HoldNextSaves(2);
        var responses = await Task.WhenAll(PostAsync(Snapshots, new { month = "2026-05" }), PostAsync(Snapshots, new { month = "2026-05" }));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], responses.Select(r => r.StatusCode).Order());
        var ids = new List<Guid>();
        foreach (var response in responses)
        {
            ids.Add((await ReadAsync<NetWorthSnapshotResponse>(response, response.StatusCode)).Id);
        }

        Assert.Equal(Assert.Single(await HistoryAsync("2026-05", "2026-05")).Id, Assert.Single(ids.Distinct()));
    }

    [Fact]
    public async Task Registrar_MesAtualFuturoOuSemDados_Recusa_EMesInvalidoDa400()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));

        await AssertRuleAsync(await PostAsync(Snapshots, new { month = "2026-06" }), NetWorthSnapshot.MonthNotEndedMessage);
        await AssertRuleAsync(await PostAsync(Snapshots, new { month = "2026-07" }), NetWorthSnapshot.MonthNotEndedMessage);
        await AssertRuleAsync(await PostAsync(Snapshots, new { month = "2026-04" }), NetWorthSnapshot.NoDataMessage);
        foreach (var month in new[] { null, "", "2026-13", "05/2026", "1999-12" })
        {
            await AssertFieldAsync(await PostAsync(Snapshots, new { month }), "Month");
        }

        Assert.Empty(await HistoryAsync("2026-01", "2026-12"));
        await AssertStatusAsync(await Alice.Client.GetAsync($"{Snapshots}/2026-05"), HttpStatusCode.NotFound);
        await AssertStatusAsync(await PostAsync($"{Snapshots}/2026-05/corrections"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Registrar_MesSemMovimentacoes_RepeteASituacaoAnterior()
    {
        await AdjustAsync(1_000m, date: D(2026, 3, 10));

        Assert.Equal(1_000m, (await GenerateAsync("2026-05")).Values.NetWorth);
        Assert.Equal(1_000m, (await GenerateAsync("2026-04")).Values.NetWorth);
    }

    [Fact]
    public async Task Consultar_NuncaCriaRegistro()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        await NetWorthAsync();
        Assert.Empty(await HistoryAsync("2026-05", "2026-06"));
        Assert.Empty(await HistoryAsync("2026-05", "2026-06"));
    }

    [Fact]
    public async Task Historico_SoOPeriodo_EmOrdem_EPodeIrAteOFimDoAno()
    {
        await AdjustAsync(100m, date: D(2026, 2, 1));
        await IncomeAsync(10m, D(2026, 4, 5));
        foreach (var month in new[] { "2026-05", "2026-02", "2026-04" })
        {
            await GenerateAsync(month);
        }

        Assert.Equal([("2026-02", 100m), ("2026-04", 110m), ("2026-05", 110m)],
            (await HistoryAsync("2026-01", "2026-12")).Select(s => (s.Month, s.Values.NetWorth)));
        Assert.Equal(["2026-04"], (await HistoryAsync("2026-03", "2026-04")).Select(s => s.Month));

        await AssertFieldAsync(await Alice.Client.GetAsync($"{Route}/history"), "From");
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Route}/history?from=2026-01"), "To");
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Route}/history?to=2026-01"), "From");
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Route}/history?from=2026-05&to=2026-04"), "To");
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Route}/history?from=2020-01&to=2025-01"), "To");
    }

    [Fact]
    public async Task Correcao_Explicita_PreservaOOriginal_ENumeraCadaUma()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        var original = await GenerateAsync("2026-05");
        await AssertRuleAsync(await PostAsync($"{Snapshots}/2026-05/corrections"), NetWorthSnapshot.NothingToCorrectMessage);

        await ExpenseAsync(100m, D(2026, 5, 20));
        Clock.Set(2026, 6, 16);
        var corrected = await CorrectAsync("2026-05", "Mercado esquecido");
        Assert.Equal((original.Id, original.GeneratedAt, true, 900m, original.Values),
            (corrected.Id, corrected.GeneratedAt, corrected.IsCorrected, corrected.Values.NetWorth, corrected.Original));

        await IncomeAsync(30m, D(2026, 5, 21));
        await CorrectAsync("2026-05", null);
        var final = Assert.Single(await HistoryAsync("2026-05", "2026-05"));
        Assert.Equal((930m, 1_000m), (final.Values.NetWorth, final.Original.NetWorth));
        Assert.Equal([(1, "Mercado esquecido", 900m), (2, null, 930m)],
            final.Corrections.Select(c => (c.Number, c.Reason, c.Values.NetWorth)));
        Assert.Equal(Clock.GetUtcNow(), final.Corrections[0].CorrectedAt);

        await AssertFieldAsync(await PostAsync($"{Snapshots}/2026-05/corrections", new { reason = new string('x', 201) }), "Reason");
    }

    [Fact]
    public async Task Correcao_DuasSimultaneas_UmaPassa_EAOutraDa409()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        await GenerateAsync("2026-05");
        await ExpenseAsync(100m, D(2026, 5, 20));

        await AssertOneWinsAsync(() => PostAsync($"{Snapshots}/2026-05/corrections"), () => PostAsync($"{Snapshots}/2026-05/corrections"));

        Assert.Single((await SnapshotAsync("2026-05")).Corrections);
    }

    /// <summary>
    /// A situação vista em 31/05 é a registrada depois, mesmo com tudo o que mudou em junho: pagamentos, estornos,
    /// cancelamentos, mudança de valor de parcela e compromisso novo.
    /// </summary>
    [Fact]
    public async Task Registro_FeitoDepois_EhIgualAoQueSeViaNoFimDoMes()
    {
        Clock.Set(2026, 5, 20);
        await AdjustAsync(5_000m, date: D(2026, 5, 1));
        var box = await BoxAsync("Reserva", 500m, D(2026, 5, 2));
        var card = await CardAsync();
        var purchase = await BuyAsync(card, 1_200m, D(2026, 5, 10), installments: 3);
        var payment = await PayInvoiceAsync(card, 150m, D(2026, 5, 12));
        var plan = await PlanAsync(400m, 4, D(2026, 5, 20));
        var installment = await PayInstallmentAsync(plan, 1);
        var expense = await ExpenseAsync(80m, D(2026, 5, 15));
        Clock.Set(2026, 5, 31);
        var seen = await NetWorthAsync();
        Assert.Equal((5_170m, 1_350m), (seen.Assets.Total, seen.Liabilities.Total));

        Clock.Set(2026, 6, 15);
        await ReverseAsync(payment, Today);
        await ReverseAsync(installment, Today);
        await ReverseAsync(expense, Today);
        await PayInstallmentAsync(plan, 1);
        await ChangeInstallmentAsync(plan, 2, 500m);
        Clock.Set(2026, 6, 16);
        await ChangeInstallmentAsync(plan, 2, 700m); // vale a primeira mudança depois de maio, não a última
        await AssertStatusAsync(await PostAsync($"{Plans}/{plan}/installments/3/cancel"), HttpStatusCode.OK);
        await RefundAsync(card, purchase);
        await BuyAsync(card, 60m);
        await PlanAsync(90m, 3, D(2026, 6, 20));
        await DepositAsync(box, 40m);
        await IncomeAsync(900m, Today);

        var snapshot = await GenerateAsync("2026-05");
        Assert.Equal(
            (seen.Assets.GeneralMoney.Total, seen.Assets.SavingsBoxes.Total, seen.Liabilities.CreditCards.Total, seen.Liabilities.InstallmentPlans.Total, seen.NetWorth),
            (snapshot.Values.GeneralMoney, snapshot.Values.SavingsBoxes, snapshot.Values.CreditCards, snapshot.Values.InstallmentPlans, snapshot.Values.NetWorth));
        await NetWorthAsync(); // e a situação de hoje confere com as outras rotas
    }

    [Fact]
    public async Task CompromissoCadastradoDepois_ContaDesdeOPrimeiroVencimento()
    {
        await AdjustAsync(1_000m, date: D(2026, 4, 10));
        await PlanAsync(400m, 4, D(2026, 5, 20)); // cadastrado em junho

        Assert.Equal(0m, (await GenerateAsync("2026-04")).Values.InstallmentPlans);
        Assert.Equal((400m, 600m), (await GenerateAsync("2026-05")).Values is var may ? (may.InstallmentPlans, may.NetWorth) : default);
    }

    [Fact]
    public async Task Cancelamento_ValeAPartirDoDiaEmQueFoiFeito()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        var plan = await PlanAsync(200m, 2, D(2026, 5, 10));
        await AssertStatusAsync(await PostAsync($"{Plans}/{plan}/end"), HttpStatusCode.OK); // 15/06

        Assert.Equal(200m, (await GenerateAsync("2026-05")).Values.InstallmentPlans);
        Clock.Set(2026, 7, 1);
        Assert.Equal(0m, (await GenerateAsync("2026-06")).Values.InstallmentPlans);
    }

    // ---------- Segurança ----------

    [Fact]
    public async Task OutroUsuario_NaoVeNemAlteraNada()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        await BuyAsync(await CardAsync(), 100m, D(2026, 5, 10));
        await PlanAsync(100m, 2, D(2026, 5, 10));
        await GenerateAsync("2026-05");
        using var bob = await LoggedInSessionAsync();

        var empty = await ReadAsync<NetWorthResponse>(await bob.Client.GetAsync(Route), HttpStatusCode.OK);
        Assert.Equal((0m, 0m, 0m), (empty.Assets.Total, empty.Liabilities.Total, empty.NetWorth));
        Assert.Empty(await ReadAsync<List<NetWorthSnapshotResponse>>(await bob.Client.GetAsync($"{Route}/history?from=2026-01&to=2026-12"), HttpStatusCode.OK));
        await AssertStatusAsync(await bob.Client.GetAsync($"{Snapshots}/2026-05"), HttpStatusCode.NotFound);
        await AssertStatusAsync(await bob.Client.PostAsJsonAsync($"{Snapshots}/2026-05/corrections", new { }), HttpStatusCode.NotFound);

        // Dono no corpo ou na consulta é ignorado: Bob não tem dados, e o registro da Alice não muda.
        var alice = (await SnapshotAsync("2026-05")).Id;
        await AssertRuleAsync(await bob.Client.PostAsJsonAsync(Snapshots, new { month = "2026-05", userId = alice, id = alice }), NetWorthSnapshot.NoDataMessage);
        Assert.Equal(800m, (await SnapshotAsync("2026-05")).Values.NetWorth);
    }

    [Fact]
    public async Task SemLogin_401_ESemCsrf_400()
    {
        using var anonymous = CreateAnonymousSession();
        await anonymous.RefreshCsrfAsync();
        foreach (var url in new[] { Route, $"{Route}/history?from=2026-01&to=2026-02", $"{Snapshots}/2026-05" })
        {
            await AssertStatusAsync(await anonymous.Client.GetAsync(url), HttpStatusCode.Unauthorized);
        }

        await AssertStatusAsync(await anonymous.Client.PostAsJsonAsync(Snapshots, new { month = "2026-05" }), HttpStatusCode.Unauthorized);
        await AssertStatusAsync(await anonymous.Client.PostAsJsonAsync($"{Snapshots}/2026-05/corrections", new { }), HttpStatusCode.Unauthorized);

        await AdjustAsync(1m, date: D(2026, 5, 10));
        Alice.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        await AssertStatusAsync(await PostAsync(Snapshots, new { month = "2026-05" }), HttpStatusCode.BadRequest);
        Assert.Empty(await HistoryAsync("2026-05", "2026-05"));
    }

    // ---------- Apoio ----------

    /// <summary>A situação de hoje, conferida por dentro (grupos e itens) e contra as rotas de cada módulo.</summary>
    private async Task<NetWorthResponse> NetWorthAsync()
    {
        var result = await GetAsync<NetWorthResponse>(Route);
        var (assets, liabilities) = (result.Assets, result.Liabilities);
        NetWorthGroup[] groups =
            [assets.GeneralMoney, assets.Benefits, assets.SavingsBoxes, liabilities.CreditCards, liabilities.InstallmentPlans, liabilities.OtherObligations];
        Assert.All(groups, g => Assert.Equal(g.Total, g.Items.Sum(i => i.Amount)));
        Assert.Equal(assets.Total, groups[..3].Sum(g => g.Total));
        Assert.Equal(liabilities.Total, groups[3..].Sum(g => g.Total));
        Assert.Equal(result.NetWorth, assets.Total - liabilities.Total);
        var ids = groups.SelectMany(g => g.Items).Select(i => i.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var sources = (await GetAsync<List<FinancialSourceResponse>>("/api/v1/financial-sources?includeArchived=true")).Sum(s => s.Balance);
        var boxes = (await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true")).Sum(b => b.Balance);
        var cards = (await GetAsync<List<CreditCardResponse>>($"{Cards}?includeArchived=true")).Sum(c => Math.Max(0m, c.UsedLimit));
        var plans = (await GetAsync<List<InstallmentPlanResponse>>(Plans)).Sum(p => p.Amounts.Remaining);
        Assert.Equal((sources, boxes, cards, plans),
            (assets.GeneralMoney.Total + assets.Benefits.Total - liabilities.OtherObligations.Total, assets.SavingsBoxes.Total,
                liabilities.CreditCards.Total, liabilities.InstallmentPlans.Total));
        return result;
    }

    private async Task<(decimal Assets, decimal Liabilities, decimal NetWorth)> SummaryAsync() =>
        await NetWorthAsync() is var r ? (r.Assets.Total, r.Liabilities.Total, r.NetWorth) : default;

    private async Task<Guid> AdjustAsync(decimal amount, Guid? source = null, DateOnly? date = null) =>
        await IdOfAsync(await PostAsync(Transactions, new { type = "Adjustment", amount, date = date ?? Today, sourceId = source ?? Bank }));

    /// <summary>Caixinha independente, com dinheiro que não estava em nenhuma fonte.</summary>
    private async Task<Guid> BoxAsync(string name, decimal initial, DateOnly? date = null) =>
        await IdOfAsync(await PostAsync(Boxes, initial == 0m
            ? new { name }
            : (object)new { name, initialBalance = initial, initialBalanceOutsideSources = true, initialBalanceDate = date }));

    private async Task DepositAsync(Guid box, decimal amount) =>
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box}/deposits", new { amount, sourceId = Bank }), HttpStatusCode.Created);

    private async Task<Guid> CardAsync(string name = "Nubank") =>
        await IdOfAsync(await PostAsync(Cards, new { name, limit = 10_000m, closingDay = 25, dueDay = 5 }));

    private async Task<Guid> BuyAsync(Guid card, decimal totalAmount, DateOnly? date = null, int installments = 1) =>
        (await ReadAsync<CardPurchaseDetailResponse>(await PostAsync($"{Cards}/{card}/purchases",
            new { description = "Compra", totalAmount, date = date ?? Today, categoryId = Alimentacao, installments }), HttpStatusCode.Created)).Purchase.Id;

    private async Task RefundAsync(Guid card, Guid purchase) =>
        await AssertStatusAsync(await PostAsync($"{Cards}/{card}/purchases/{purchase}/refunds"), HttpStatusCode.Created);

    /// <summary>Paga a fatura mais antiga que ainda deve.</summary>
    private async Task<Guid> PayInvoiceAsync(Guid card, decimal amount, DateOnly? date = null)
    {
        var invoice = (await GetAsync<List<CardInvoiceResponse>>($"{Cards}/{card}/invoices")).First(i => i.RemainingAmount > 0m);
        return await IdOfAsync(await PostAsync($"{Cards}/{card}/invoices/{invoice.Id}/payments", new { sourceId = Bank, amount, date }));
    }

    private async Task<Guid> PlanAsync(decimal totalAmount, int installments, DateOnly firstDueDate, int? paid = null) =>
        (await ReadAsync<InstallmentPlanDetailResponse>(await PostAsync(Plans, new
        {
            description = "Curso", totalAmount, installments, firstDueDate, paidInstallments = paid, categoryId = Lazer, sourceId = Bank,
        }), HttpStatusCode.Created)).Plan.Id;

    private async Task<Guid> PayInstallmentAsync(Guid plan, int number) =>
        (await ReadAsync<PlanOperationResponse>(await PostAsync($"{Plans}/{plan}/installments/{number}/pay"), HttpStatusCode.Created)).TransactionId!.Value;

    private async Task ChangeInstallmentAsync(Guid plan, int number, decimal amount) => await AssertStatusAsync(
        await Alice.Client.PatchAsJsonAsync($"{Plans}/{plan}/installments", new { installments = new[] { new { number, amount } } }), HttpStatusCode.OK);

    private async Task<NetWorthSnapshotResponse> GenerateAsync(string month) =>
        await ReadAsync<NetWorthSnapshotResponse>(await PostAsync(Snapshots, new { month }), HttpStatusCode.Created);

    private async Task<NetWorthSnapshotResponse> CorrectAsync(string month, string? reason) =>
        await ReadAsync<NetWorthSnapshotResponse>(await PostAsync($"{Snapshots}/{month}/corrections", new { reason }), HttpStatusCode.Created);

    private Task<NetWorthSnapshotResponse> SnapshotAsync(string month) => GetAsync<NetWorthSnapshotResponse>($"{Snapshots}/{month}");

    private Task<List<NetWorthSnapshotResponse>> HistoryAsync(string from, string to) =>
        GetAsync<List<NetWorthSnapshotResponse>>($"{Route}/history?from={from}&to={to}");

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response) =>
        (await ReadAsync<JsonElement>(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
}
