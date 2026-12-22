using System.Net;
using System.Net.Http.Json;
using PFM.Application.InstallmentPlans;
using PFM.Application.Reports;
using PFM.Domain.InstallmentPlans;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Planning;

/// <summary>Parcelamentos fora do cartão pela API: saldo, despesa e situação têm que fechar em cada passo.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class InstallmentPlansEndpointsTests(SqlServerFixture database) : PlanningApiTest(database)
{
    // ---------- Cadastro ----------

    [Fact]
    public async Task Cadastrar_CriaAsParcelas_SemDespesaNemEfeitoNoSaldo()
    {
        using var response = await PostAsync(Plans, Body(100m, 3, D(2026, 7, 31), notes: " boleto "));
        var created = await ReadAsync<InstallmentPlanDetailResponse>(response, HttpStatusCode.Created);

        Assert.Equal($"{Plans}/{created.Plan.Id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal(("Notebook", "boleto", InstallmentPlanStatus.Active), (created.Plan.Description, created.Plan.Notes, created.Plan.Status));
        Assert.Equal([33.34m, 33.33m, 33.33m], created.Installments.Select(i => i.Amount));
        Assert.Equal([D(2026, 7, 31), D(2026, 8, 31), D(2026, 9, 30)], created.Installments.Select(i => i.DueDate));
        Assert.Equal(new PlanAmounts(100m, 100m, 0m, 0m, 0m, 100m), created.Plan.Amounts);
        Assert.Equal((0m, 0m), (await BalanceAsync(), await ExpensesAsync(2026, 7)));
    }

    [Fact]
    public async Task JaComecado_AsPagasAntesFicamRegistradas_SemLancamentoNemSaldo()
    {
        var plan = await CreateAsync(1200m, 12, D(2026, 1, 10), paid: 5);

        Assert.Equal((500m, 0m, 700m), (plan.Plan.Amounts.PaidBeforeTracking, plan.Plan.Amounts.Settled, plan.Plan.Amounts.Remaining));
        Assert.All(plan.Installments.Take(5), i =>
        {
            Assert.Equal((InstallmentStatus.Paid, true), (i.Status, i.PaidBeforeTracking));
            Assert.Null(i.TransactionId);
        });
        Assert.Equal(InstallmentStatus.Overdue, plan.Installments[5].Status); // 10/06, hoje é 15/06
        Assert.Equal(InstallmentStatus.Pending, plan.Installments[6].Status);
        Assert.Empty(plan.Payments);
        Assert.Equal((0m, 0m), (await BalanceAsync(), await ExpensesAsync(2026, 1)));
        await AssertRuleAsync(await PayRawAsync(plan.Plan.Id, 1), "A parcela 1 já está paga.");
    }

    [Theory]
    [InlineData("{}", "Description")]
    [InlineData("""{"totalAmount":0}""", "TotalAmount")]
    [InlineData("""{"totalAmount":10.001}""", "TotalAmount")]
    [InlineData("""{"totalAmount":-5}""", "TotalAmount")]
    [InlineData("""{"installments":0}""", "Installments")]
    [InlineData("""{"installments":49}""", "Installments")]
    [InlineData("""{"installments":3,"paidInstallments":3}""", "PaidInstallments")]
    [InlineData("""{"installments":3,"paidInstallments":-1}""", "PaidInstallments")]
    [InlineData("""{}""", "FirstDueDate")]
    [InlineData("""{"categoryId":"00000000-0000-0000-0000-000000000000"}""", "CategoryId")]
    [InlineData("""{}""", "SourceId")]
    public async Task Cadastrar_DadosInvalidos_400NoCampo(string json, string field) =>
        await AssertFieldAsync(await Alice.Client.PostAsync(Plans, new StringContent(json, System.Text.Encoding.UTF8, "application/json")), field);

    [Fact]
    public async Task Cadastrar_RegrasDeCategoriaFonteEData_422()
    {
        await AssertRuleAsync(await PostAsync(Plans, Body(0.05m, 10, D(2026, 7, 1))), "O valor é baixo demais para esse número de parcelas.");
        await AssertStatusAsync(await PostAsync(Plans, Body(10m, 1, D(2026, 7, 1), category: Salario)), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(await PostAsync(Plans, Body(10m, 1, D(2028, 1, 1))), HttpStatusCode.UnprocessableEntity);

        var archived = await CreateSourceAsync(Alice, "Antiga");
        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{archived}/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PostAsync(Plans, Body(10m, 1, D(2026, 7, 1), source: archived)), HttpStatusCode.UnprocessableEntity);
        Assert.Empty(await GetAsync<List<InstallmentPlanResponse>>(Plans));
    }

    // ---------- Pagamento e estorno ----------

    [Fact]
    public async Task Pagar_CriaUmaDespesaNaFonteEscolhida_EOEstornoReabreAParcela()
    {
        var wallet = await CreateSourceAsync(Alice, "Carteira");
        var plan = await CreateAsync(300m, 3, D(2026, 5, 10));

        var paid = await PayAsync(plan.Plan.Id, 1, new { sourceId = wallet, date = D(2026, 6, 2) });

        Assert.Equal([1], paid.AffectedInstallments);
        var first = paid.Plan.Installments[0];
        Assert.Equal((InstallmentStatus.Paid, paid.TransactionId, (DateOnly?)D(2026, 6, 2)), (first.Status, first.TransactionId, first.PaidOn));
        Assert.Equal((-100m, 0m), (await BalanceAsync(wallet), await BalanceAsync()));
        Assert.Equal((0m, 100m), (await ExpensesAsync(2026, 5), await ExpensesAsync(2026, 6))); // no mês do pagamento
        Assert.Equal((100m, 200m), (paid.Plan.Plan.Amounts.Settled, paid.Plan.Plan.Amounts.Remaining));
        await AssertRuleAsync(await PayRawAsync(plan.Plan.Id, 1), "A parcela 1 já está paga.");

        await ReverseAsync(paid.TransactionId!.Value);

        var reopened = await GetPlanAsync(plan.Plan.Id);
        Assert.Equal((InstallmentStatus.Overdue, (Guid?)null), (reopened.Installments[0].Status, reopened.Installments[0].TransactionId));
        Assert.NotNull(Assert.Single(reopened.Payments).ReversedAt);
        Assert.Equal((0m, 0m), (await BalanceAsync(wallet), await ExpensesAsync(2026, 6)));

        await PayAsync(plan.Plan.Id, 1);
        var again = await GetPlanAsync(plan.Plan.Id);
        Assert.Equal((2, 100m), (again.Payments.Count, again.Plan.Amounts.Settled));
    }

    [Fact]
    public async Task Pagar_ParcelaInexistente404_DataFutura422_EArquivada422_NaoGravamNada()
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));

        await AssertStatusAsync(await PayRawAsync(plan.Plan.Id, 4), HttpStatusCode.NotFound);
        await AssertStatusAsync(await PayRawAsync(plan.Plan.Id, 1, new { date = D(2026, 6, 16) }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{Bank}/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PayRawAsync(plan.Plan.Id, 1), HttpStatusCode.UnprocessableEntity);
        Assert.Empty((await GetPlanAsync(plan.Plan.Id)).Payments);

        // Com outra fonte, o compromisso continua pagável.
        var other = await CreateSourceAsync(Alice, "Outra");
        await PayAsync(plan.Plan.Id, 1, new { sourceId = other });
    }

    [Fact]
    public async Task CategoriaArquivada_NaoPagaAteTrocar_EATrocaNaoMudaODespesaAntiga()
    {
        var course = await CreateCategoryAsync(Alice, "Curso");
        var plan = await CreateAsync(200m, 2, D(2026, 7, 10), category: course);
        await PayAsync(plan.Plan.Id, 1);
        await AssertStatusAsync(await PostAsync($"/api/v1/categories/{course}/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PayRawAsync(plan.Plan.Id, 2), HttpStatusCode.UnprocessableEntity);

        var updated = await ReadAsync<InstallmentPlanDetailResponse>(
            await Alice.Client.PatchAsJsonAsync($"{Plans}/{plan.Plan.Id}", new { categoryId = Lazer, notes = "", description = "Curso online" }), HttpStatusCode.OK);
        Assert.Equal((Lazer, null, "Curso online"), (updated.Plan.CategoryId, updated.Plan.Notes, updated.Plan.Description));
        await PayAsync(plan.Plan.Id, 2);

        var report = await GetAsync<ExpenseHistoryResponse>("/api/v1/reports/expenses?from=2026-06&to=2026-06");
        Assert.Equal((100m, 100m), (report.Categories.Single(c => c.CategoryId == course).Total, report.Categories.Single(c => c.CategoryId == Lazer).Total));
    }

    // ---------- Quitação ----------

    [Fact]
    public async Task Quitacao_UmaDespesaComDesconto_EOEstornoReabreSoAsQueElaQuitou()
    {
        var plan = await CreateAsync(1000m, 10, D(2026, 5, 10), paid: 1);
        await PayAsync(plan.Plan.Id, 2);
        await PayAsync(plan.Plan.Id, 3);

        var payoff = await ReadAsync<PlanOperationResponse>(await PostAsync($"{Plans}/{plan.Plan.Id}/pay-off", new { amount = 650m }), HttpStatusCode.Created);

        Assert.Equal([4, 5, 6, 7, 8, 9, 10], payoff.AffectedInstallments);
        Assert.Equal(InstallmentPlanStatus.Settled, payoff.Plan.Plan.Status);
        Assert.Equal(new PlanAmounts(1000m, 1000m, 900m, 50m, 100m, 0m), payoff.Plan.Plan.Amounts);
        Assert.Equal((-850m, 850m), (await BalanceAsync(), await ExpensesAsync(2026, 6)));
        var payment = payoff.Plan.Payments.Single(p => p.TransactionId == payoff.TransactionId);
        Assert.Equal((650m, 50m, true), (payment.Amount, payment.Discount, payment.IsPayoff));

        await ReverseAsync(payoff.TransactionId!.Value);

        var reopened = await GetPlanAsync(plan.Plan.Id);
        Assert.Equal([1, 2, 3], reopened.Installments.Where(i => i.Status == InstallmentStatus.Paid).Select(i => i.Number));
        Assert.Equal(new PlanAmounts(1000m, 1000m, 200m, 0m, 100m, 700m), reopened.Plan.Amounts);
        Assert.Equal((-200m, 200m), (await BalanceAsync(), await ExpensesAsync(2026, 6)));
    }

    [Fact]
    public async Task Quitacao_AcimaDoRestante422_SemValorPagaTudo_ESegundaVez422()
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));
        await PayAsync(plan.Plan.Id, 1);

        await AssertRuleAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/pay-off", new { amount = 200.01m }),
            "A quitação não pode passar do valor que falta pagar.");
        await AssertFieldAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/pay-off", new { amount = 0m }), "Amount");
        await AssertStatusAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/pay-off"), HttpStatusCode.Created);
        Assert.Equal(-300m, await BalanceAsync());
        await AssertRuleAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/pay-off"), "O compromisso não tem parcela em aberto.");
    }

    // ---------- Alterar, cancelar e encerrar ----------

    [Fact]
    public async Task Alterar_VariasDeUmaVez_MostraAsAfetadas_MudaOTotal_EGuardaOHistorico()
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));

        var changed = await ReadAsync<PlanOperationResponse>(await ChangeRawAsync(plan.Plan.Id,
            new { number = 3, amount = 150m }, new { number = 2, dueDate = D(2026, 6, 20) }), HttpStatusCode.OK);

        Assert.Equal([2, 3], changed.AffectedInstallments);
        Assert.Equal((300m, 350m, 350m), (changed.Plan.Plan.Amounts.Original, changed.Plan.Plan.Amounts.Total, changed.Plan.Plan.Amounts.Remaining));
        Assert.Contains(changed.Plan.Changes, c => (c.Number, c.PreviousAmount, c.NewAmount) == (3, 100m, 150m));
        Assert.Contains(changed.Plan.Changes, c => (c.Number, c.PreviousDueDate, c.NewDueDate) == (2, D(2026, 8, 10), D(2026, 6, 20)));
        Assert.Equal(0m, await BalanceAsync()); // antecipar o vencimento não paga nada
    }

    [Fact]
    public async Task Alterar_PagaOuCanceladaNoLote_422_ENenhumaMuda()
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));
        await PayAsync(plan.Plan.Id, 1);

        await AssertRuleAsync(await ChangeRawAsync(plan.Plan.Id, new { number = 2, amount = 50m }, new { number = 1, amount = 50m }), "A parcela 1 já está paga.");
        await AssertStatusAsync(await ChangeRawAsync(plan.Plan.Id, new { number = 9, amount = 50m }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await ChangeRawAsync(plan.Plan.Id, new { number = 2, dueDate = D(2026, 6, 14) }), HttpStatusCode.UnprocessableEntity);
        await AssertFieldAsync(await ChangeRawAsync(plan.Plan.Id), "Installments");
        await AssertFieldAsync(await ChangeRawAsync(plan.Plan.Id, new { number = 2, amount = 1m }, new { number = 2, amount = 2m }), "Installments");
        await AssertFieldAsync(await ChangeRawAsync(plan.Plan.Id, new { number = 2 }), "Installments[0].DueDate");
        await AssertFieldAsync(await ChangeRawAsync(plan.Plan.Id, new { number = 2, amount = 1.234m }), "Installments[0].Amount");

        var after = await GetPlanAsync(plan.Plan.Id);
        Assert.Equal((300m, 0), (after.Plan.Amounts.Total, after.Changes.Count));
    }

    [Fact]
    public async Task CancelarEEncerrar_PreservamAsPagas_EOEstornoDepoisReabreSoAPaga()
    {
        var plan = await CreateAsync(400m, 4, D(2026, 7, 10));
        var paid = await PayAsync(plan.Plan.Id, 1);

        var canceled = await ReadAsync<PlanOperationResponse>(await PostAsync($"{Plans}/{plan.Plan.Id}/installments/2/cancel"), HttpStatusCode.OK);
        Assert.Equal((300m, 200m), (canceled.Plan.Plan.Amounts.Total, canceled.Plan.Plan.Amounts.Remaining));
        await AssertRuleAsync(await PayRawAsync(plan.Plan.Id, 2), "A parcela 2 está cancelada.");
        await AssertRuleAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/installments/1/cancel"), "A parcela 1 já está paga.");

        var ended = await ReadAsync<PlanOperationResponse>(await PostAsync($"{Plans}/{plan.Plan.Id}/end"), HttpStatusCode.OK);
        Assert.Equal([3, 4], ended.AffectedInstallments);
        Assert.Equal((InstallmentPlanStatus.Ended, 100m, -100m), (ended.Plan.Plan.Status, ended.Plan.Plan.Amounts.Total, await BalanceAsync()));
        await AssertRuleAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/end"), "O compromisso não tem parcela em aberto.");

        await ReverseAsync(paid.TransactionId!.Value);
        var reopened = await GetPlanAsync(plan.Plan.Id);
        Assert.Equal((InstallmentPlanStatus.Active, 1), (reopened.Plan.Status, reopened.Plan.OpenInstallments));
    }

    // ---------- Visão geral ----------

    [Fact]
    public async Task Resumo_SeparaCompromissoTotal_VencimentoDoMes_EPagoNoMes()
    {
        var notebook = await CreateAsync(300m, 3, D(2026, 5, 10));          // maio atrasada, junho atrasada, julho
        var settled = await CreateAsync(50m, 1, D(2026, 6, 30));
        var canceled = await CreateAsync(80m, 1, D(2026, 6, 30));
        await AssertStatusAsync(await PostAsync($"{Plans}/{canceled.Plan.Id}/end"), HttpStatusCode.OK);
        await PayAsync(settled.Plan.Id, 1);
        var may = await PayAsync(notebook.Plan.Id, 1); // vencida em maio, paga em junho
        await PayAsync(notebook.Plan.Id, 3);           // vence em julho, paga em junho

        var june = await GetAsync<InstallmentSummaryResponse>($"{Plans}/summary");
        Assert.Equal(new InstallmentMonth("2026-06", 150m, 100m, 250m), june.Month);
        Assert.Equal((1, 2, 350m, 250m, 100m), (june.ActivePlans, june.ClosedPlans, june.Total, june.Settled, june.Remaining));
        Assert.Equal((100m, 2), (june.OverdueAmount, Assert.Single(june.Overdue).Number));
        Assert.Empty(june.Upcoming);
        Assert.Equal(june.Month.Paid, await ExpensesAsync(2026, 6));

        await ReverseAsync(may.TransactionId!.Value);
        Assert.Equal(150m, (await GetAsync<InstallmentSummaryResponse>($"{Plans}/summary?month=2026-06")).Month.Paid);
        Assert.Equal(new InstallmentMonth("2026-07", 100m, 0m, 0m), (await GetAsync<InstallmentSummaryResponse>($"{Plans}/summary?month=2026-07")).Month);

        Assert.Equal(notebook.Plan.Id, Assert.Single(await GetAsync<List<InstallmentPlanResponse>>($"{Plans}?status=Active")).Id);
        Assert.Equal(settled.Plan.Id, Assert.Single(await GetAsync<List<InstallmentPlanResponse>>($"{Plans}?status=Settled")).Id);
        Assert.Equal(canceled.Plan.Id, Assert.Single(await GetAsync<List<InstallmentPlanResponse>>($"{Plans}?status=Ended")).Id);
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Plans}/summary?month=2026-13"), "Month");
        await AssertStatusAsync(await Alice.Client.GetAsync($"{Plans}?status=1"), HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Resumo_QuitacaoDeVariasParcelas_ContaADespesaUmaVezSo()
    {
        var plan = await CreateAsync(500m, 5, D(2026, 6, 20));
        await AssertStatusAsync(await PostAsync($"{Plans}/{plan.Plan.Id}/pay-off", new { amount = 400m }), HttpStatusCode.Created);

        var summary = await GetAsync<InstallmentSummaryResponse>($"{Plans}/summary");
        Assert.Equal((500m, 100m, 400m), (summary.Settled, summary.Discount, summary.Month.Paid));
    }

    // ---------- Segurança e concorrência ----------

    [Fact]
    public async Task OutroUsuario_404EmTodasAsRotas_ENaoUsaFonteNemCategoriaAlheia()
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));
        var paid = await PayAsync(plan.Plan.Id, 1);
        var url = $"{Plans}/{plan.Plan.Id}";
        var mine = await CreateCategoryAsync(Alice, "Minha");
        using var bob = await LoggedInSessionAsync();
        var bobBank = await CreateSourceAsync(bob, "Banco do Bob");

        HttpResponseMessage[] responses =
        [
            await bob.Client.GetAsync(url),
            await bob.Client.PatchAsJsonAsync(url, new { description = "x" }),
            await bob.Client.PatchAsJsonAsync($"{url}/installments", new { installments = new[] { new { number = 2, amount = 1m } } }),
            await bob.Client.PostAsJsonAsync($"{url}/installments/2/pay", new { sourceId = bobBank }),
            await bob.Client.PostAsJsonAsync($"{url}/installments/2/cancel", new { }),
            await bob.Client.PostAsJsonAsync($"{url}/pay-off", new { sourceId = bobBank }),
            await bob.Client.PostAsJsonAsync($"{url}/end", new { }),
            await bob.Client.PostAsJsonAsync($"{Transactions}/{paid.TransactionId}/reverse", new { }),
            await bob.Client.PostAsJsonAsync(Plans, Body(10m, 1, D(2026, 7, 1))),
            await bob.Client.PostAsJsonAsync(Plans, Body(10m, 1, D(2026, 7, 1), category: mine, source: bobBank)),
            await Alice.Client.PostAsJsonAsync($"{url}/installments/2/pay", new { sourceId = bobBank }),
        ];
        foreach (var response in responses)
        {
            await AssertStatusAsync(response, HttpStatusCode.NotFound);
        }

        Assert.Empty(await ReadAsync<List<InstallmentPlanResponse>>(await bob.Client.GetAsync(Plans), HttpStatusCode.OK));
        Assert.Equal(0m, (await ReadAsync<InstallmentSummaryResponse>(await bob.Client.GetAsync($"{Plans}/summary"), HttpStatusCode.OK)).Total);
        Assert.Equal((200m, 1), ((await GetPlanAsync(plan.Plan.Id)).Plan.Amounts.Remaining, (await GetPlanAsync(plan.Plan.Id)).Payments.Count));
    }

    [Fact]
    public async Task SemLogin401_ESemCsrf400()
    {
        var plan = await CreateAsync(10m, 1, D(2026, 7, 10));
        using var anonymous = CreateAnonymousSession();
        await AssertStatusAsync(await anonymous.Client.GetAsync(Plans), HttpStatusCode.Unauthorized);

        Alice.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        await AssertStatusAsync(await PayRawAsync(plan.Plan.Id, 1), HttpStatusCode.BadRequest);
        Assert.Empty((await GetPlanAsync(plan.Plan.Id)).Payments);
    }

    [Theory]
    [InlineData("installments/1/pay", "installments/1/pay", -100)]
    [InlineData("installments/1/pay", "pay-off", null)]
    [InlineData("installments/1/pay", "installments/1/cancel", null)]
    [InlineData("pay-off", "end", null)]
    public async Task OperacoesSimultaneas_UmaPassaEAOutraDa409(string first, string second, int? balance)
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));

        await AssertOneWinsAsync(() => PostAsync($"{Plans}/{plan.Plan.Id}/{first}"), () => PostAsync($"{Plans}/{plan.Plan.Id}/{second}"));

        var after = await GetPlanAsync(plan.Plan.Id);
        Assert.Equal(-after.Plan.Amounts.Settled, await BalanceAsync());
        Assert.True(after.Payments.Count <= 1);
        if (balance is int expected)
        {
            Assert.Equal(expected, await BalanceAsync());
        }
    }

    [Fact]
    public async Task EstornosSimultaneos_EEstornoComOutraOperacao_409()
    {
        var plan = await CreateAsync(300m, 3, D(2026, 7, 10));
        var paid = await PayAsync(plan.Plan.Id, 1);
        await AssertOneWinsAsync(() => ReverseRawAsync(paid.TransactionId!.Value), () => ReverseRawAsync(paid.TransactionId!.Value));
        Assert.Equal(0m, await BalanceAsync());

        var again = await PayAsync(plan.Plan.Id, 1);
        await AssertOneWinsAsync(() => ReverseRawAsync(again.TransactionId!.Value), () => PostAsync($"{Plans}/{plan.Plan.Id}/end"));
        Assert.Equal(-(await GetPlanAsync(plan.Plan.Id)).Plan.Amounts.Settled, await BalanceAsync());
    }

    // ---------- Apoio ----------

    private object Body(decimal total, int installments, DateOnly first, int? paid = null, Guid? category = null, Guid? source = null, string? notes = null) => new
    {
        description = "Notebook", totalAmount = total, installments, firstDueDate = first,
        categoryId = category ?? Lazer, sourceId = source ?? Bank, paidInstallments = paid, notes,
    };

    private async Task<InstallmentPlanDetailResponse> CreateAsync(decimal total, int installments, DateOnly first, int? paid = null, Guid? category = null) =>
        await ReadAsync<InstallmentPlanDetailResponse>(await PostAsync(Plans, Body(total, installments, first, paid, category)), HttpStatusCode.Created);

    private Task<InstallmentPlanDetailResponse> GetPlanAsync(Guid id) => GetAsync<InstallmentPlanDetailResponse>($"{Plans}/{id}");

    private Task<HttpResponseMessage> PayRawAsync(Guid id, int number, object? body = null) => PostAsync($"{Plans}/{id}/installments/{number}/pay", body);

    private async Task<PlanOperationResponse> PayAsync(Guid id, int number, object? body = null) =>
        await ReadAsync<PlanOperationResponse>(await PayRawAsync(id, number, body), HttpStatusCode.Created);

    private Task<HttpResponseMessage> ChangeRawAsync(Guid id, params object[] installments) =>
        Alice.Client.PatchAsJsonAsync($"{Plans}/{id}/installments", new { installments });
}
