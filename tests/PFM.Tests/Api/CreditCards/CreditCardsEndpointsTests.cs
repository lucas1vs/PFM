using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.CreditCards;
using PFM.Application.FinancialSources;
using PFM.Application.Reports;
using PFM.Application.Transactions;
using PFM.Domain.CreditCards;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.CreditCards;

/// <summary>
/// Cartões, compras, faturas e pagamentos pela API real, com SQL Server real (Testcontainers).
/// <para>
/// O relógio dos serviços de cartão e de lançamentos começa em 22/12/2026 e só anda quando o teste manda; o resto da
/// API usa o relógio real. <see cref="SaveInterceptor"/> segura duas gravações até as duas terem lido o banco (corrida
/// garantida, sem depender de sorte) ou falha num comando escolhido, no meio da gravação.
/// </para>
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CreditCardsEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/credit-cards";

    private static readonly Guid Alimentacao = GlobalId("Alimentação");
    private static readonly Guid Lazer = GlobalId("Lazer");
    private static readonly Guid Salario = GlobalId("Salário");

    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 22, 15, 0, 0, TimeSpan.Zero));
    private readonly SaveInterceptor _saves = new();
    private readonly CommandFailure _failure = new();
    private AuthApiFactory _factory = null!;
    private ApiSession _alice = null!;
    private Guid _bank;

    public async Task InitializeAsync()
    {
        _factory = new AuthApiFactory(database.ConnectionString, configureServices: services =>
        {
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CreditCardService>(p, (TimeProvider)_clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CardPurchaseService>(p, (TimeProvider)_clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CardInvoiceService>(p, (TimeProvider)_clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<TransactionService>(p, (TimeProvider)_clock));
            services.ConfigureDbContext<AppDbContext>(options => options
                .UseSqlServer(database.ConnectionString, sql => sql.MaxBatchSize(1))
                .AddInterceptors(_saves, _failure));
        });
        _alice = await LoggedInSessionAsync();
        _bank = await CreateSourceAsync(_alice);
    }

    public Task DisposeAsync()
    {
        _alice.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // ---------- Cartões ----------

    [Fact]
    public async Task Cartao_CriarEditarArquivarEReativar()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Route, new { name = " Nubank ", limit = 5000m, closingDay = 25, dueDay = 5 });
        var card = await ReadAsync<CreditCardResponse>(response, HttpStatusCode.Created);

        Assert.Equal($"{Route}/{card.Id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal(("Nubank", 5000m, 0m, 5000m, 25, 5, D(2026, 12, 25), D(2027, 1, 5)),
            (card.Name, card.Limit, card.UsedLimit, card.AvailableLimit, card.ClosingDay, card.DueDay, card.CurrentClosingDate, card.CurrentDueDate));

        var updated = await PatchAsync<CreditCardResponse>($"{Route}/{card.Id}", new { name = "Roxinho", limit = 800m });
        Assert.Equal(("Roxinho", 800m, 25), (updated.Name, updated.Limit, updated.ClosingDay));

        await NoContentAsync($"{Route}/{card.Id}/archive");
        Assert.Empty(await GetAsync<List<CreditCardResponse>>(Route));
        Assert.Single(await GetAsync<List<CreditCardResponse>>($"{Route}?includeArchived=true"));
        await AssertDetailAsync(await PostAsync($"{Route}/{card.Id}/archive", null), HttpStatusCode.UnprocessableEntity, "O cartão já está arquivado.");
        await NoContentAsync($"{Route}/{card.Id}/unarchive");
        Assert.Single(await GetAsync<List<CreditCardResponse>>(Route));
    }

    [Fact]
    public async Task Cartao_NomeRepetidoEntreAtivos_Da409()
    {
        var first = await CardAsync(name: "Nubank");
        await AssertStatusAsync(await PostAsync(Route, new { name = "NUBANK", limit = 1m, closingDay = 1, dueDay = 10 }), HttpStatusCode.Conflict);

        await NoContentAsync($"{Route}/{first.Id}/archive");
        await CardAsync(name: "nubank");
        await AssertDetailAsync(await PostAsync($"{Route}/{first.Id}/unarchive", null), HttpStatusCode.Conflict, CreditCardService.UnarchiveNameTakenMessage);
    }

    [Theory]
    [InlineData("""{ "limit": 10, "closingDay": 1, "dueDay": 10 }""", "Name", "Nome é obrigatório.")]
    [InlineData("""{ "name": "x", "closingDay": 1, "dueDay": 10 }""", "Limit", "Limite é obrigatório.")]
    [InlineData("""{ "name": "x", "limit": 0, "closingDay": 1, "dueDay": 10 }""", "Limit", "O valor deve ser maior que zero.")]
    [InlineData("""{ "name": "x", "limit": 1.234, "closingDay": 1, "dueDay": 10 }""", "Limit", "O valor deve ter no máximo 2 casas decimais.")]
    [InlineData("""{ "name": "x", "limit": 10, "dueDay": 10 }""", "ClosingDay", "Dia de fechamento é obrigatório.")]
    [InlineData("""{ "name": "x", "limit": 10, "closingDay": 32, "dueDay": 10 }""", "ClosingDay", "O dia deve ser de 1 a 31.")]
    [InlineData("""{ "name": "x", "limit": 10, "closingDay": 1, "dueDay": 0 }""", "DueDay", "O dia deve ser de 1 a 31.")]
    public async Task Cartao_DadosInvalidos_Da400(string body, string field, string message) =>
        await AssertFieldAsync(await PostRawAsync(Route, body), field, message);

    [Fact]
    public async Task MudarDias_MantemAFaturaAtual_EValeDaProximaEmDiante()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 300m, installments: 3);

        var updated = await PatchAsync<CreditCardResponse>($"{Route}/{card.Id}", new { closingDay = 10, dueDay = 17 });

        Assert.Equal((10, 17, D(2026, 12, 25), D(2027, 1, 5)), (updated.ClosingDay, updated.DueDay, updated.CurrentClosingDate, updated.CurrentDueDate));
        var invoices = await InvoicesAsync(card.Id);
        Assert.Equal([(D(2026, 12, 25), D(2027, 1, 5)), (D(2027, 1, 10), D(2027, 1, 17)), (D(2027, 2, 10), D(2027, 2, 17))],
            invoices.Select(i => (i.ClosingDate, i.DueDate)));

        // Compra antiga esquecida: continua no ciclo que valia na época.
        var late = await BuyAsync(card.Id, 10m, D(2026, 11, 20));
        Assert.Equal(D(2026, 11, 25), late.Installments.Single().ClosingDate);
    }

    // ---------- Fatura do ciclo atual ----------

    [Fact]
    public async Task CartaoSemCompras_ListaAFaturaAtualZerada_SemGravarNada()
    {
        var card = await CardAsync();

        var invoice = (await InvoicesAsync(card.Id)).Single();
        await InvoicesAsync(card.Id);

        Assert.Equal(new CardInvoiceResponse(null, card.Id, D(2026, 11, 25), D(2026, 12, 25), D(2027, 1, 5),
            CardInvoiceStatus.Open, 0m, 0m, 0m, 0m, 0m, 0m, 0m), invoice);
        Assert.Equal(0, await SavedInvoicesAsync(card.Id));

        // A primeira compra grava a mesma fatura, que passa a ter id.
        await BuyAsync(card.Id, 10m);
        var saved = (await InvoicesAsync(card.Id)).Single();
        Assert.NotNull(saved.Id);
        Assert.Equal((invoice.StartDate, invoice.ClosingDate, invoice.DueDate), (saved.StartDate, saved.ClosingDate, saved.DueDate));
        Assert.Equal(1, await SavedInvoicesAsync(card.Id));
    }

    [Fact]
    public async Task CicloAtualSemMovimento_ApareceNaOrdem_ComOCreditoDaAnterior()
    {
        var card = await CardAsync();
        var purchase = await BuyAsync(card.Id, 100m);
        await PayAsync(card.Id, (await InvoicesAsync(card.Id)).Single().Id, 100m);
        await RefundAsync(card.Id, purchase.Purchase.Id, 30m);
        _clock.Set(2027, 1, 10);

        var invoices = await InvoicesAsync(card.Id);

        Assert.Equal([D(2026, 12, 25), D(2027, 1, 25)], invoices.Select(i => i.ClosingDate));
        Assert.Equal((CardInvoiceStatus.Paid, 30m), (invoices[0].Status, invoices[0].CreditToNext));
        Assert.Equal((null, CardInvoiceStatus.Open, 30m, -30m, 0m, 30m),
            (invoices[1].Id, invoices[1].Status, invoices[1].CreditFromPrevious, invoices[1].TotalAmount, invoices[1].RemainingAmount, invoices[1].CreditToNext));
        Assert.Equal(1, await SavedInvoicesAsync(card.Id));
    }

    [Fact]
    public async Task ViradaDoFechamento_AFaturaAtualVaziaPassaASerASeguinte()
    {
        var card = await CardAsync();

        _clock.Set(2026, 12, 24);
        Assert.Equal((D(2026, 11, 25), D(2026, 12, 25)), await CurrentAsync());
        _clock.Set(2026, 12, 25);
        Assert.Equal((D(2026, 12, 25), D(2027, 1, 25)), await CurrentAsync());

        // Com os dias trocados, a virada segue o fechamento novo só a partir do ciclo seguinte.
        await PatchAsync<CreditCardResponse>($"{Route}/{card.Id}", new { closingDay = 10, dueDay = 17 });
        _clock.Set(2027, 1, 24);
        Assert.Equal((D(2026, 12, 25), D(2027, 1, 25)), await CurrentAsync());
        _clock.Set(2027, 1, 25);
        Assert.Equal((D(2027, 1, 25), D(2027, 2, 10)), await CurrentAsync());

        async Task<(DateOnly, DateOnly)> CurrentAsync()
        {
            var invoice = (await InvoicesAsync(card.Id)).Single();
            Assert.Equal(CardInvoiceStatus.Open, invoice.Status);
            Assert.Equal(invoice.ClosingDate, (await GetAsync<CreditCardResponse>($"{Route}/{card.Id}")).CurrentClosingDate);
            return (invoice.StartDate, invoice.ClosingDate);
        }
    }

    [Fact]
    public async Task CicloAtualVazio_NaoMudaAsFaturasAnterioresNemAsFuturas()
    {
        // Só o ciclo de 25/01 a 24/02 fica vazio: compra antiga antes dele e, depois, uma com o relógio adiante.
        var card = await CardAsync();
        await BuyAsync(card.Id, 100m);
        _clock.Set(2027, 2, 26);
        await BuyAsync(card.Id, 60m, D(2027, 2, 26), installments: 2);
        var before = await InvoicesAsync(card.Id);
        Assert.Equal([D(2026, 12, 25), D(2027, 3, 25), D(2027, 4, 25)], before.Select(i => i.ClosingDate));

        _clock.Set(2027, 2, 10);
        var invoices = await InvoicesAsync(card.Id);

        Assert.Equal([D(2026, 12, 25), D(2027, 2, 25), D(2027, 3, 25), D(2027, 4, 25)], invoices.Select(i => i.ClosingDate));
        Assert.Equal([CardInvoiceStatus.Overdue, CardInvoiceStatus.Open, CardInvoiceStatus.Upcoming, CardInvoiceStatus.Upcoming], invoices.Select(i => i.Status));
        Assert.Equal([100m, 0m, 30m, 30m], invoices.Select(i => i.RemainingAmount));
        Assert.Null(invoices[1].Id);
        Assert.Equal(before.Select(i => i.Id), invoices.Where(i => i.Id is not null).Select(i => i.Id));
        Assert.Equal(3, await SavedInvoicesAsync(card.Id));
    }

    /// <summary>Faturas gravadas do cartão, direto na tabela.</summary>
    private async Task<int> SavedInvoicesAsync(Guid cardId)
    {
        await using var context = database.CreateContext(null);
        return await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM CardInvoices WHERE CardId = {cardId}").SingleAsync();
    }

    // ---------- Compras ----------

    [Fact]
    public async Task CompraAVista_EhDespesa_OcupaLimite_ENaoMexeNoSaldo()
    {
        var card = await CardAsync(limit: 1000m);

        var purchase = await BuyAsync(card.Id, 250m);

        Assert.Equal((250m, 0m, 1, Alimentacao), (purchase.Purchase.TotalAmount, purchase.Purchase.RefundedAmount, purchase.Purchase.InstallmentCount, purchase.Purchase.CategoryId));
        Assert.Equal((1, 250m, D(2026, 12, 25)), (purchase.Installments.Single().Number, purchase.Installments.Single().Amount, purchase.Installments.Single().ClosingDate));
        Assert.Equal(0m, await BalanceAsync());
        Assert.Equal((250m, 750m), await LimitAsync(card.Id));
        Assert.Equal(250m, await ExpensesAsync(2026, 12));
        Assert.Equal(0, (await GetAsync<PagedResponse<TransactionResponse>>("/api/v1/transactions?from=2026-12-01&to=2026-12-31")).TotalCount);
    }

    [Fact]
    public async Task CompraParcelada_DespesaInteiraNoMesDaCompra_EParcelasNasFaturasSeguintes()
    {
        var card = await CardAsync();

        await BuyAsync(card.Id, 100m, installments: 3);

        Assert.Equal((100m, 4900m), await LimitAsync(card.Id));
        Assert.Equal((100m, 0m, 0m), (await ExpensesAsync(2026, 12), await ExpensesAsync(2027, 1), await ExpensesAsync(2027, 2)));
        var invoices = await InvoicesAsync(card.Id);
        Assert.Equal([33.34m, 33.33m, 33.33m], invoices.Select(i => i.TotalAmount));
        Assert.Equal([CardInvoiceStatus.Open, CardInvoiceStatus.Upcoming, CardInvoiceStatus.Upcoming], invoices.Select(i => i.Status));
    }

    [Fact]
    public async Task CompraNoDiaDoFechamento_VaiParaAFaturaSeguinte()
    {
        _clock.Set(2026, 12, 25);
        var card = await CardAsync();

        Assert.Equal(D(2026, 12, 25), (await BuyAsync(card.Id, 10m, D(2026, 12, 24))).Installments.Single().ClosingDate);
        Assert.Equal(D(2027, 1, 25), (await BuyAsync(card.Id, 10m, D(2026, 12, 25))).Installments.Single().ClosingDate);
    }

    [Fact]
    public async Task CompraAcimaDoLimite_Da422_ENaoGravaNada()
    {
        var card = await CardAsync(limit: 100m);
        await BuyAsync(card.Id, 60m);

        await AssertDetailAsync(await PostAsync($"{Route}/{card.Id}/purchases", Purchase(40.01m)), HttpStatusCode.UnprocessableEntity, CreditCard.LimitExceededMessage);
        Assert.Equal((60m, 40m), await LimitAsync(card.Id));
        await BuyAsync(card.Id, 40m);
        Assert.Equal((100m, 0m), await LimitAsync(card.Id));

        // Limite reduzido abaixo do utilizado: aceito, e só bloqueia compras novas.
        var reduced = await PatchAsync<CreditCardResponse>($"{Route}/{card.Id}", new { limit = 50m });
        Assert.Equal((100m, -50m), (reduced.UsedLimit, reduced.AvailableLimit));
        await AssertStatusAsync(await PostAsync($"{Route}/{card.Id}/purchases", Purchase(0.01m)), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Compra_RegrasEValidacoes()
    {
        var card = await CardAsync();
        var url = $"{Route}/{card.Id}/purchases";

        await AssertDetailAsync(await PostAsync(url, Purchase(10m, category: Salario)), HttpStatusCode.UnprocessableEntity, "Despesa exige uma categoria de despesa.");
        await AssertDetailAsync(await PostAsync(url, Purchase(10m, D(2026, 12, 23))), HttpStatusCode.UnprocessableEntity, "A data da compra não pode ser futura.");
        await AssertDetailAsync(await PostAsync(url, Purchase(10m, D(2025, 12, 21))), HttpStatusCode.UnprocessableEntity, "A data da compra pode ser no máximo 1 ano antes de hoje.");
        await AssertFieldAsync(await PostAsync(url, Purchase(-1m)), "TotalAmount", "O valor deve ser maior que zero.");
        await AssertFieldAsync(await PostAsync(url, Purchase(10m, installments: 49)), "Installments", "O número de parcelas deve ser de 1 a 48.");
        await AssertFieldAsync(await PostRawAsync(url, "{}"), "Description", "Descrição é obrigatória.");
        await AssertStatusAsync(await PostAsync(url, Purchase(10m, category: Guid.NewGuid())), HttpStatusCode.NotFound);
        await AssertFieldAsync(await _alice.Client.GetAsync(url), "From", "Informe o início do período (from).");
        Assert.Equal(0, await SavedInvoicesAsync(card.Id));
    }

    [Fact]
    public async Task Compra_EditarDescricaoECategoria_MoveADespesaEOEstorno()
    {
        var card = await CardAsync();
        var id = (await BuyAsync(card.Id, 100m)).Purchase.Id;
        await RefundAsync(card.Id, id, 30m);

        var updated = await PatchAsync<CardPurchaseDetailResponse>($"{Route}/{card.Id}/purchases/{id}", new { description = "Cinema", categoryId = Lazer });

        Assert.Equal(("Cinema", Lazer, 30m), (updated.Purchase.Description, updated.Purchase.CategoryId, updated.Purchase.RefundedAmount));
        var expenses = (await SummaryAsync(2026, 12)).Categories.Expenses;
        Assert.Equal((0m, 70m), (expenses.Single(c => c.CategoryId == Alimentacao).RealizedDirectAmount, expenses.Single(c => c.CategoryId == Lazer).RealizedDirectAmount));
        await AssertFieldAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{card.Id}/purchases/{id}", new { }), "body", "Informe ao menos um campo para alterar.");
    }

    [Fact]
    public async Task Compras_ListaPorPeriodo_ComPaginacao()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 1m, D(2026, 11, 30));
        await BuyAsync(card.Id, 2m, D(2026, 12, 1));
        await BuyAsync(card.Id, 3m, D(2026, 12, 20));

        var page = await GetAsync<PagedResponse<CardPurchaseResponse>>($"{Route}/{card.Id}/purchases?from=2026-12-01&to=2026-12-31&pageSize=1");

        Assert.Equal((2, 3m), (page.TotalCount, page.Items.Single().TotalAmount));
    }

    // ---------- Pagamento ----------

    [Fact]
    public async Task PagarAFatura_ReduzOSaldo_LiberaOLimite_ENaoGeraOutraDespesa()
    {
        var card = await CardAsync(limit: 1000m);
        await BuyAsync(card.Id, 300m);
        _clock.Set(2027, 1, 4);
        var invoice = (await InvoicesAsync(card.Id)).Single(i => i.TotalAmount == 300m);
        Assert.Equal(CardInvoiceStatus.Closed, invoice.Status);

        var payment = await PayAsync(card.Id, invoice.Id, 300m);

        Assert.Equal((TransactionType.CardPayment, 300m, D(2027, 1, 4), (Guid?)invoice.Id, null), (payment.Type, payment.Amount, payment.Date, payment.CardInvoiceId, payment.CategoryId));
        Assert.Equal(-300m, await BalanceAsync());
        Assert.Equal((0m, 1000m), await LimitAsync(card.Id));
        Assert.Equal((300m, 0m), (await ExpensesAsync(2026, 12), await ExpensesAsync(2027, 1)));
        var paid = await InvoiceAsync(card.Id, invoice.Id);
        Assert.Equal((CardInvoiceStatus.Paid, 300m, 0m), (paid.Invoice.Status, paid.Invoice.PaidAmount, paid.Invoice.RemainingAmount));
        Assert.Equal(payment.Id, paid.Payments.Single().Id);
        Assert.Equal("Compra", paid.Installments.Single().Description);

        // Aparece no extrato da fonte, com filtro por tipo.
        var listed = await GetAsync<PagedResponse<TransactionResponse>>($"/api/v1/transactions?from=2027-01-01&to=2027-01-31&type=CardPayment&sourceId={_bank}");
        Assert.Equal(payment.Id, listed.Items.Single().Id);
        await AssertDetailAsync(await PayRawAsync(card.Id, invoice.Id, 1m), HttpStatusCode.UnprocessableEntity, "A fatura não tem valor a pagar.");
    }

    [Fact]
    public async Task PagamentoParcial_ORestoContinuaNaMesmaFatura_QueVence()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 200m, installments: 2);
        _clock.Set(2027, 1, 6);
        var first = (await InvoicesAsync(card.Id))[0];

        await PayAsync(card.Id, first.Id, 60m);

        var invoices = await InvoicesAsync(card.Id);
        Assert.Equal((CardInvoiceStatus.Overdue, 40m), (invoices[0].Status, invoices[0].RemainingAmount));
        Assert.Equal((CardInvoiceStatus.Open, 100m), (invoices[1].Status, invoices[1].TotalAmount)); // a dívida não passa
        Assert.Equal(140m, (await LimitAsync(card.Id)).Used);
        await AssertDetailAsync(await PayRawAsync(card.Id, first.Id, 40.01m), HttpStatusCode.UnprocessableEntity, "O pagamento não pode passar do valor que falta pagar na fatura.");
        await PayAsync(card.Id, first.Id, 40m);
        Assert.Equal(CardInvoiceStatus.Paid, (await InvoicesAsync(card.Id))[0].Status);
        Assert.Equal(-100m, await BalanceAsync());
    }

    [Fact]
    public async Task PagamentoAntecipado_NaFaturaAberta_EnaoNaFutura()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 200m, installments: 2);
        var invoices = await InvoicesAsync(card.Id);

        await PayAsync(card.Id, invoices[0].Id, 100m);
        await AssertDetailAsync(await PayRawAsync(card.Id, invoices[1].Id, 10m), HttpStatusCode.UnprocessableEntity, "Fatura futura ainda não pode ser paga.");

        // A fatura aberta continua recebendo compras depois de paga.
        await BuyAsync(card.Id, 50m);
        Assert.Equal((CardInvoiceStatus.Open, 150m, 50m), Values((await InvoicesAsync(card.Id))[0]));

        static (CardInvoiceStatus, decimal, decimal) Values(CardInvoiceResponse i) => (i.Status, i.TotalAmount, i.RemainingAmount);
    }

    [Fact]
    public async Task EstornarOPagamento_PelaRotaDeLancamentos_VoltaADivida()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 80m);
        var invoice = (await InvoicesAsync(card.Id)).Single();
        var payment = await PayAsync(card.Id, invoice.Id, 80m);

        var reversal = await ReadAsync<TransactionResponse>(await PostAsync($"/api/v1/transactions/{payment.Id}/reverse", new { }), HttpStatusCode.Created);

        Assert.Equal((TransactionType.CardPayment, (Guid?)invoice.Id), (reversal.Type, reversal.CardInvoiceId));
        Assert.Equal((0m, 80m), (await BalanceAsync(), (await LimitAsync(card.Id)).Used));
        var detail = await InvoiceAsync(card.Id, invoice.Id);
        Assert.Equal((0m, 80m, 2), (detail.Invoice.PaidAmount, detail.Invoice.RemainingAmount, detail.Payments.Count));
        Assert.Equal(80m, await ExpensesAsync(2026, 12));
        await PayAsync(card.Id, invoice.Id, 80m);
        Assert.Equal(-80m, await BalanceAsync());
    }

    [Fact]
    public async Task RotaDeLancamentos_NaoCriaPagamentoDeFatura_NemCategorizaUm()
    {
        await AssertFieldAsync(await PostAsync("/api/v1/transactions", new { type = "CardPayment", amount = 10m, date = D(2026, 12, 22), sourceId = _bank }),
            "Type", "Pagamento de fatura é registrado na própria fatura do cartão.");

        var card = await CardAsync();
        await BuyAsync(card.Id, 80m);
        var payment = await PayAsync(card.Id, (await InvoicesAsync(card.Id)).Single().Id, 80m);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"/api/v1/transactions/{payment.Id}", new { categoryId = Alimentacao }),
            HttpStatusCode.UnprocessableEntity, Transaction.PaymentHasNoCategoryMessage);
        await AssertStatusAsync(await _alice.Client.PatchAsJsonAsync($"/api/v1/transactions/{payment.Id}", new { amount = 1m }), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Pagamento_ComDadosInvalidosOuFonteArquivada_Recusa()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 80m);
        var url = $"{Route}/{card.Id}/invoices/{(await InvoicesAsync(card.Id)).Single().Id}/payments";

        await AssertFieldAsync(await PostAsync(url, new { amount = 10m }), "SourceId", "Fonte é obrigatória.");
        await AssertFieldAsync(await PostAsync(url, new { sourceId = _bank }), "Amount", "Valor é obrigatório.");
        await AssertStatusAsync(await PostAsync(url, new { sourceId = Guid.NewGuid(), amount = 10m }), HttpStatusCode.NotFound);
        await NoContentAsync($"/api/v1/financial-sources/{_bank}/archive");
        await AssertStatusAsync(await PostAsync(url, new { sourceId = _bank, amount = 10m }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(80m, (await LimitAsync(card.Id)).Used);
    }

    // ---------- Estorno de compra ----------

    [Fact]
    public async Task EstornoTotalDeParceladaJaPagaEmParte_ExemploDaProposta()
    {
        // 22/12 compra de 1.200 em 12x; 05/01 paga 100; 10/01 estorno total.
        var card = await CardAsync();
        var purchase = await BuyAsync(card.Id, 1200m, installments: 12);
        _clock.Set(2027, 1, 5);
        await PayAsync(card.Id, (await InvoicesAsync(card.Id))[0].Id, 100m);
        Assert.Equal((1100m, 3900m), await LimitAsync(card.Id));
        _clock.Set(2027, 1, 10);

        var refund = await RefundAsync(card.Id, purchase.Purchase.Id, amount: null);

        Assert.Equal((1200m, D(2027, 1, 10)), (refund.Amount, refund.Date));
        Assert.Equal((-100m, 5100m), await LimitAsync(card.Id)); // sobra o que já tinha sido pago
        Assert.Equal((1200m, -1200m), (await ExpensesAsync(2026, 12), await ExpensesAsync(2027, 1)));
        Assert.Equal(-100m, await BalanceAsync());
        var invoices = await InvoicesAsync(card.Id);
        Assert.Equal(12, invoices.Count);
        Assert.All(invoices, i => Assert.Equal(0m, i.RemainingAmount));
        Assert.Equal((1100m, 100m), (invoices[1].CreditToNext, invoices[^1].CreditToNext));
        await AssertDetailAsync(await PostAsync($"{Route}/{card.Id}/purchases/{purchase.Purchase.Id}/refunds", new { }),
            HttpStatusCode.UnprocessableEntity, "A compra já foi totalmente estornada.");
    }

    [Fact]
    public async Task EstornoParcial_AbateDaDespesaEDaFatura()
    {
        var card = await CardAsync();
        var id = (await BuyAsync(card.Id, 100m)).Purchase.Id;

        await RefundAsync(card.Id, id, 30m);
        await RefundAsync(card.Id, id, 20m);

        Assert.Equal((50m, 50m), (await ExpensesAsync(2026, 12), (await LimitAsync(card.Id)).Used));
        var detail = await InvoiceAsync(card.Id, (await InvoicesAsync(card.Id)).Single().Id);
        Assert.Equal((100m, 50m, 50m, 2), (detail.Invoice.InstallmentsAmount, detail.Invoice.RefundsAmount, detail.Invoice.RemainingAmount, detail.Refunds.Count));
        await AssertStatusAsync(await PostAsync($"{Route}/{card.Id}/purchases/{id}/refunds", new { amount = 50.01m }), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task CartaoArquivado_NaoCompra_MasPagaEEstorna()
    {
        var card = await CardAsync();
        var id = (await BuyAsync(card.Id, 100m)).Purchase.Id;
        await NoContentAsync($"{Route}/{card.Id}/archive");

        await AssertStatusAsync(await PostAsync($"{Route}/{card.Id}/purchases", Purchase(1m)), HttpStatusCode.UnprocessableEntity);
        await RefundAsync(card.Id, id, 40m);
        await PayAsync(card.Id, (await InvoicesAsync(card.Id)).Single().Id, 60m);
        Assert.Equal(0m, (await LimitAsync(card.Id)).Used);
    }

    // ---------- Isolamento ----------

    [Fact]
    public async Task OutroUsuario_Recebe404EmTodasAsRotas_ENaoVeNada()
    {
        var card = await CardAsync();
        var purchase = (await BuyAsync(card.Id, 100m)).Purchase.Id;
        var invoice = (await InvoicesAsync(card.Id)).Single().Id;
        using var bob = await LoggedInSessionAsync();
        var bobBank = await CreateSourceAsync(bob);
        var bobCard = (await ReadAsync<CreditCardResponse>(await bob.Client.PostAsJsonAsync(Route, new { name = "Nubank", limit = 100m, closingDay = 25, dueDay = 5 }), HttpStatusCode.Created)).Id;

        var url = $"{Route}/{card.Id}";
        var pay = new { sourceId = bobBank, amount = 10m };
        foreach (var call in new Func<Task<HttpResponseMessage>>[]
        {
            () => bob.Client.GetAsync(url),
            () => bob.Client.PatchAsJsonAsync(url, new { name = "x" }),
            () => bob.Client.PatchAsJsonAsync(url, new { closingDay = 1 }),
            () => bob.Client.PostAsync($"{url}/archive", null),
            () => bob.Client.PostAsync($"{url}/unarchive", null),
            () => bob.Client.PostAsJsonAsync($"{url}/purchases", Purchase(1m)),
            () => bob.Client.GetAsync($"{url}/purchases?from=2026-12-01&to=2026-12-31"),
            () => bob.Client.GetAsync($"{url}/purchases/{purchase}"),
            () => bob.Client.PatchAsJsonAsync($"{url}/purchases/{purchase}", new { description = "x" }),
            () => bob.Client.PostAsJsonAsync($"{url}/purchases/{purchase}/refunds", new { }),
            () => bob.Client.GetAsync($"{url}/invoices"),
            () => bob.Client.GetAsync($"{url}/invoices/{invoice}"),
            () => bob.Client.PostAsJsonAsync($"{url}/invoices/{invoice}/payments", pay),
            // o próprio cartão com a compra ou a fatura alheia
            () => bob.Client.GetAsync($"{Route}/{bobCard}/purchases/{purchase}"),
            () => bob.Client.PostAsJsonAsync($"{Route}/{bobCard}/purchases/{purchase}/refunds", new { }),
            () => bob.Client.GetAsync($"{Route}/{bobCard}/invoices/{invoice}"),
            () => bob.Client.PostAsJsonAsync($"{Route}/{bobCard}/invoices/{invoice}/payments", pay),
        })
        {
            await AssertStatusAsync(await call(), HttpStatusCode.NotFound);
        }

        // Pagar a própria fatura com a fonte de outro usuário.
        await AssertStatusAsync(await PostAsync($"{url}/invoices/{invoice}/payments", pay), HttpStatusCode.NotFound);
        Assert.Equal(bobCard, (await ReadAsync<List<CreditCardResponse>>(await bob.Client.GetAsync(Route), HttpStatusCode.OK)).Single().Id);
        var summary = await ReadAsync<MonthlySummaryResponse>(await bob.Client.GetAsync("/api/v1/reports/monthly-summary?year=2026&month=12"), HttpStatusCode.OK);
        Assert.Equal(0m, summary.Realized.Expenses);
        Assert.Equal((100m, 4900m), await LimitAsync(card.Id));
    }

    [Fact]
    public async Task CompraEFatura_DeOutroCartaoDoMesmoUsuario_Da404()
    {
        var card = await CardAsync();
        var other = await CardAsync(name: "Inter");
        var purchase = (await BuyAsync(card.Id, 100m)).Purchase.Id;
        var invoice = (await InvoicesAsync(card.Id)).Single().Id;

        await AssertStatusAsync(await PostAsync($"{Route}/{other.Id}/purchases/{purchase}/refunds", new { }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await PayRawAsync(other.Id, invoice, 10m), HttpStatusCode.NotFound);
        Assert.Equal((0m, 5000m), await LimitAsync(other.Id));
    }

    [Fact]
    public async Task SemLogin_Da401_ESemCsrf_Da400()
    {
        var card = await CardAsync();
        using var anonymous = _factory.CreateSession();
        await AssertStatusAsync(await anonymous.Client.GetAsync(Route), HttpStatusCode.Unauthorized);

        _alice.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        await AssertStatusAsync(await PostAsync($"{Route}/{card.Id}/purchases", Purchase(1m)), HttpStatusCode.BadRequest);
        await _alice.RefreshCsrfAsync();
        Assert.Equal(0m, (await LimitAsync(card.Id)).Used);
    }

    // ---------- Concorrência ----------

    [Theory]
    [InlineData(false)] // as duas criam a mesma fatura
    [InlineData(true)] // a fatura já existe
    public async Task DuasComprasSimultaneas_QueJuntasPassamDoLimite_SoUmaEntra(bool invoiceExists)
    {
        var card = await CardAsync(limit: 100m);
        if (invoiceExists)
        {
            await BuyAsync(card.Id, 10m);
        }

        var used = (await LimitAsync(card.Id)).Used;
        await AssertOneWinsAsync(() => _alice.Client.PostAsJsonAsync($"{Route}/{card.Id}/purchases", Purchase(60m)));

        Assert.Equal(used + 60m, (await LimitAsync(card.Id)).Used);
        Assert.Equal(used + 60m, await ExpensesAsync(2026, 12));
        await BuyAsync(card.Id, 100m - used - 60m); // o cartão continua utilizável
    }

    [Fact]
    public async Task DoisPagamentosSimultaneos_DaMesmaFatura_SoUmEntra()
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 100m);
        var invoice = (await InvoicesAsync(card.Id)).Single().Id;

        await AssertOneWinsAsync(() => _alice.Client.PostAsJsonAsync($"{Route}/{card.Id}/invoices/{invoice}/payments", new { sourceId = _bank, amount = 100m }));

        Assert.Equal((-100m, 0m), (await BalanceAsync(), (await LimitAsync(card.Id)).Used));
    }

    [Fact]
    public async Task DoisEstornosSimultaneos_DaMesmaCompra_SoUmEntra()
    {
        var card = await CardAsync();
        var id = (await BuyAsync(card.Id, 100m)).Purchase.Id;

        await AssertOneWinsAsync(() => _alice.Client.PostAsJsonAsync($"{Route}/{card.Id}/purchases/{id}/refunds", new { }));

        Assert.Equal((0m, 0m), (await ExpensesAsync(2026, 12), (await LimitAsync(card.Id)).Used));
    }

    /// <summary>As duas requisições leem o banco antes de qualquer uma gravar: uma dá 201 e a outra, 409.</summary>
    private async Task AssertOneWinsAsync(Func<Task<HttpResponseMessage>> call, Func<Task<HttpResponseMessage>>? other = null)
    {
        _saves.HoldNext(2);
        var responses = await Task.WhenAll(call(), (other ?? call)());
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    /// <summary>
    /// Estorno de pagamento e compra, no caso da revisão: limite 100, compra de 100, pagamento de 40. A operação que
    /// perde leu o banco antes de a outra gravar por inteiro; nas duas ordens ela dá 409 e não grava nada.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EstornoDePagamento_ECompraNova_QuemGravaDepoisRecebe409(bool reversalLoses)
    {
        var (card, _, payment) = await PaidCardAsync();
        Task<HttpResponseMessage> Reverse() => PostAsync($"/api/v1/transactions/{payment}/reverse", new { });
        Task<HttpResponseMessage> Buy() => PostAsync($"{Route}/{card}/purchases", Purchase(40m));

        await AssertLoserGets409Async(reversalLoses ? Reverse : Buy, reversalLoses ? Buy : Reverse);

        Assert.Equal((100m, 0m), await LimitAsync(card)); // sem a trava do cartão, seriam 140 de 100
        Assert.Equal(reversalLoses ? (-40m, 140m) : (0m, 100m), (await BalanceAsync(), await ExpensesAsync(2026, 12)));
        await AssertReversedAsync(payment, !reversalLoses);

        // Repetida depois, em sequência, cada uma segue a própria regra: a compra não cabe mais no limite; o estorno
        // de pagamento não depende de limite (o disponível fica negativo e só bloqueia compras novas).
        if (reversalLoses)
        {
            await AssertStatusAsync(await Reverse(), HttpStatusCode.Created);
            Assert.Equal((140m, -40m), await LimitAsync(card));
            await AssertStatusAsync(await PostAsync($"{Route}/{card}/purchases", Purchase(0.01m)), HttpStatusCode.UnprocessableEntity);
        }
        else
        {
            await AssertDetailAsync(await Buy(), HttpStatusCode.UnprocessableEntity, CreditCard.LimitExceededMessage);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EstornoDePagamento_EOutroPagamentoDaMesmaFatura_QuemGravaDepoisRecebe409(bool reversalLoses)
    {
        var (card, invoice, payment) = await PaidCardAsync();
        Task<HttpResponseMessage> Reverse() => PostAsync($"/api/v1/transactions/{payment}/reverse", new { });
        Task<HttpResponseMessage> Pay() => PayRawAsync(card, invoice, 60m);

        await AssertLoserGets409Async(reversalLoses ? Reverse : Pay, reversalLoses ? Pay : Reverse);

        var detail = await InvoiceAsync(card, invoice);
        Assert.Equal(reversalLoses ? (100m, 0m, 2) : (0m, 100m, 2), (detail.Invoice.PaidAmount, detail.Invoice.RemainingAmount, detail.Payments.Count));
        Assert.Equal(-detail.Invoice.PaidAmount, await BalanceAsync());
        Assert.All(detail.Payments, p => Assert.Equal((Guid?)invoice, p.CardInvoiceId));
        await AssertReversedAsync(payment, !reversalLoses);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EstornoDePagamento_EEstornoDeCompra_QuemGravaDepoisRecebe409(bool reversalLoses)
    {
        var (card, _, payment) = await PaidCardAsync();
        var purchase = (await GetAsync<PagedResponse<CardPurchaseResponse>>($"{Route}/{card}/purchases?from=2026-12-01&to=2026-12-31")).Items.Single().Id;
        Task<HttpResponseMessage> Reverse() => PostAsync($"/api/v1/transactions/{payment}/reverse", new { });
        Task<HttpResponseMessage> Refund() => PostAsync($"{Route}/{card}/purchases/{purchase}/refunds", new { });

        await AssertLoserGets409Async(reversalLoses ? Reverse : Refund, reversalLoses ? Refund : Reverse);

        Assert.Equal(reversalLoses ? (-40m, -40m, 0m) : (100m, 0m, 100m),
            ((await LimitAsync(card)).Used, await BalanceAsync(), await ExpensesAsync(2026, 12)));
        await AssertReversedAsync(payment, !reversalLoses);
    }

    /// <summary>As duas gravações disparadas juntas, sem ordem definida: sempre uma 201 e uma 409.</summary>
    [Theory]
    [InlineData("compra")]
    [InlineData("pagamento")]
    [InlineData("mesmo estorno")]
    public async Task EstornoDePagamento_ComOutraOperacaoAoMesmoTempo_SoUmaEntra(string other)
    {
        var (card, invoice, payment) = await PaidCardAsync();
        Task<HttpResponseMessage> Reverse() => PostAsync($"/api/v1/transactions/{payment}/reverse", new { });

        await AssertOneWinsAsync(Reverse, other switch
        {
            "compra" => () => PostAsync($"{Route}/{card}/purchases", Purchase(40m)),
            "pagamento" => () => PayRawAsync(card, invoice, 60m),
            _ => Reverse,
        });

        Assert.InRange((await LimitAsync(card)).Used, 0m, 100m);
    }

    /// <summary>Cartão de limite 100, com compra de 100 e pagamento de 40.</summary>
    private async Task<(Guid Card, Guid Invoice, Guid Payment)> PaidCardAsync()
    {
        var card = (await CardAsync(limit: 100m)).Id;
        await BuyAsync(card, 100m);
        var invoice = (await InvoicesAsync(card)).Single().Id!.Value;
        return (card, invoice, (await PayAsync(card, invoice, 40m)).Id);
    }

    private async Task AssertReversedAsync(Guid payment, bool expected) =>
        Assert.Equal(expected, (await GetAsync<TransactionResponse>($"/api/v1/transactions/{payment}")).ReversedAt is not null);

    /// <summary><paramref name="loser"/> lê o banco e para antes de gravar; <paramref name="winner"/> roda inteira; só então a primeira grava.</summary>
    private async Task AssertLoserGets409Async(Func<Task<HttpResponseMessage>> loser, Func<Task<HttpResponseMessage>> winner)
    {
        var (arrived, release) = _saves.PauseNext();
        var pending = loser();
        await arrived.WaitAsync(TimeSpan.FromSeconds(30));
        await AssertStatusAsync(await winner(), HttpStatusCode.Created);
        release.SetResult();
        await AssertStatusAsync(await pending, HttpStatusCode.Conflict);
    }

    // ---------- Atomicidade ----------

    [Theory]
    [InlineData("INSERT INTO [Transactions]")]
    [InlineData("UPDATE [CreditCards]")]
    public async Task FalhaNoMeioDoEstornoDePagamento_NaoGravaNada(string command)
    {
        var (card, invoice, payment) = await PaidCardAsync();
        _failure.On(command);

        await AssertStatusAsync(await PostAsync($"/api/v1/transactions/{payment}/reverse", new { }), HttpStatusCode.InternalServerError);

        Assert.True(_failure.Fired);
        Assert.Equal((-40m, 60m), (await BalanceAsync(), (await LimitAsync(card)).Used));
        Assert.Equal(payment, (await InvoiceAsync(card, invoice)).Payments.Single().Id);
        await AssertReversedAsync(payment, false);
    }

    [Theory]
    [InlineData("INSERT INTO [CardInstallments]")]
    [InlineData("UPDATE [CreditCards]")]
    public async Task FalhaNoMeioDaCompra_NaoGravaNada(string command)
    {
        var card = await CardAsync();
        _failure.On(command);

        await AssertStatusAsync(await PostAsync($"{Route}/{card.Id}/purchases", Purchase(100m, installments: 3)), HttpStatusCode.InternalServerError);

        Assert.True(_failure.Fired);
        Assert.Equal(0, await SavedInvoicesAsync(card.Id));
        Assert.Equal((0m, 0m), ((await LimitAsync(card.Id)).Used, await ExpensesAsync(2026, 12)));
        Assert.Equal(0, (await GetAsync<PagedResponse<CardPurchaseResponse>>($"{Route}/{card.Id}/purchases?from=2026-12-01&to=2026-12-31")).TotalCount);
        await BuyAsync(card.Id, 100m, installments: 3);
    }

    [Theory]
    [InlineData("INSERT INTO [Transactions]")]
    [InlineData("UPDATE [CreditCards]")]
    public async Task FalhaNoMeioDoPagamento_NaoGravaNada(string command)
    {
        var card = await CardAsync();
        await BuyAsync(card.Id, 100m);
        var invoice = (await InvoicesAsync(card.Id)).Single().Id;
        _failure.On(command);

        await AssertStatusAsync(await PayRawAsync(card.Id, invoice, 100m), HttpStatusCode.InternalServerError);

        Assert.True(_failure.Fired);
        Assert.Equal((0m, 100m), (await BalanceAsync(), (await LimitAsync(card.Id)).Used));
        Assert.Empty((await InvoiceAsync(card.Id, invoice)).Payments);
    }

    // ---------- Consistência financeira ----------

    /// <summary>
    /// Sequência aleatória de compras, pagamentos, estornos e trocas de dias ao longo de meses, conferida contra uma
    /// contabilidade independente feita pelo próprio teste.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SequenciaAleatoria_DespesaSaldoELimite_BatemComAContabilidadeDoTeste(int seed)
    {
        var random = new Random(seed);
        var card = await CardAsync(limit: 20_000m, closing: random.Next(1, 32), due: random.Next(1, 32));
        var today = D(2026, 12, 22);
        var expenses = new Dictionary<(int, int), decimal>();
        var purchases = new List<(Guid Id, DateOnly Date, decimal Refundable)>();
        var payments = new List<Guid>();
        var (balance, used) = (0m, 0m);
        void Expense(DateOnly date, decimal amount) =>
            expenses[(date.Year, date.Month)] = expenses.GetValueOrDefault((date.Year, date.Month)) + amount;

        for (var step = 0; step < 60; step++)
        {
            today = today.AddDays(random.Next(0, 6));
            _clock.Set(today.Year, today.Month, today.Day);
            switch (random.Next(10))
            {
                case < 4:
                    var total = random.Next(1_00, 900_00) / 100m;
                    var date = today.AddDays(-random.Next(0, 60));
                    purchases.Add(((await BuyAsync(card.Id, total, date, random.Next(1, 13))).Purchase.Id, date, total));
                    Expense(date, total);
                    used += total;
                    break;
                case < 7:
                    var payable = (await InvoicesAsync(card.Id)).Where(i => i.Status != CardInvoiceStatus.Upcoming && i.RemainingAmount > 0m).ToList();
                    if (payable.Count > 0)
                    {
                        var invoice = payable[random.Next(payable.Count)];
                        var amount = random.Next(2) == 0 ? invoice.RemainingAmount : Math.Max(0.01m, Math.Round(invoice.RemainingAmount / 3m, 2));
                        payments.Add((await PayAsync(card.Id, invoice.Id, amount)).Id);
                        balance -= amount;
                        used -= amount;
                    }

                    break;
                case 7 when purchases.Exists(p => p.Refundable > 0m):
                    var index = purchases.FindIndex(p => p.Refundable > 0m);
                    var (id, bought, refundable) = purchases[index];
                    var refund = random.Next(2) == 0 ? refundable : Math.Max(0.01m, Math.Round(refundable / 2m, 2));
                    var refundDate = bought.AddDays(random.Next(0, today.DayNumber - bought.DayNumber + 1));
                    await RefundAsync(card.Id, id, refund, refundDate);
                    purchases[index] = (id, bought, refundable - refund);
                    Expense(refundDate, -refund);
                    used -= refund;
                    break;
                case 8 when payments.Count > 0:
                    var reversal = await ReadAsync<TransactionResponse>(await PostAsync($"/api/v1/transactions/{payments[0]}/reverse", new { }), HttpStatusCode.Created);
                    payments.RemoveAt(0);
                    balance += reversal.Amount;
                    used += reversal.Amount;
                    break;
                case 9:
                    await PatchAsync<CreditCardResponse>($"{Route}/{card.Id}", new { closingDay = random.Next(1, 32), dueDay = random.Next(1, 32) });
                    break;
            }
        }

        Assert.Equal((used, 20_000m - used), await LimitAsync(card.Id));
        Assert.Equal(balance, await BalanceAsync());
        foreach (var ((year, month), expected) in expenses)
        {
            Assert.Equal(expected, await ExpensesAsync(year, month));
        }

        var invoices = await InvoicesAsync(card.Id);
        Assert.Equal(used, invoices.Sum(i => i.RemainingAmount) - invoices[^1].CreditToNext);
        Assert.Equal(invoices.Select(i => i.StartDate).Skip(1), invoices.Select(i => i.ClosingDate).SkipLast(1)); // ciclos contíguos
        Assert.True(payments.Count > 0 && purchases.Exists(p => p.Refundable == 0m));

        // A lista de cartões (soma de todos) e o detalhe (só um) chegam ao mesmo valor.
        Assert.Equal(used, (await GetAsync<List<CreditCardResponse>>(Route)).Single().UsedLimit);
    }

    // ---------- Apoio ----------

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static Guid GlobalId(string name) => GlobalCategorySeed.Categories.Single(c => c.Name == name).Id;

    private static object Purchase(decimal total, DateOnly? date = null, int installments = 1, Guid? category = null) =>
        new { description = "Compra", totalAmount = total, date = date ?? D(2026, 12, 22), categoryId = category ?? Alimentacao, installments };

    private async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private static async Task<Guid> CreateSourceAsync(ApiSession session) =>
        (await ReadAsync<FinancialSourceResponse>(
            await session.Client.PostAsJsonAsync("/api/v1/financial-sources", new { name = "Banco", type = "BankAccount" }), HttpStatusCode.Created)).Id;

    private async Task<CreditCardResponse> CardAsync(string name = "Nubank", decimal limit = 5000m, int closing = 25, int due = 5) =>
        await ReadAsync<CreditCardResponse>(await PostAsync(Route, new { name, limit, closingDay = closing, dueDay = due }), HttpStatusCode.Created);

    private async Task<CardPurchaseDetailResponse> BuyAsync(Guid cardId, decimal total, DateOnly? date = null, int installments = 1) =>
        await ReadAsync<CardPurchaseDetailResponse>(await PostAsync($"{Route}/{cardId}/purchases", Purchase(total, date, installments)), HttpStatusCode.Created);

    private async Task<CardRefundResponse> RefundAsync(Guid cardId, Guid purchaseId, decimal? amount, DateOnly? date = null) =>
        await ReadAsync<CardRefundResponse>(await PostAsync($"{Route}/{cardId}/purchases/{purchaseId}/refunds", new { amount, date }), HttpStatusCode.Created);

    private Task<HttpResponseMessage> PayRawAsync(Guid cardId, Guid? invoiceId, decimal amount) =>
        PostAsync($"{Route}/{cardId}/invoices/{invoiceId}/payments", new { sourceId = _bank, amount });

    private async Task<TransactionResponse> PayAsync(Guid cardId, Guid? invoiceId, decimal amount) =>
        await ReadAsync<TransactionResponse>(await PayRawAsync(cardId, invoiceId, amount), HttpStatusCode.Created);

    private Task<List<CardInvoiceResponse>> InvoicesAsync(Guid cardId) => GetAsync<List<CardInvoiceResponse>>($"{Route}/{cardId}/invoices");

    private Task<CardInvoiceDetailResponse> InvoiceAsync(Guid cardId, Guid? id) => GetAsync<CardInvoiceDetailResponse>($"{Route}/{cardId}/invoices/{id}");

    private async Task<(decimal Used, decimal Available)> LimitAsync(Guid cardId)
    {
        var card = await GetAsync<CreditCardResponse>($"{Route}/{cardId}");
        return (card.UsedLimit, card.AvailableLimit);
    }

    private async Task<decimal> BalanceAsync() => (await GetAsync<FinancialSourceResponse>($"/api/v1/financial-sources/{_bank}")).Balance;

    private Task<MonthlySummaryResponse> SummaryAsync(int year, int month) =>
        GetAsync<MonthlySummaryResponse>($"/api/v1/reports/monthly-summary?year={year}&month={month}");

    private async Task<decimal> ExpensesAsync(int year, int month) => (await SummaryAsync(year, month)).Realized.Expenses;

    private async Task<T> GetAsync<T>(string url) => await ReadAsync<T>(await _alice.Client.GetAsync(url), HttpStatusCode.OK);

    private async Task<T> PatchAsync<T>(string url, object body) => await ReadAsync<T>(await _alice.Client.PatchAsJsonAsync(url, body), HttpStatusCode.OK);

    private Task<HttpResponseMessage> PostAsync(string url, object? body) =>
        body is null ? _alice.Client.PostAsync(url, null) : _alice.Client.PostAsJsonAsync(url, body);

    private Task<HttpResponseMessage> PostRawAsync(string url, string json) =>
        _alice.Client.PostAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

    private async Task NoContentAsync(string url) => await AssertStatusAsync(await _alice.Client.PostAsync(url, null), HttpStatusCode.NoContent);

    private static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode, $"{response.RequestMessage?.RequestUri}: {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(expected == response.StatusCode, $"{response.RequestMessage?.RequestUri}: {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    private static async Task AssertDetailAsync(HttpResponseMessage response, HttpStatusCode expected, string detail) =>
        Assert.Equal(detail, (await ReadAsync<JsonElement>(response, expected)).GetProperty("detail").GetString());

    private static async Task AssertFieldAsync(HttpResponseMessage response, string field, string message) =>
        Assert.Equal(message, (await ReadAsync<JsonElement>(response, HttpStatusCode.BadRequest)).GetProperty("errors").GetProperty(field)[0].GetString());

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Set(int year, int month, int day) => _now = new DateTimeOffset(year, month, day, 15, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>Segura as próximas N gravações até todas chegarem ao SaveChanges, já com as leituras feitas.</summary>
    private sealed class SaveInterceptor : SaveChangesInterceptor
    {
        private (TaskCompletionSource Arrived, TaskCompletionSource Release)? _pause;
        private TaskCompletionSource? _allArrived;
        private int _missing;

        public void HoldNext(int count)
        {
            _missing = count;
            _allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>Segura só a próxima gravação, até o teste liberar; as seguintes passam direto.</summary>
        public (Task Arrived, TaskCompletionSource Release) PauseNext()
        {
            var pause = (Arrived: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
                Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            _pause = pause;
            return (pause.Arrived.Task, pause.Release);
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (_pause is { } pause)
            {
                _pause = null;
                pause.Arrived.SetResult();
                await pause.Release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            if (_allArrived is { } arrived)
            {
                if (Interlocked.Decrement(ref _missing) == 0)
                {
                    _allArrived = null;
                    arrived.SetResult();
                }

                await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return result;
        }
    }

    /// <summary>Falha uma vez no comando que contém o texto escolhido (lote de 1: os anteriores já foram executados).</summary>
    private sealed class CommandFailure : DbCommandInterceptor
    {
        private string? _text;

        public bool Fired { get; private set; }

        public void On(string text) => _text = text;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (_text is not null && command.CommandText.Contains(_text, StringComparison.Ordinal))
            {
                _text = null;
                Fired = true;
                throw new InvalidOperationException("Falha simulada no meio da gravação.");
            }

            return ValueTask.FromResult(result);
        }
    }
}
