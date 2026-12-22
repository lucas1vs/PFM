using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.Application.Budgets;
using PFM.Application.FinancialSources;
using PFM.Application.Recurrences;
using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Application.Transactions;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;
using PFM.Tests.Api.Planning;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.SavingsBoxes;

/// <summary>Caixinhas pela API real, com SQL Server real: cadastro, movimentos, integridade, isolamento e recorrência.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SavingsBoxesEndpointsTests(SqlServerFixture database) : PlanningApiTest(database)
{
    private const string Boxes = "/api/v1/savings-boxes";
    private const string Recurrences = "/api/v1/recurrences";

    private static readonly DateOnly Today = D(2026, 6, 15);

    // ---------- Cadastro ----------

    [Fact]
    public async Task CriarIndependente_SemMetaNemSaldo_NasceVazia_SemLancamento()
    {
        using var response = await PostAsync(Boxes, new { name = " Poupança ", initialBalance = 0m });
        var location = response.Headers.Location?.AbsolutePath;
        var box = await ReadAsync<SavingsBoxResponse>(response, HttpStatusCode.Created);

        Assert.Equal($"{Boxes}/{box.Id}", location);
        Assert.Equal(("Poupança", 0m, null, null, null, null, false),
            (box.Name, box.Balance, box.Goal, box.Purpose, box.Deadline, box.LinkedSourceId, box.IsClosed));
        Assert.Equal(box, await BoxAsync(box.Id));
        Assert.Empty((await MovementsAsync(box.Id)).Items);
    }

    [Fact]
    public async Task Meta_MostraOProgresso_EPodePassarDe100()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Viagem", purpose = "Chile", targetAmount = 300m, deadline = D(2026, 12, 1) });
        Assert.Equal((new SavingsGoal(300m, 0m, 300m, false), D(2026, 12, 1), "Chile"), (box.Goal, box.Deadline, box.Purpose));

        Assert.Equal(new SavingsGoal(300m, 33.33m, 200m, false), (await DepositAsync(box.Id, 100m)).Box.Goal);
        Assert.Equal(new SavingsGoal(300m, 99.99m, 0.01m, false), (await DepositAsync(box.Id, 199.99m)).Box.Goal);
        Assert.Equal(new SavingsGoal(300m, 116.66m, 0m, true), (await DepositAsync(box.Id, 50.01m)).Box.Goal);
    }

    [Fact]
    public async Task SaldoInicial_SaiDaFonte_OuEntraComoAjuste_ESemReceita()
    {
        await FundBankAsync();
        var fromSource = await CreateAsync(new { name = "A", initialBalance = 1_000m, initialBalanceSourceId = Bank });
        var linked = await CreateAsync(new { name = "B", linkedSourceId = Bank, initialBalance = 500m, initialBalanceDate = D(2026, 6, 1) });
        Assert.Equal((1_000m, 500m, 3_500m, 5_000m), (fromSource.Balance, linked.Balance, await BalanceAsync(), await AssetsAsync()));

        // Dinheiro que não estava em fonte nenhuma: entra nos ativos, sem virar receita.
        var outside = await CreateAsync(new { name = "C", initialBalance = 200m, initialBalanceOutsideSources = true });
        var linkedOutside = await CreateAsync(new { name = "D", linkedSourceId = Bank, initialBalance = 50m, initialBalanceOutsideSources = true });
        Assert.Equal((200m, 50m, 3_500m, 5_250m), (outside.Balance, linkedOutside.Balance, await BalanceAsync(), await AssetsAsync()));

        var opening = Assert.Single((await MovementsAsync(linked.Id)).Items);
        Assert.Equal((SavingsMovementKind.Opening, 500m, D(2026, 6, 1), "Banco"),
            (opening.Kind, opening.Amount, opening.Date, opening.Counterpart!.Name));
        var adjustment = Assert.Single((await MovementsAsync(outside.Id)).Items);
        Assert.Equal((SavingsMovementKind.Opening, 200m, null), (adjustment.Kind, adjustment.Amount, adjustment.Counterpart));
        await AssertNoIncomeOrExpenseAsync(income: 0m);
    }

    [Fact]
    public async Task Criar_ComDadosInvalidos_Recusa()
    {
        await AssertFieldAsync(await PostAsync(Boxes, new { name = " " }), "Name");
        await AssertFieldAsync(await PostAsync(Boxes, new { name = "X", targetAmount = 0m }), "TargetAmount");
        await AssertFieldAsync(await PostAsync(Boxes, new { name = "X", initialBalance = -1m, initialBalanceOutsideSources = true }), "InitialBalance");
        await AssertFieldAsync(await PostAsync(Boxes, new { name = "X", initialBalance = 1.001m, initialBalanceOutsideSources = true }), "InitialBalance");
        // Independente com saldo: sem dizer a origem, o dinheiro poderia ser contado duas vezes.
        await AssertFieldAsync(await PostAsync(Boxes, new { name = "X", initialBalance = 10m }), "InitialBalanceSourceId");
        await AssertFieldAsync(await PostAsync(Boxes, new
        {
            name = "X", initialBalance = 10m, initialBalanceSourceId = Bank, initialBalanceOutsideSources = true,
        }), "InitialBalanceSourceId");
        await AssertRuleAsync(await PostAsync(Boxes, new { name = "X", deadline = D(2026, 6, 14) }), SavingsBox.DeadlineInPastMessage);
        await AssertRuleAsync(await PostAsync(Boxes, new { name = "X", initialBalance = 1m, initialBalanceSourceId = Bank, initialBalanceDate = D(2026, 6, 16) }),
            "Lançamento com data futura só pode ser criado como previsto.");
        await AssertStatusAsync(await PostAsync(Boxes, new { name = "X", linkedSourceId = Guid.NewGuid() }), HttpStatusCode.NotFound);

        var other = await CreateAsync(new { name = "Outra" });
        await AssertStatusAsync(await PostAsync(Boxes, new { name = "X", linkedSourceId = other.Id }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await PostAsync("/api/v1/financial-sources/" + Bank + "/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PostAsync(Boxes, new { name = "X", linkedSourceId = Bank }), HttpStatusCode.UnprocessableEntity);

        Assert.Equal(["Outra"], (await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true")).Select(b => b.Name));
    }

    [Fact]
    public async Task NomeUnico_EntreFontesECaixinhasAtivas()
    {
        var box = await CreateAsync(new { name = "Viagem" });
        await AssertStatusAsync(await PostAsync(Boxes, new { name = "VIAGEM" }), HttpStatusCode.Conflict);
        await AssertStatusAsync(await PostAsync(Boxes, new { name = "banco" }), HttpStatusCode.Conflict);
        await AssertStatusAsync(await PostAsync("/api/v1/financial-sources", new { name = "viagem", type = "Cash" }), HttpStatusCode.Conflict);
        await AssertStatusAsync(await PatchAsync(box.Id, new { name = "Banco" }), HttpStatusCode.Conflict);

        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/close"), HttpStatusCode.OK);
        await CreateAsync(new { name = "Viagem" }); // encerrar libera o nome
    }

    [Fact]
    public async Task Editar_MudaSoOCadastro_NuncaOSaldo()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "PC", initialBalance = 100m, initialBalanceSourceId = Bank, targetAmount = 500m, deadline = D(2026, 7, 1) });

        var renamed = await ReadAsync<SavingsBoxResponse>(await PatchAsync(box.Id, new
        {
            name = "Notebook", purpose = "Trabalho", targetAmount = 200m, balance = 9_999m, linkedSourceId = Bank,
        }), HttpStatusCode.OK);
        Assert.Equal(("Notebook", "Trabalho", 100m, new SavingsGoal(200m, 50m, 100m, false), D(2026, 7, 1), null),
            (renamed.Name, renamed.Purpose, renamed.Balance, renamed.Goal, renamed.Deadline, renamed.LinkedSourceId));

        // Com o prazo vencido, os outros campos continuam editáveis.
        Clock.Set(2026, 8, 1);
        var cleared = await ReadAsync<SavingsBoxResponse>(await PatchAsync(box.Id, new { purpose = "", removeTarget = true }), HttpStatusCode.OK);
        Assert.Equal((null, null, D(2026, 7, 1)), (cleared.Purpose, cleared.Goal, cleared.Deadline));
        await AssertRuleAsync(await PatchAsync(box.Id, new { deadline = D(2026, 7, 31) }), SavingsBox.DeadlineInPastMessage);
        Assert.Null((await ReadAsync<SavingsBoxResponse>(await PatchAsync(box.Id, new { removeDeadline = true }), HttpStatusCode.OK)).Deadline);
        await AssertFieldAsync(await PatchAsync(box.Id, new { }), "body");
        await AssertFieldAsync(await PatchAsync(box.Id, new { targetAmount = 1m, removeTarget = true }), "TargetAmount");
        Assert.Equal(100m, (await BoxAsync(box.Id)).Balance);
    }

    // ---------- Movimentos ----------

    [Fact]
    public async Task DepositoERetirada_MudamSoOsSaldos_NuncaReceitaDespesaNemAtivos()
    {
        await FundBankAsync();
        var wallet = await CreateSourceAsync(Alice, "Carteira", "Cash");
        var box = await CreateAsync(new { name = "Reserva" });

        var deposit = await DepositAsync(box.Id, 500m);
        Assert.Equal((500m, 4_500m, 5_000m), (deposit.Box.Balance, await BalanceAsync(), await AssetsAsync()));
        var entry = await GetAsync<TransactionResponse>($"{Transactions}/{deposit.TransactionId}");
        Assert.Equal((TransactionType.Transfer, Bank, box.Id, null, TransactionStatus.Confirmed),
            (entry.Type, entry.SourceId, entry.DestinationSourceId, entry.CategoryId, entry.Status));

        // Independente: a retirada pode ir para outra fonte.
        Assert.Equal(379.50m, (await WithdrawAsync(box.Id, new { amount = 120.50m, sourceId = wallet })).Box.Balance);
        Assert.Equal((120.50m, 4_500m, 5_000m), (await BalanceAsync(wallet), await BalanceAsync(), await AssetsAsync()));

        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 379.51m, sourceId = Bank }),
            SavingsBoxStatement.InsufficientBalanceMessage);
        Assert.Equal(0m, (await WithdrawAsync(box.Id, new { sourceId = Bank })).Box.Balance); // sem valor: tudo
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { sourceId = Bank }), SavingsBoxStatement.EmptyMessage);
        Assert.Equal((4_879.50m, 5_000m), (await BalanceAsync(), await AssetsAsync()));
        await AssertNoIncomeOrExpenseAsync(income: 0m);
    }

    [Fact]
    public async Task RelatoriosEOrcamento_NaoMudamComOsMovimentosDaCaixinha()
    {
        await IncomeAsync(3_000m, Today);
        await ExpenseAsync(400m, Today);
        await AssertStatusAsync(await Alice.Client.PutAsJsonAsync($"{Budgets}/2026-06", new { items = new[] { new { categoryId = Alimentacao, percent = 50m } } }), HttpStatusCode.OK);
        var before = await ReportsAsync();

        var box = await CreateAsync(new { name = "A", initialBalance = 300m, initialBalanceSourceId = Bank });
        var other = await CreateAsync(new { name = "B", initialBalance = 70m, initialBalanceOutsideSources = true });
        var deposit = await DepositAsync(box.Id, 200m);
        await WithdrawAsync(box.Id, new { amount = 50m, sourceId = Bank });
        await TransferAsync(box.Id, other.Id, 100m);
        await ReverseAsync(deposit.TransactionId);
        await AssertStatusAsync(await RecurringAsync(box.Id, new { amount = 10m, sourceId = Bank, frequency = "Weekly", startDate = Today }), HttpStatusCode.Created);

        Assert.Equal(before, await ReportsAsync());
        Assert.Equal((150m, 170m, 2_600m + 70m), ((await BoxAsync(box.Id)).Balance, (await BoxAsync(other.Id)).Balance, await AssetsAsync()));
    }

    [Fact]
    public async Task Integrada_UsaAVinculada_ERecusaOutraFonte()
    {
        await FundBankAsync();
        var wallet = await CreateSourceAsync(Alice, "Carteira", "Cash");
        var box = await CreateAsync(new { name = "Reserva", linkedSourceId = Bank });

        Assert.Equal(100m, (await ReadAsync<SavingsOperationResponse>(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 100m }), HttpStatusCode.Created)).Box.Balance);
        Assert.Equal(60m, (await WithdrawAsync(box.Id, new { amount = 40m })).Box.Balance);
        Assert.Equal(4_940m, await BalanceAsync());
        const string message = "Esta caixinha só movimenta com a fonte vinculada a ela.";
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 1m, sourceId = wallet }), message);
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 1m, sourceId = wallet }), message);

        // Fonte arquivada: trava depósito e retirada, mas o dinheiro ainda sai para outra caixinha.
        var other = await CreateAsync(new { name = "Livre" });
        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{Bank}/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 1m }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 1m }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(60m, (await TransferAsync(box.Id, other.Id)).DestinationBox!.Balance);
    }

    [Theory]
    [InlineData("MealVoucher")]
    [InlineData("FoodVoucher")]
    [InlineData("TransportVoucher")]
    [InlineData("Cash")]
    [InlineData("Other")]
    public async Task Integrada_SoComContaBancaria_EAIndependenteSegueComQualquerFonte(string type)
    {
        var source = await CreateSourceAsync(Alice, "Outra fonte", type);
        await AssertRuleAsync(await PostAsync(Boxes, new { name = "Reserva", linkedSourceId = source }), SavingsBox.LinkOnlyToBankAccountMessage);
        Assert.Empty(await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true"));

        var free = await CreateAsync(new { name = "Reserva" });
        await AssertStatusAsync(await PostAsync($"{Boxes}/{free.Id}/deposits", new { amount = 5m, sourceId = source }), HttpStatusCode.Created);
        Assert.Equal((null, 5m), ((await BoxAsync(free.Id)).LinkedSourceId, (await BoxAsync(free.Id)).Balance));
    }

    [Fact]
    public async Task Integrada_ContaArquivada_Recusa_ENadaEGravado()
    {
        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{Bank}/archive"), HttpStatusCode.NoContent);
        await AssertStatusAsync(await PostAsync(Boxes, new { name = "Reserva", linkedSourceId = Bank }), HttpStatusCode.UnprocessableEntity);
        Assert.Empty(await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true"));
    }

    [Fact]
    public async Task ValoresEFontesInvalidos_Recusa()
    {
        var box = await CreateAsync(new { name = "Reserva", initialBalance = 100m, initialBalanceOutsideSources = true });
        var other = await CreateAsync(new { name = "Outra" });
        foreach (var amount in new[] { 0m, -5m, 1.001m, 1_000_000_000_000m })
        {
            await AssertFieldAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount, sourceId = Bank }), "Amount");
            await AssertFieldAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount, sourceId = Bank }), "Amount");
            await AssertFieldAsync(await PostAsync($"{Boxes}/{box.Id}/transfers", new { amount, destinationBoxId = other.Id }), "Amount");
        }

        await AssertFieldAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { sourceId = Bank }), "Amount");
        await AssertFieldAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 1m }), "SourceId"); // independente
        await AssertFieldAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 1m }), "SourceId");
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 1m, sourceId = other.Id }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/transfers", new { amount = 1m, destinationBoxId = Bank }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await PostAsync($"{Boxes}/{Bank}/deposits", new { amount = 1m, sourceId = Bank }), HttpStatusCode.NotFound);
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/transfers", new { amount = 1m, destinationBoxId = box.Id }),
            "A caixinha de origem e a de destino devem ser diferentes.");
        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 1m, sourceId = Bank, date = D(2026, 6, 16) }), HttpStatusCode.UnprocessableEntity);
        Assert.Equal((100m, 0m), ((await BoxAsync(box.Id)).Balance, await BalanceAsync()));
    }

    [Fact]
    public async Task RetiradaComDataPassada_ConfereOSaldoDaqueleDia()
    {
        var box = await CreateAsync(new { name = "R", initialBalance = 100m, initialBalanceOutsideSources = true, initialBalanceDate = D(2026, 6, 10) });
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 50m, sourceId = Bank, date = D(2026, 6, 9) }),
            SavingsBoxStatement.InsufficientOnDateMessage);
        Assert.Equal(50m, (await WithdrawAsync(box.Id, new { amount = 50m, sourceId = Bank, date = D(2026, 6, 10) })).Box.Balance);
    }

    [Fact]
    public async Task Historico_MostraOsDoisLadosDaTransferencia_EOsEstornos()
    {
        await FundBankAsync();
        var a = await CreateAsync(new { name = "A", initialBalance = 100m, initialBalanceSourceId = Bank, initialBalanceDate = D(2026, 6, 1) });
        var b = await CreateAsync(new { name = "B" });
        var transfer = await TransferAsync(a.Id, b.Id, 30m, D(2026, 6, 10));
        var deposit = await DepositAsync(a.Id, 20m, D(2026, 6, 12));
        await ReverseAsync(deposit.TransactionId, Today);

        var history = (await MovementsAsync(a.Id)).Items;
        Assert.Equal(
            [(SavingsMovementKind.Deposit, -20m, "Banco"), (SavingsMovementKind.Deposit, 20m, "Banco"), (SavingsMovementKind.TransferOut, -30m, "B"), (SavingsMovementKind.Opening, 100m, "Banco")],
            history.Select(m => (m.Kind, m.Amount, m.Counterpart!.Name)));
        Assert.Equal(deposit.TransactionId, history[0].ReversalOfId);
        Assert.Equal(70m, history.Sum(m => m.Amount));

        var received = Assert.Single((await MovementsAsync(b.Id)).Items);
        Assert.Equal((transfer.TransactionId, SavingsMovementKind.TransferIn, 30m, new SavingsCounterpart(a.Id, "A", true)),
            (received.TransactionId, received.Kind, received.Amount, received.Counterpart));

        var page = await MovementsAsync(a.Id, "?from=2026-06-02&pageSize=2&page=2");
        Assert.Equal((3, 1), (page.TotalCount, page.Items.Count));
        await AssertFieldAsync(await Alice.Client.GetAsync($"{Boxes}/{a.Id}/movements?from=2026-06-02&to=2026-06-01"), "To");
    }

    [Fact]
    public async Task Estorno_ConfereOSaldoDaCaixinha()
    {
        await FundBankAsync();
        var a = await CreateAsync(new { name = "A" });
        var b = await CreateAsync(new { name = "B" });
        var deposit = await DepositAsync(a.Id, 100m);
        var transfer = await TransferAsync(a.Id, b.Id, 80m);

        // O dinheiro já foi para a B: estornar o depósito deixaria a A negativa.
        await AssertRuleAsync(await ReverseRawAsync(deposit.TransactionId), SavingsBoxStatement.InsufficientBalanceMessage);
        await ReverseAsync(transfer.TransactionId);
        await ReverseAsync(deposit.TransactionId);
        Assert.Equal((0m, 0m, 5_000m), ((await BoxAsync(a.Id)).Balance, (await BoxAsync(b.Id)).Balance, await BalanceAsync()));

        var opened = await CreateAsync(new { name = "C", initialBalance = 10m, initialBalanceOutsideSources = true });
        await ReverseAsync((await MovementsAsync(opened.Id)).Items[0].TransactionId);
        Assert.Equal((0m, 5_000m), ((await BoxAsync(opened.Id)).Balance, await AssetsAsync()));
        Assert.All((await MovementsAsync(opened.Id)).Items, m => Assert.Equal(SavingsMovementKind.Opening, m.Kind));
    }

    [Fact]
    public async Task ConfirmarOuEditarMovimentoJaConfirmado_Recusa_ENaoMudaOSaldo()
    {
        await FundBankAsync();
        var a = await CreateAsync(new { name = "A" });
        var b = await CreateAsync(new { name = "B" });
        var deposit = await DepositAsync(a.Id, 100m);
        var transfer = await TransferAsync(a.Id, b.Id, 60m);
        var withdrawal = await ReadAsync<SavingsOperationResponse>(
            await PostAsync($"{Boxes}/{a.Id}/withdrawals", new { amount = 10m, sourceId = Bank }), HttpStatusCode.Created);

        foreach (var id in new[] { deposit.TransactionId, transfer.TransactionId, withdrawal.TransactionId })
        {
            await AssertRuleAsync(await PostAsync($"{Transactions}/{id}/confirm"), Transaction.OnlyPendingIsConfirmedMessage);
            await AssertRuleAsync(await Alice.Client.PatchAsJsonAsync($"{Transactions}/{id}", new { amount = 1m }), Transaction.OnlyPendingValuesMessage);
        }

        Assert.Equal((30m, 60m), ((await BoxAsync(a.Id)).Balance, (await BoxAsync(b.Id)).Balance));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task OperacoesAleatorias_SaldosBatem_AtivosNuncaMudam_ENuncaFicaNegativo(int seed)
    {
        await FundBankAsync();
        var random = new Random(seed);
        var boxes = new List<Guid>();
        foreach (var name in new[] { "A", "B", "C" })
        {
            boxes.Add((await CreateAsync(new { name })).Id);
        }

        var expected = boxes.ToDictionary(id => id, _ => 0m);
        for (var i = 0; i < 40; i++)
        {
            var id = boxes[random.Next(3)];
            var other = boxes.First(x => x != id);
            var amount = random.Next(1, 20_000) / 100m;
            var kind = random.Next(3);
            using var response = kind switch
            {
                0 => await PostAsync($"{Boxes}/{id}/deposits", new { amount, sourceId = Bank }),
                1 => await PostAsync($"{Boxes}/{id}/withdrawals", new { amount, sourceId = Bank }),
                _ => await PostAsync($"{Boxes}/{id}/transfers", new { amount, destinationBoxId = other }),
            };
            var allowed = kind == 0 || amount <= expected[id];
            Assert.Equal(allowed ? HttpStatusCode.Created : HttpStatusCode.UnprocessableEntity, response.StatusCode);
            if (allowed)
            {
                expected[id] += kind == 0 ? amount : -amount;
                expected[other] += kind == 2 ? amount : 0m;
            }
        }

        var listed = await GetAsync<List<SavingsBoxResponse>>(Boxes);
        Assert.Equal(expected.OrderBy(x => x.Key), listed.ToDictionary(b => b.Id, b => b.Balance).OrderBy(x => x.Key));
        Assert.All(listed, b => Assert.True(b.Balance >= 0m));
        Assert.Equal(5_000m, await AssetsAsync());
        foreach (var id in boxes)
        {
            Assert.Equal(expected[id], (await MovementsAsync(id, "?pageSize=100")).Items.Sum(m => m.Amount));
        }
    }

    // ---------- Concorrência e atomicidade ----------

    [Fact]
    public async Task OperacoesSimultaneas_UmaVence_EASaidaNuncaPassaDoSaldo()
    {
        var a = await CreateAsync(new { name = "A", initialBalance = 100m, initialBalanceOutsideSources = true });
        var b = await CreateAsync(new { name = "B" });
        Task<HttpResponseMessage> Withdraw(decimal amount) => PostAsync($"{Boxes}/{a.Id}/withdrawals", new { amount, sourceId = Bank });
        Task<HttpResponseMessage> Transfer() => PostAsync($"{Boxes}/{a.Id}/transfers", new { amount = 60m, destinationBoxId = b.Id });

        await AssertOneWinsAsync(() => Withdraw(60m), Transfer);
        Assert.Equal((40m, 100m), ((await BoxAsync(a.Id)).Balance, await AssetsAsync()));

        await AssertOneWinsAsync(() => Withdraw(40m), () => Withdraw(40m));
        Assert.Equal((0m, 100m), ((await BoxAsync(a.Id)).Balance, await AssetsAsync()));

        // Encerrar disputa com um depósito, e também com a criação de um depósito recorrente.
        await AssertOneWinsAsync(() => PostAsync($"{Boxes}/{a.Id}/close"), () => PostAsync($"{Boxes}/{a.Id}/deposits", new { amount = 5m, sourceId = Bank }));
        var final = await BoxAsync(a.Id);
        Assert.Equal(final.IsClosed ? 0m : 5m, final.Balance);
        var empty = await CreateAsync(new { name = "Vazia" });
        await AssertOneWinsAsync(() => PostAsync($"{Boxes}/{empty.Id}/close"),
            () => RecurringAsync(empty.Id, new { amount = 5m, sourceId = Bank, frequency = "Monthly", startDate = D(2026, 9, 1) }));
    }

    [Fact]
    public async Task EstornoSimultaneoComRetirada_UmVence()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "A" });
        var deposit = await DepositAsync(box.Id, 100m);

        await AssertOneWinsAsync(() => ReverseRawAsync(deposit.TransactionId),
            () => PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 100m, sourceId = Bank }));
        Assert.Equal((0m, 5_000m), ((await BoxAsync(box.Id)).Balance, await BalanceAsync()));
    }

    // ---------- Outros módulos ----------

    [Fact]
    public async Task ForaDasRotasDela_ACaixinhaNaoExisteComoFonte()
    {
        var box = await CreateAsync(new { name = "Reserva", initialBalance = 100m, initialBalanceOutsideSources = true });
        var id = box.Id;

        Assert.Equal([Bank], (await GetAsync<List<FinancialSourceResponse>>("/api/v1/financial-sources?includeArchived=true")).Select(s => s.Id));
        await AssertFieldAsync(await PostAsync("/api/v1/financial-sources", new { name = "X", type = "SavingsBox" }), "Type");
        var source = $"/api/v1/financial-sources/{id}";
        HttpResponseMessage[] missing =
        [
            await Alice.Client.GetAsync(source), await Alice.Client.GetAsync($"{source}/balance"),
            await Alice.Client.PatchAsJsonAsync(source, new { name = "Y" }), await PostAsync($"{source}/archive"), await PostAsync($"{source}/unarchive"),
            await EntryRawAsync(new { type = "Expense", amount = 1m, date = Today, sourceId = id, categoryId = Alimentacao }),
            await EntryRawAsync(new { type = "Adjustment", amount = -100m, date = Today, sourceId = id }),
            await EntryRawAsync(new { type = "Transfer", amount = 1m, date = Today, sourceId = id, destinationSourceId = Bank }),
            await EntryRawAsync(new { type = "Transfer", amount = 1m, date = Today, sourceId = Bank, destinationSourceId = id }),
            await PostAsync(Recurrences, new { type = "Expense", amount = 1m, sourceId = id, categoryId = Alimentacao, frequency = "Monthly", startDate = Today }),
            await PostAsync(Plans, new { description = "X", totalAmount = 10m, installments = 2, firstDueDate = Today, categoryId = Alimentacao, sourceId = id }),
        ];
        foreach (var response in missing)
        {
            await AssertStatusAsync(response, HttpStatusCode.NotFound);
        }

        // Um previsto comum também não vira depósito por edição.
        var pending = await EntryAsync("Expense", 5m, Today, pending: true);
        await AssertStatusAsync(await Alice.Client.PatchAsJsonAsync($"{Transactions}/{pending}", new { sourceId = id }), HttpStatusCode.NotFound);
        Assert.Equal(100m, (await BoxAsync(id)).Balance);
    }

    [Fact]
    public async Task PagamentoDeFatura_NaoUsaACaixinha()
    {
        var box = await CreateAsync(new { name = "Reserva", initialBalance = 100m, initialBalanceOutsideSources = true });
        var card = (await ReadAsync<JsonElement>(await PostAsync("/api/v1/credit-cards", new { name = "Roxo", limit = 500m, closingDay = 20, dueDay = 28 }), HttpStatusCode.Created)).GetProperty("id").GetGuid();
        await AssertStatusAsync(await PostAsync($"/api/v1/credit-cards/{card}/purchases", new { description = "X", totalAmount = 50m, date = Today, categoryId = Alimentacao }), HttpStatusCode.Created);
        var invoice = (await GetAsync<JsonElement>($"/api/v1/credit-cards/{card}/invoices"))[0].GetProperty("id").GetGuid();

        await AssertStatusAsync(await PostAsync($"/api/v1/credit-cards/{card}/invoices/{invoice}/payments", new { sourceId = box.Id, amount = 50m }), HttpStatusCode.NotFound);
        Assert.Equal(100m, (await BoxAsync(box.Id)).Balance);
    }

    // ---------- Isolamento ----------

    [Fact]
    public async Task OutroUsuario_Recebe404EmTudo_ENaoMudaNada()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Reserva" });
        var deposit = await DepositAsync(box.Id, 100m);
        using var bob = await LoggedInSessionAsync();
        var bobBank = await CreateSourceAsync(bob, "Banco");
        async Task<HttpResponseMessage> Post(string url, object body) => await bob.Client.PostAsJsonAsync(url, body);
        var bobBox = (await ReadAsync<SavingsBoxResponse>(await Post(Boxes, new { name = "Reserva", initialBalance = 50m, initialBalanceOutsideSources = true }), HttpStatusCode.Created)).Id;

        var url = $"{Boxes}/{box.Id}";
        HttpResponseMessage[] responses =
        [
            await bob.Client.GetAsync(url), await bob.Client.GetAsync($"{url}/movements"), await bob.Client.GetAsync($"{url}/recurring-deposits"),
            await bob.Client.GetAsync($"{url}/closures"),
            await bob.Client.PatchAsJsonAsync(url, new { name = "Minha" }), await Post($"{url}/close", new { }), await Post($"{url}/reopen", new { }),
            await Post($"{url}/deposits", new { amount = 1m, sourceId = bobBank }), await Post($"{url}/withdrawals", new { amount = 1m, sourceId = bobBank }),
            await Post($"{url}/transfers", new { amount = 1m, destinationBoxId = bobBox }),
            await Post($"{url}/recurring-deposits", new { amount = 1m, sourceId = bobBank, frequency = "Monthly", startDate = Today }),
            // Recursos da Alice usados a partir das caixinhas do Bob.
            await Post(Boxes, new { name = "X", linkedSourceId = Bank }), await Post(Boxes, new { name = "X", initialBalance = 1m, initialBalanceSourceId = Bank }),
            await Post($"{Boxes}/{bobBox}/deposits", new { amount = 1m, sourceId = Bank }), await Post($"{Boxes}/{bobBox}/withdrawals", new { amount = 1m, sourceId = Bank }),
            await Post($"{Boxes}/{bobBox}/transfers", new { amount = 1m, destinationBoxId = box.Id }),
            await Post($"{Boxes}/{bobBox}/recurring-deposits", new { amount = 1m, sourceId = Bank, frequency = "Monthly", startDate = Today }),
            await Post($"{Transactions}/{deposit.TransactionId}/reverse", new { }),
        ];
        foreach (var response in responses)
        {
            await AssertStatusAsync(response, HttpStatusCode.NotFound);
        }

        Assert.Equal([bobBox], (await ReadAsync<List<SavingsBoxResponse>>(await bob.Client.GetAsync($"{Boxes}?includeClosed=true"), HttpStatusCode.OK)).Select(b => b.Id));
        Assert.Equal((100m, 4_900m, "Reserva"), ((await BoxAsync(box.Id)).Balance, await BalanceAsync(), (await BoxAsync(box.Id)).Name));

        using var anonymous = CreateAnonymousSession();
        await AssertStatusAsync(await anonymous.Client.GetAsync(Boxes), HttpStatusCode.Unauthorized);
    }

    // ---------- Encerramento ----------

    [Fact]
    public async Task Encerrar_ExigeSaldoZero_PreservaOHistorico_EBloqueiaOResto()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Reserva" });
        var other = await CreateAsync(new { name = "Outra", initialBalance = 10m, initialBalanceOutsideSources = true });
        await DepositAsync(box.Id, 100m);
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/close"), SavingsBoxStatement.CloseWithBalanceMessage);

        var withdrawal = await WithdrawAsync(box.Id, new { sourceId = Bank });
        var closed = await ReadAsync<SavingsBoxResponse>(await PostAsync($"{Boxes}/{box.Id}/close"), HttpStatusCode.OK);
        Assert.True(closed.IsClosed && closed.ClosedAt is not null);

        HttpResponseMessage[] blocked =
        [
            await PostAsync($"{Boxes}/{box.Id}/deposits", new { amount = 1m, sourceId = Bank }),
            await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 1m, sourceId = Bank }),
            await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { sourceId = Bank }),
            await PostAsync($"{Boxes}/{box.Id}/transfers", new { destinationBoxId = other.Id }),
            await PostAsync($"{Boxes}/{other.Id}/transfers", new { amount = 1m, destinationBoxId = box.Id }),
            await RecurringAsync(box.Id, new { amount = 1m, sourceId = Bank, frequency = "Monthly", startDate = Today }),
            await PatchAsync(box.Id, new { name = "Nova" }),
            await PostAsync($"{Boxes}/{box.Id}/close"),
            await ReverseRawAsync(withdrawal.TransactionId), // devolveria saldo a uma caixinha encerrada: reabrir antes
        ];
        foreach (var response in blocked)
        {
            await AssertRuleAsync(response, SavingsBoxStatement.ClosedMessage);
        }

        Assert.Equal([-100m, 100m], (await MovementsAsync(box.Id)).Items.Select(m => m.Amount).Order());
        Assert.Equal([other.Id], (await GetAsync<List<SavingsBoxResponse>>(Boxes)).Select(b => b.Id));
        Assert.Equal(2, (await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true")).Count);
        Assert.Equal(5_010m, await AssetsAsync());
    }

    // ---------- Reabertura ----------

    [Fact]
    public async Task Reabrir_NaoMudaSaldoNemHistorico_EGuardaAsDatas()
    {
        var box = await ClosedBoxAsync();
        var before = (await MovementsAsync(box.Id)).Items;
        var closedAt = (await BoxAsync(box.Id)).ClosedAt!.Value;

        Clock.Set(2026, 6, 20);
        var reopened = await ReopenAsync(box.Id);
        Assert.Equal((false, null, 0m), (reopened.IsClosed, reopened.ClosedAt, reopened.Balance));
        Assert.Equal(before, (await MovementsAsync(box.Id)).Items);
        Assert.Equal(5_000m, await AssetsAsync());
        var reopenedAt = Clock.GetUtcNow();
        Assert.Equal([new(closedAt, reopenedAt)], await ClosuresAsync(box.Id));

        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/reopen"), SavingsBoxStatement.NotClosedMessage);

        // Encerrar de novo cria outro registro; o primeiro fica como estava.
        Clock.Set(2026, 6, 25);
        await CloseAsync(box.Id);
        Assert.Equal([new(Clock.GetUtcNow(), null), new(closedAt, reopenedAt)], await ClosuresAsync(box.Id));
        Assert.True((await BoxAsync(box.Id)).IsClosed);
    }

    [Fact]
    public async Task Reabrir_VoltaAMovimentar()
    {
        var box = await ClosedBoxAsync();
        await ReopenAsync(box.Id);

        await DepositAsync(box.Id, 30m);
        Assert.Equal(20m, (await WithdrawAsync(box.Id, new { amount = 10m, sourceId = Bank })).Box.Balance);
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 21m, sourceId = Bank }), SavingsBoxStatement.InsufficientBalanceMessage);
        await AssertStatusAsync(await PatchAsync(box.Id, new { purpose = "De novo" }), HttpStatusCode.OK);
        await AssertStatusAsync(await RecurringAsync(box.Id, new { amount = 1m, sourceId = Bank, frequency = "Monthly", startDate = Today }), HttpStatusCode.Created);
        Assert.Equal((4_980m, 5_000m), (await BalanceAsync(), await AssetsAsync()));
        await AssertNoIncomeOrExpenseAsync(income: 0m);
    }

    [Fact]
    public async Task Reabrir_EEstornar_ComAsRegrasDeQualquerEstorno()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Reserva" });
        var deposit = await DepositAsync(box.Id, 500m);
        var withdrawal = await WithdrawAsync(box.Id, new { sourceId = Bank });
        await CloseAsync(box.Id);
        await AssertRuleAsync(await ReverseRawAsync(withdrawal.TransactionId), SavingsBoxStatement.ClosedMessage);
        await ReopenAsync(box.Id);

        // Reabrir não libera saldo negativo: o depósito não pode ser desfeito enquanto a retirada valer.
        await AssertRuleAsync(await ReverseRawAsync(deposit.TransactionId), SavingsBoxStatement.InsufficientBalanceMessage);

        var reversal = await ReadAsync<TransactionResponse>(await ReverseRawAsync(withdrawal.TransactionId), HttpStatusCode.Created);
        Assert.Equal(withdrawal.TransactionId, reversal.ReversalOfId);
        Assert.Equal((500m, 4_500m, 5_000m), ((await BoxAsync(box.Id)).Balance, await BalanceAsync(), await AssetsAsync()));
        var original = await GetAsync<TransactionResponse>($"{Transactions}/{withdrawal.TransactionId}");
        Assert.Equal((500m, Today, TransactionStatus.Confirmed), (original.Amount, original.Date, original.Status));

        await AssertStatusAsync(await ReverseRawAsync(withdrawal.TransactionId), HttpStatusCode.UnprocessableEntity);
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/close"), SavingsBoxStatement.CloseWithBalanceMessage);
        Assert.Equal(500m, (await BoxAsync(box.Id)).Balance);
    }

    [Fact]
    public async Task EstornoDeTransferencia_ExigeAsDuasCaixinhasAbertas()
    {
        await FundBankAsync();
        var a = await CreateAsync(new { name = "A" });
        var b = await CreateAsync(new { name = "B" });
        await DepositAsync(a.Id, 100m);
        var transfer = await TransferAsync(a.Id, b.Id);
        await CloseAsync(a.Id);

        await AssertRuleAsync(await ReverseRawAsync(transfer.TransactionId), SavingsBoxStatement.ClosedMessage);
        await ReopenAsync(a.Id);
        await ReverseAsync(transfer.TransactionId);
        Assert.Equal((100m, 0m, 5_000m), ((await BoxAsync(a.Id)).Balance, (await BoxAsync(b.Id)).Balance, await AssetsAsync()));
    }

    [Fact]
    public async Task Reabertura_OperacoesSimultaneas_UmaVence()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Reserva" });
        var deposit = await DepositAsync(box.Id, 100m);
        var withdrawal = await WithdrawAsync(box.Id, new { sourceId = Bank });

        await AssertOneWinsAsync(() => PostAsync($"{Boxes}/{box.Id}/close"), () => PostAsync($"{Boxes}/{box.Id}/close"));
        await AssertOneWinsAsync(() => PostAsync($"{Boxes}/{box.Id}/reopen"), () => PostAsync($"{Boxes}/{box.Id}/reopen"));
        Assert.Single(await ClosuresAsync(box.Id));

        await AssertOneWinsAsync(() => ReverseRawAsync(withdrawal.TransactionId), () => ReverseRawAsync(withdrawal.TransactionId));
        Assert.Equal(100m, (await BoxAsync(box.Id)).Balance);
        await AssertOneWinsAsync(() => ReverseRawAsync(deposit.TransactionId),
            () => PostAsync($"{Boxes}/{box.Id}/withdrawals", new { amount = 100m, sourceId = Bank }));
        Assert.Equal((0m, 5_000m), ((await BoxAsync(box.Id)).Balance, await BalanceAsync()));
    }

    [Fact]
    public async Task Reabrir_ComONomeEmUso_Da409_EContinuaEncerrada()
    {
        var box = await ClosedBoxAsync();
        var other = await CreateAsync(new { name = "reserva" });

        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/reopen"), HttpStatusCode.Conflict);
        Assert.True((await BoxAsync(box.Id)).IsClosed);
        Assert.Null(Assert.Single(await ClosuresAsync(box.Id)).ReopenedAt);

        await AssertStatusAsync(await PatchAsync(other.Id, new { name = "Outra" }), HttpStatusCode.OK);
        Assert.False((await ReopenAsync(box.Id)).IsClosed);
    }

    [Fact]
    public async Task Reabrir_CaixinhaDeOutroUsuario_Da404_ENaoReabre()
    {
        var box = await ClosedBoxAsync();
        using var bob = await LoggedInSessionAsync();

        await AssertStatusAsync(await bob.Client.PostAsJsonAsync($"{Boxes}/{box.Id}/reopen", new { }), HttpStatusCode.NotFound);
        await AssertStatusAsync(await bob.Client.GetAsync($"{Boxes}/{box.Id}/closures"), HttpStatusCode.NotFound);
        Assert.True((await BoxAsync(box.Id)).IsClosed);
    }

    // ---------- Depósito recorrente ----------

    [Fact]
    public async Task DepositoRecorrente_GeraPrevistos_SemRepetir_ESoMoveDinheiroAoConfirmar()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Reserva", linkedSourceId = Bank });
        var recurrence = await ReadAsync<RecurrenceResponse>(
            await RecurringAsync(box.Id, new { amount = 200m, description = "Reservar", frequency = "Monthly", startDate = D(2026, 5, 15) }), HttpStatusCode.Created);
        Assert.Equal((TransactionType.Transfer, Bank, null, box.Id), (recurrence.Type, recurrence.SourceId, recurrence.CategoryId, recurrence.SavingsBoxId));

        var occurrences = await OccurrencesAsync(recurrence.Id); // atrasada de maio e a de hoje; a de 15/07 fica fora da janela
        Assert.Equal([D(2026, 5, 15), Today], occurrences.Select(o => o.ScheduledDate));
        Assert.All(occurrences, o => Assert.Equal((TransactionType.Transfer, TransactionStatus.Pending, box.Id, 200m, null),
            (o.Transaction!.Type, o.Transaction.Status, o.Transaction.DestinationSourceId, o.Transaction.Amount, o.Transaction.CategoryId)));
        Assert.Equal((0m, 5_000m), ((await BoxAsync(box.Id)).Balance, await BalanceAsync()));

        // Gerar de novo, ou duas gerações ao mesmo tempo, não repete nenhuma data.
        Clock.Set(2026, 7, 1);
        var results = await Task.WhenAll(PostAsync($"{Recurrences}/generate"), PostAsync($"{Recurrences}/generate"));
        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict));
        Assert.Equal(0, (await ReadAsync<GenerationResponse>(await PostAsync($"{Recurrences}/generate"), HttpStatusCode.OK)).Generated);
        occurrences = await OccurrencesAsync(recurrence.Id);
        Assert.Equal([D(2026, 5, 15), Today, D(2026, 7, 15)], occurrences.Select(o => o.ScheduledDate));

        await AssertStatusAsync(await PostAsync($"{Recurrences}/{recurrence.Id}/occurrences/{occurrences[0].Id}/confirm"), HttpStatusCode.OK);
        await AssertStatusAsync(await PostAsync($"{Transactions}/{occurrences[1].Transaction!.Id}/confirm"), HttpStatusCode.OK);
        await AssertStatusAsync(await PostAsync($"{Transactions}/{occurrences[1].Transaction!.Id}/confirm"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal((400m, 4_600m), ((await BoxAsync(box.Id)).Balance, await BalanceAsync()));
        await AssertNoIncomeOrExpenseAsync(income: 0m);

        Assert.Equal([recurrence.Id], (await GetAsync<List<RecurrenceResponse>>($"{Boxes}/{box.Id}/recurring-deposits")).Select(r => r.Id));
        Assert.Equal(1, (await MovementsAsync(box.Id)).Items.Count(m => m is { Status: TransactionStatus.Pending, Amount: 200m }));
    }

    [Fact]
    public async Task DepositoRecorrente_EditarPausarReativarEEncerrar()
    {
        var box = await CreateAsync(new { name = "Reserva" });
        var wallet = await CreateSourceAsync(Alice, "Carteira", "Cash");
        var created = await ReadAsync<RecurrenceResponse>(
            await RecurringAsync(box.Id, new { amount = 10m, sourceId = Bank, frequency = "Weekly", startDate = Today }), HttpStatusCode.Created);
        var url = $"{Recurrences}/{created.Id}";
        Assert.Equal(5, (await OccurrencesAsync(created.Id)).Count);

        await AssertStatusAsync(await Alice.Client.PatchAsJsonAsync(url, new { amount = 15m, sourceId = wallet, applyToPending = true }), HttpStatusCode.OK);
        Assert.All(await OccurrencesAsync(created.Id), o => Assert.Equal((15m, wallet, box.Id), (o.Transaction!.Amount, o.Transaction.SourceId, o.Transaction.DestinationSourceId!.Value)));
        await AssertRuleAsync(await Alice.Client.PatchAsJsonAsync(url, new { categoryId = Alimentacao }), Recurrence.DepositHasNoCategoryMessage);

        // Uma ocorrência só: antecipar pelo lançamento não troca a caixinha.
        var second = (await OccurrencesAsync(created.Id))[1];
        await AssertStatusAsync(await Alice.Client.PatchAsJsonAsync($"{url}/occurrences/{second.Id}", new { date = Today, amount = 12m }), HttpStatusCode.OK);
        await AssertStatusAsync(await Alice.Client.PatchAsJsonAsync($"{Transactions}/{second.Transaction!.Id}", new { destinationSourceId = Bank }), HttpStatusCode.UnprocessableEntity);
        await AssertStatusAsync(await Alice.Client.PatchAsJsonAsync($"{Transactions}/{second.Transaction!.Id}", new { categoryId = Alimentacao }), HttpStatusCode.UnprocessableEntity);

        await AssertStatusAsync(await PostAsync($"{url}/pause", new { }), HttpStatusCode.OK);
        Clock.Set(2026, 8, 3);
        Assert.Equal(0, (await ReadAsync<GenerationResponse>(await PostAsync($"{Recurrences}/generate"), HttpStatusCode.OK)).Generated);
        await AssertStatusAsync(await PostAsync($"{url}/resume"), HttpStatusCode.OK);
        var dates = (await OccurrencesAsync(created.Id)).Select(o => o.ScheduledDate).ToList();
        Assert.DoesNotContain(dates, d => d > D(2026, 7, 14) && d < D(2026, 8, 3)); // a pausa ficou de fora
        Assert.Contains(D(2026, 8, 3), dates);

        // Encerrar a caixinha exige a recorrência encerrada e nenhum previsto.
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/close"), SavingsBoxStatement.CloseWithDepositsMessage);
        await AssertStatusAsync(await PostAsync($"{url}/end", new { cancelPending = true }), HttpStatusCode.OK);
        await AssertRuleAsync(await PostAsync($"{Boxes}/{box.Id}/close"), SavingsBoxStatement.CloseWithDepositsMessage); // sobraram atrasados
        foreach (var late in (await OccurrencesAsync(created.Id)).Where(o => o.Transaction!.Status == TransactionStatus.Pending))
        {
            await AssertStatusAsync(await PostAsync($"{Transactions}/{late.Transaction!.Id}/cancel"), HttpStatusCode.OK);
        }

        await AssertStatusAsync(await PostAsync($"{Boxes}/{box.Id}/close"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task DepositoRecorrente_FonteArquivada_PulaEAvisa_EDepoisRecupera()
    {
        var box = await CreateAsync(new { name = "Reserva", linkedSourceId = Bank });
        var wallet = await CreateSourceAsync(Alice, "Carteira", "Cash");
        await AssertStatusAsync(await RecurringAsync(box.Id, new { amount = 1m, sourceId = wallet, frequency = "Monthly", startDate = Today }), HttpStatusCode.UnprocessableEntity);
        await AssertFieldAsync(await RecurringAsync(box.Id, new { frequency = "Monthly", startDate = Today }), "Amount");
        var created = await ReadAsync<RecurrenceResponse>(await RecurringAsync(box.Id, new { amount = 10m, frequency = "Monthly", startDate = Today }), HttpStatusCode.Created);
        var pending = (await OccurrencesAsync(created.Id))[0].Transaction!.Id;

        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{Bank}/archive"), HttpStatusCode.NoContent);
        Clock.Set(2026, 7, 20);
        var blocked = await ReadAsync<GenerationResponse>(await PostAsync($"{Recurrences}/generate"), HttpStatusCode.OK);
        Assert.Equal((0, RecurrenceService.ArchivedSourceReason), (blocked.Generated, Assert.Single(blocked.Blocked).Reason));
        await AssertStatusAsync(await PostAsync($"{Transactions}/{pending}/confirm"), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(0m, (await BoxAsync(box.Id)).Balance);

        await AssertStatusAsync(await PostAsync($"/api/v1/financial-sources/{Bank}/unarchive"), HttpStatusCode.NoContent);
        Assert.Equal(2, (await ReadAsync<GenerationResponse>(await PostAsync($"{Recurrences}/generate"), HttpStatusCode.OK)).Generated);
    }

    // ---------- Apoio ----------

    private Task<Guid> FundBankAsync() => IdOfAsync(EntryRawAsync(new { type = "Adjustment", amount = 5_000m, date = D(2026, 1, 1), sourceId = Bank }));

    private static async Task<Guid> IdOfAsync(Task<HttpResponseMessage> response) =>
        (await ReadAsync<JsonElement>(await response, HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private Task<HttpResponseMessage> EntryRawAsync(object body) => PostAsync(Transactions, body);

    private async Task<SavingsBoxResponse> CreateAsync(object body) => await ReadAsync<SavingsBoxResponse>(await PostAsync(Boxes, body), HttpStatusCode.Created);

    /// <summary>Banco com 5.000 e uma caixinha "Reserva" encerrada, depois de um depósito e uma retirada de 100.</summary>
    private async Task<SavingsBoxResponse> ClosedBoxAsync()
    {
        await FundBankAsync();
        var box = await CreateAsync(new { name = "Reserva" });
        await DepositAsync(box.Id, 100m);
        await WithdrawAsync(box.Id, new { sourceId = Bank });
        return await CloseAsync(box.Id);
    }

    private async Task<SavingsBoxResponse> CloseAsync(Guid id) => await ReadAsync<SavingsBoxResponse>(await PostAsync($"{Boxes}/{id}/close"), HttpStatusCode.OK);

    private async Task<SavingsBoxResponse> ReopenAsync(Guid id) => await ReadAsync<SavingsBoxResponse>(await PostAsync($"{Boxes}/{id}/reopen"), HttpStatusCode.OK);

    private Task<List<SavingsBoxClosureResponse>> ClosuresAsync(Guid id) => GetAsync<List<SavingsBoxClosureResponse>>($"{Boxes}/{id}/closures");

    private Task<SavingsBoxResponse> BoxAsync(Guid id) => GetAsync<SavingsBoxResponse>($"{Boxes}/{id}");

    private Task<HttpResponseMessage> PatchAsync(Guid id, object body) => Alice.Client.PatchAsJsonAsync($"{Boxes}/{id}", body);

    private async Task<SavingsOperationResponse> DepositAsync(Guid id, decimal amount, DateOnly? date = null) =>
        await ReadAsync<SavingsOperationResponse>(await PostAsync($"{Boxes}/{id}/deposits", new { amount, sourceId = Bank, date }), HttpStatusCode.Created);

    private async Task<SavingsOperationResponse> WithdrawAsync(Guid id, object body) =>
        await ReadAsync<SavingsOperationResponse>(await PostAsync($"{Boxes}/{id}/withdrawals", body), HttpStatusCode.Created);

    private async Task<SavingsOperationResponse> TransferAsync(Guid from, Guid to, decimal? amount = null, DateOnly? date = null) =>
        await ReadAsync<SavingsOperationResponse>(await PostAsync($"{Boxes}/{from}/transfers", new { amount, destinationBoxId = to, date }), HttpStatusCode.Created);

    private Task<PagedResponse<SavingsMovementResponse>> MovementsAsync(Guid id, string query = "") =>
        GetAsync<PagedResponse<SavingsMovementResponse>>($"{Boxes}/{id}/movements{query}");

    private Task<HttpResponseMessage> RecurringAsync(Guid id, object body) => PostAsync($"{Boxes}/{id}/recurring-deposits", body);

    private Task<List<OccurrenceResponse>> OccurrencesAsync(Guid id) => GetAsync<List<OccurrenceResponse>>($"{Recurrences}/{id}/occurrences");

    /// <summary>Todos os ativos: fontes mais caixinhas. Movimento interno nunca muda essa soma.</summary>
    private async Task<decimal> AssetsAsync() =>
        (await GetAsync<List<FinancialSourceResponse>>("/api/v1/financial-sources?includeArchived=true")).Sum(s => s.Balance)
        + (await GetAsync<List<SavingsBoxResponse>>($"{Boxes}?includeClosed=true")).Sum(b => b.Balance);

    private async Task AssertNoIncomeOrExpenseAsync(decimal income)
    {
        var june = await GetAsync<MonthlySummaryResponse>("/api/v1/reports/monthly-summary?year=2026&month=6");
        Assert.Equal((income, 0m, 0m, 0m), (june.Realized.Income, june.Realized.Expenses, june.Pending.Income, june.Pending.Expenses));
    }

    /// <summary>O JSON inteiro do resumo mensal, do relatório de despesas e do orçamento.</summary>
    private async Task<string> ReportsAsync() => string.Join('\n',
        (await GetAsync<JsonElement>("/api/v1/reports/monthly-summary?year=2026&month=6")).ToString(),
        (await GetAsync<JsonElement>("/api/v1/reports/expenses?from=2026-05&to=2026-06")).ToString(),
        (await GetAsync<JsonElement>($"{Budgets}/2026-06")).ToString());
}
