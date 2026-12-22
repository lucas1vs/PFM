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
    public async Task Cartao_EstornoDaCompra_AbateADivida()
    {
        await AdjustAsync(1_000m);
        var card = await CardAsync();
        var old = await BuyAsync(card, 100m, D(2026, 5, 10));

        // A fatura de maio continua a pagar, mas o estorno em junho zera o que se deve no cartão.
        await RefundAsync(card, old);
        Assert.Equal((1_000m, 0m, 1_000m), await SummaryAsync());

        // Pagá-la mesmo assim troca dinheiro por crédito: o patrimônio não muda.
        await PayInvoiceAsync(card, 100m);
        Assert.Equal((1_000m, 0m, 1_000m), await SummaryAsync());
        Assert.Equal(100m, (await NetWorthAsync()).Assets.CardCredits.Total);
    }

    [Fact]
    public async Task CreditoNoCartao_SemDivida_EhAtivo_SeparadoDoBanco()
    {
        await AdjustAsync(1_080m);
        var card = await CardAsync();
        await CreditAsync(card, 80m);

        var result = await NetWorthAsync();

        Assert.Equal((1_000m, 80m, 1_080m, 0m, 1_080m),
            (result.Assets.GeneralMoney.Total, result.Assets.CardCredits.Total, result.Assets.Total, result.Liabilities.Total, result.NetWorth));
        Assert.Equal((card, "Nubank", 80m), Assert.Single(result.Assets.CardCredits.Items) is var item ? (item.Id, item.Name, item.Amount) : default);
    }

    [Fact]
    public async Task CartaoComDivida_NaoTemCredito()
    {
        await AdjustAsync(1_000m);
        await BuyAsync(await CardAsync(), 200m);

        var result = await NetWorthAsync();

        Assert.Empty(result.Assets.CardCredits.Items);
        Assert.Equal((1_000m, 200m, 800m), (result.Assets.Total, result.Liabilities.CreditCards.Total, result.NetWorth));
    }

    [Fact]
    public async Task CreditoDeUmCartao_NaoCompensaADividaDoOutro()
    {
        await AdjustAsync(1_080m);
        await CreditAsync(await CardAsync(), 80m);
        await BuyAsync(await CardAsync("Outro"), 200m);

        var result = await NetWorthAsync();

        Assert.Equal(("Nubank", 80m), Assert.Single(result.Assets.CardCredits.Items) is var credit ? (credit.Name, credit.Amount) : default);
        Assert.Equal(("Outro", 200m), Assert.Single(result.Liabilities.CreditCards.Items) is var debt ? (debt.Name, debt.Amount) : default);
        Assert.Equal((1_080m, 200m, 880m), (result.Assets.Total, result.Liabilities.Total, result.NetWorth));
    }

    [Fact]
    public async Task Credito_UsadoAosPoucos_ViraDividaSoQuandoAcaba_EOEstornoODevolve()
    {
        await AdjustAsync(1_080m);
        var card = await CardAsync();
        await CreditAsync(card, 80m);

        var purchase = await BuyAsync(card, 30m);
        Assert.Equal((1_050m, 0m, 1_050m), await SummaryAsync());
        Assert.Equal(50m, (await NetWorthAsync()).Assets.CardCredits.Total);

        await BuyAsync(card, 70m); // passa do crédito em 20
        Assert.Equal((1_000m, 20m, 980m), await SummaryAsync());

        await RefundAsync(card, purchase); // e volta a sobrar 10
        Assert.Equal((1_010m, 0m, 1_010m), await SummaryAsync());
        Assert.Equal(10m, (await NetWorthAsync()).Assets.CardCredits.Total);
    }

    [Fact]
    public async Task PagarFatura_EEstornarOPagamento_NaoMudamOPatrimonio_ComCreditoOuSem()
    {
        await AdjustAsync(1_000m);
        var card = await CardAsync();
        var purchase = await BuyAsync(card, 100m);
        Assert.Equal((1_000m, 100m, 900m), await SummaryAsync());
        var payment = await PayInvoiceAsync(card, 100m);
        Assert.Equal((900m, 0m, 900m), await SummaryAsync());

        await RefundAsync(card, purchase); // só o estorno da compra devolve patrimônio
        Assert.Equal((1_000m, 0m, 1_000m), await SummaryAsync());
        await ReverseAsync(payment); // o crédito volta a ser dinheiro no banco
        Assert.Equal((1_000m, 0m, 1_000m), await SummaryAsync());
        Assert.Empty((await NetWorthAsync()).Assets.CardCredits.Items);
    }

    [Fact]
    public async Task Credito_FicaNoRegistroDoMes_ENaCorrecao()
    {
        await AdjustAsync(1_080m, date: D(2026, 5, 1));
        var card = await CardAsync();
        Clock.Set(2026, 5, 20);
        await CreditAsync(card, 80m);
        Clock.Set(2026, 6, 15);

        var values = (await GenerateAsync("2026-05")).Values;
        Assert.Equal((1_000m, 80m, 1_080m, 1_080m), (values.GeneralMoney, values.CardCredits, values.TotalAssets, values.NetWorth));

        await BuyAsync(card, 30m, D(2026, 5, 25));
        var corrected = await CorrectAsync("2026-05", "Compra esquecida");
        Assert.Equal((50m, 1_050m, 80m), (corrected.Values.CardCredits, corrected.Values.NetWorth, corrected.Original.CardCredits));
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
    public async Task Consultar_NaoCriaRegistro_NemMudaMovimentacoesOuSaldos()
    {
        await AdjustAsync(1_000m, date: D(2026, 5, 10));
        await EntryAsync("Expense", 50m, Today, pending: true);
        await DepositAsync(await BoxAsync("Reserva", 0m), 100m);
        var card = await CardAsync();
        await BuyAsync(card, 300m);
        await PayInvoiceAsync(card, 100m);
        await PlanAsync(200m, 2, Today);
        string[] routes =
            [$"{Transactions}?from=2026-01-01&to=2026-12-31", "/api/v1/financial-sources", Boxes, Cards, $"{Cards}/{card}/invoices", Plans];
        var before = await ContentsAsync();

        await AssertStatusAsync(await Alice.Client.GetAsync(Route), HttpStatusCode.OK);

        Assert.Equal(before, await ContentsAsync());
        Assert.Empty(await HistoryAsync("2026-01", "2026-12"));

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

    // ---------- Consistência com gravação simultânea ----------

    /// <summary>
    /// A geração para depois de cada uma das consultas que somam lançamentos, e outra requisição tenta gravar naquele instante.
    /// O registro precisa ser o de antes ou o de depois da gravação, inteiro.
    /// </summary>
    [Theory]
    [InlineData("fatura", 1)]
    [InlineData("fatura", 2)]
    [InlineData("fatura", 3)]
    [InlineData("caixinha", 1)]
    [InlineData("caixinha", 2)]
    [InlineData("parcela", 1)]
    [InlineData("parcela", 2)]
    [InlineData("parcela", 3)]
    public async Task Registrar_ComGravacaoNoMeio_NuncaMisturaDoisMomentos(string movement, int afterQuery)
    {
        var (write, before, after) = await ConcurrentScenarioAsync(movement);

        var generation = await RunWithWriteInTheMiddleAsync(() => PostAsync(Snapshots, new { month = "2026-05" }), write, afterQuery);

        var snapshot = await ReadAsync<NetWorthSnapshotResponse>(generation, HttpStatusCode.Created);
        Assert.Contains(Parts(snapshot.Values), new[] { before, after });

        // A gravação que esperou não se perdeu: o estado final é o de depois dela.
        Assert.Equal(after, Parts(await CurrentValuesAsync()));
    }

    [Theory]
    [InlineData("fatura", 1)]
    [InlineData("caixinha", 1)]
    [InlineData("parcela", 2)]
    public async Task Corrigir_ComGravacaoNoMeio_NuncaMisturaDoisMomentos(string movement, int afterQuery)
    {
        await AdjustAsync(1m, date: D(2026, 5, 1));
        await GenerateAsync("2026-05");
        var (write, before, after) = await ConcurrentScenarioAsync(movement);

        var correction = await RunWithWriteInTheMiddleAsync(() => PostAsync($"{Snapshots}/2026-05/corrections"), write, afterQuery);

        var snapshot = await ReadAsync<NetWorthSnapshotResponse>(correction, HttpStatusCode.Created);
        Assert.Contains(Parts(snapshot.Values), new[] { before, after });
        Assert.Equal(1m, snapshot.Original.NetWorth);
    }

    [Theory]
    [InlineData("fatura", 1)]
    [InlineData("fatura", 2)]
    [InlineData("fatura", 3)]
    [InlineData("caixinha", 1)]
    [InlineData("caixinha", 2)]
    [InlineData("parcela", 1)]
    [InlineData("parcela", 2)]
    [InlineData("parcela", 3)]
    public async Task Consultar_ComGravacaoNoMeio_NuncaMisturaDoisMomentos(string movement, int afterQuery)
    {
        var (write, before, after) = await ConcurrentScenarioAsync(movement);

        var query = await RunWithWriteInTheMiddleAsync(() => Alice.Client.GetAsync(Route), write, afterQuery);

        var current = Values(await ReadAsync<NetWorthResponse>(query, HttpStatusCode.OK));
        Assert.Contains(Parts(current), new[] { before, after });
        Assert.Equal(before.Money + before.Boxes - before.Cards - before.Plans, current.NetWorth); // nenhuma das três muda o patrimônio

        // A gravação que esperou não se perdeu, e a consulta não registrou nada.
        Assert.Equal(after, Parts(await CurrentValuesAsync()));
        Assert.Empty(await HistoryAsync("2026-01", "2026-12"));
    }

    /// <summary>Tudo em maio: banco com 5.000, compra de 1.000, caixinha vazia e parcelas de 100; e a gravação que vai concorrer.</summary>
    private async Task<(Func<Task<HttpResponseMessage>> Write, SheetParts Before, SheetParts After)> ConcurrentScenarioAsync(string movement)
    {
        await AdjustAsync(5_000m, date: D(2026, 5, 1));
        var card = await CardAsync();
        await BuyAsync(card, 1_000m, D(2026, 5, 10));
        var box = await BoxAsync("Reserva", 0m);
        var plan = await PlanAsync(200m, 2, D(2026, 5, 10));
        var invoice = (await GetAsync<List<CardInvoiceResponse>>($"{Cards}/{card}/invoices")).First(i => i.RemainingAmount > 0m);
        var before = Parts(await CurrentValuesAsync());
        var date = D(2026, 5, 20);
        return movement switch
        {
            "fatura" => (() => PostAsync($"{Cards}/{card}/invoices/{invoice.Id}/payments", new { sourceId = Bank, amount = 1_000m, date }),
                before, before with { Money = before.Money - 1_000m, Cards = 0m }),
            "caixinha" => (() => PostAsync($"{Boxes}/{box}/deposits", new { sourceId = Bank, amount = 700m, date }),
                before, before with { Money = before.Money - 700m, Boxes = 700m }),
            _ => (() => PostAsync($"{Plans}/{plan}/installments/1/pay", new { date }),
                before, before with { Money = before.Money - 100m, Plans = 100m }),
        };
    }

    /// <summary>
    /// Para a leitura depois da consulta indicada, dispara a gravação e só então deixa a leitura seguir. A gravação termina
    /// nesse intervalo (se nada a segura) ou fica esperando a leitura; os dois casos precisam dar um registro consistente.
    /// </summary>
    private async Task<HttpResponseMessage> RunWithWriteInTheMiddleAsync(
        Func<Task<HttpResponseMessage>> read, Func<Task<HttpResponseMessage>> write, int afterQuery)
    {
        var (paused, release) = PauseAfterQuery("[Transactions]", afterQuery);
        var reading = read();
        await paused.WaitAsync(TimeSpan.FromSeconds(30));
        var writing = write();
        await Task.WhenAny(writing, Task.Delay(TimeSpan.FromSeconds(1)));
        release.SetResult();
        await AssertStatusAsync(await writing, HttpStatusCode.Created);
        return await reading;
    }

    private sealed record SheetParts(decimal Money, decimal Boxes, decimal Cards, decimal Plans);

    private static SheetParts Parts(NetWorthValues v) => new(v.GeneralMoney, v.SavingsBoxes, v.CreditCards, v.InstallmentPlans);

    /// <summary>A situação de hoje, na forma de um registro. Nestes cenários nada é de junho, então é igual à do fim de maio.</summary>
    private async Task<NetWorthValues> CurrentValuesAsync() => Values(await NetWorthAsync());

    private static NetWorthValues Values(NetWorthResponse response)
    {
        var (_, netWorth, a, l) = response;
        return new NetWorthValues(a.GeneralMoney.Total, a.Benefits.Total, a.SavingsBoxes.Total, a.CardCredits.Total, a.Total,
            l.CreditCards.Total, l.InstallmentPlans.Total, l.OtherObligations.Total, l.Total, netWorth);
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
            [assets.GeneralMoney, assets.Benefits, assets.SavingsBoxes, assets.CardCredits, liabilities.CreditCards, liabilities.InstallmentPlans, liabilities.OtherObligations];
        Assert.All(groups, g => Assert.Equal(g.Total, g.Items.Sum(i => i.Amount)));
        Assert.Equal(assets.Total, groups[..4].Sum(g => g.Total));
        Assert.Equal(liabilities.Total, groups[4..].Sum(g => g.Total));
        Assert.Equal(result.NetWorth, assets.Total - liabilities.Total);
        var ids = groups.SelectMany(g => g.Items).Select(i => i.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var sources = (await GetAsync<List<FinancialSourceResponse>>("/api/v1/financial-sources?includeArchived=true")).Sum(s => s.Balance);
        var boxes = (await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true")).Sum(b => b.Balance);
        var used = (await GetAsync<List<CreditCardResponse>>($"{Cards}?includeArchived=true")).Select(c => (c.Id, c.UsedLimit)).ToList();
        Assert.Equal(used.Where(c => c.UsedLimit > 0m).Order(), liabilities.CreditCards.Items.Select(i => (i.Id, i.Amount)).Order());
        Assert.Equal(used.Where(c => c.UsedLimit < 0m).Order(), assets.CardCredits.Items.Select(i => (i.Id, -i.Amount)).Order());
        var plans = (await GetAsync<List<InstallmentPlanResponse>>(Plans)).Sum(p => p.Amounts.Remaining);
        Assert.Equal((sources, boxes, plans),
            (assets.GeneralMoney.Total + assets.Benefits.Total - liabilities.OtherObligations.Total, assets.SavingsBoxes.Total,
                liabilities.InstallmentPlans.Total));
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

    /// <summary>Deixa o cartão com crédito: compra, paga a fatura e estorna a compra.</summary>
    private async Task CreditAsync(Guid card, decimal amount)
    {
        var day = D(Clock.GetUtcNow().Year, Clock.GetUtcNow().Month, Clock.GetUtcNow().Day);
        var purchase = await BuyAsync(card, amount, day);
        await PayInvoiceAsync(card, amount);
        await RefundAsync(card, purchase);
    }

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
