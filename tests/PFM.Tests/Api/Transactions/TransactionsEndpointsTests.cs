using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using PFM.API.ErrorHandling;
using PFM.Application.Common;
using PFM.Application.Transactions;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Transactions;

/// <summary>Etapa 3 (movimentações): /api/v1/transactions pela API real, com SQL Server real (Testcontainers).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class TransactionsEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/transactions";

    private static readonly DateOnly Today = BrasiliaTime.Today(TimeProvider.System);
    private static readonly Guid Alimentacao = GlobalId("Alimentação");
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

    // ---------- Criar ----------

    [Fact]
    public async Task CriarDespesa_Responde201ComLocation_ENasceConfirmada()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Route, new
        {
            type = "Expense", amount = 42.90m, date = Today, description = "  Mercado ", sourceId = _bank, categoryId = Alimentacao,
        });
        var created = await ReadAsync(response, HttpStatusCode.Created);

        Assert.Equal($"{Route}/{created.Id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal((TransactionType.Expense, TransactionStatus.Confirmed, 42.90m, Today, "Mercado", _bank, (Guid?)Alimentacao),
            (created.Type, created.Status, created.Amount, created.Date, created.Description, created.SourceId, created.CategoryId));
        Assert.NotNull(created.ConfirmedAt);

        var fetched = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{created.Id}"), HttpStatusCode.OK);
        Assert.Equal(created, fetched);
    }

    [Fact]
    public async Task Json_UsaTextoParaTipoESituacao_EDataSemHora()
    {
        var created = await CreateAsync(_alice, Expense());

        var json = await _alice.Client.GetStringAsync($"{Route}/{created.Id}");

        Assert.Contains("\"type\":\"Expense\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"Confirmed\"", json, StringComparison.Ordinal);
        Assert.Contains($"\"date\":\"{Today:yyyy-MM-dd}\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CriarReceitaEmSubcategoriaDeGlobal_TransferenciaEAjusteNegativo()
    {
        var bonus = await CreateCategoryAsync(_alice, new { name = "Bônus", parentId = Salario });

        var income = await CreateAsync(_alice, new { type = "Income", amount = 1000m, date = Today, sourceId = _bank, categoryId = bonus });
        var transfer = await CreateAsync(_alice, new { type = "Transfer", amount = 200m, date = Today, sourceId = _bank, destinationSourceId = _wallet });
        var adjustment = await CreateAsync(_alice, new { type = "Adjustment", amount = -15.50m, date = Today, sourceId = _wallet, description = "Acerto" });

        Assert.Equal(bonus, income.CategoryId);
        Assert.Equal((_wallet, (Guid?)null), (transfer.DestinationSourceId!.Value, transfer.CategoryId));
        Assert.Equal(-15.50m, adjustment.Amount);
    }

    [Fact]
    public async Task CriarPrevisto_ComDataFutura_EConfirmadoComDataFutura_Da422()
    {
        var pending = await CreateAsync(_alice, Expense(date: Today.AddDays(10), pending: true));
        Assert.Equal(TransactionStatus.Pending, pending.Status);
        Assert.Null(pending.ConfirmedAt);

        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(date: Today.AddDays(1))),
            HttpStatusCode.UnprocessableEntity, "Lançamento com data futura só pode ser criado como previsto.");
    }

    public static TheoryData<string, string, string> InvalidCreates => new()
    {
        // corpo, campo, mensagem
        { """{ "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "Type", "Tipo é obrigatório." },
        { """{ "type": "Expense", "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111", "categoryId": "11111111-1111-1111-1111-111111111111" }""", "Amount", "Valor é obrigatório." },
        { """{ "type": "Expense", "amount": 10.005, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111", "categoryId": "11111111-1111-1111-1111-111111111111" }""", "Amount", "O valor deve ter no máximo 2 casas decimais." },
        { """{ "type": "Expense", "amount": 0, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111", "categoryId": "11111111-1111-1111-1111-111111111111" }""", "Amount", "O valor deve ser maior que zero." },
        { """{ "type": "Adjustment", "amount": 0, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "Amount", "O valor não pode ser zero." },
        { """{ "type": "Expense", "amount": 10, "sourceId": "11111111-1111-1111-1111-111111111111", "categoryId": "11111111-1111-1111-1111-111111111111" }""", "Date", "Data é obrigatória." },
        { """{ "type": "Expense", "amount": 10, "date": "2026-01-01", "categoryId": "11111111-1111-1111-1111-111111111111" }""", "SourceId", "Fonte é obrigatória." },
        { """{ "type": "Expense", "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "CategoryId", "Categoria é obrigatória." },
        { """{ "type": "Transfer", "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "DestinationSourceId", "Fonte de destino é obrigatória na transferência." },
        { """{ "type": "Transfer", "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111", "destinationSourceId": "11111111-1111-1111-1111-111111111111" }""", "DestinationSourceId", "A fonte de origem e a de destino devem ser diferentes." },
        { """{ "type": "Expense", "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111", "categoryId": "11111111-1111-1111-1111-111111111111", "destinationSourceId": "22222222-2222-2222-2222-222222222222" }""", "DestinationSourceId", "Só transferência tem fonte de destino." },
        { """{ "type": "Adjustment", "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111", "categoryId": "11111111-1111-1111-1111-111111111111" }""", "CategoryId", "Transferência e ajuste não têm categoria." },
        { """{ "type": "Loan", "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "type", InvalidModelStateResponse.InvalidValueMessage },
        { """{ "type": 2, "amount": 10, "date": "2026-01-01", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "type", InvalidModelStateResponse.InvalidValueMessage },
        { """{ "type": "Expense", "amount": 10, "date": "01/02/2026", "sourceId": "11111111-1111-1111-1111-111111111111" }""", "date", InvalidModelStateResponse.InvalidValueMessage },
    };

    [Theory]
    [MemberData(nameof(InvalidCreates))]
    public async Task DadosInvalidos_Da400ComOCampoEAMensagem(string body, string field, string message)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await _alice.Client.PostAsync(Route, content);
        using var json = await ProblemAsync(response, HttpStatusCode.BadRequest);

        Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    [Fact]
    public async Task CategoriaDoTipoErrado_FonteArquivada_ECategoriaArquivada_Dao422()
    {
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(categoryId: Salario)),
            HttpStatusCode.UnprocessableEntity, "Despesa exige uma categoria de despesa.");

        var old = await CreateSourceAsync(_alice, "Conta antiga");
        await PostAsync(_alice, $"/api/v1/financial-sources/{old}/archive", HttpStatusCode.NoContent);
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(sourceId: old)),
            HttpStatusCode.UnprocessableEntity, "A fonte financeira \"Conta antiga\" está arquivada e não recebe lançamentos novos.");

        var hobby = await CreateCategoryAsync(_alice, new { name = "Hobby", kind = "Expense" });
        await PostAsync(_alice, $"/api/v1/categories/{hobby}/archive", HttpStatusCode.NoContent);
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(categoryId: hobby)),
            HttpStatusCode.UnprocessableEntity, "A categoria está arquivada (ou a categoria principal dela está) e não recebe lançamentos novos.");
    }

    [Fact]
    public async Task FonteOuCategoriaInexistente_Da404()
    {
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(sourceId: Guid.NewGuid())), HttpStatusCode.NotFound, null);
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(categoryId: Guid.NewGuid())), HttpStatusCode.NotFound, null);
    }

    // ---------- Listar ----------

    [Fact]
    public async Task Listar_ExigePeriodoDeAte366Dias()
    {
        await AssertFieldAsync(await _alice.Client.GetAsync(Route), "From", "Informe o início do período (from).");
        await AssertFieldAsync(await _alice.Client.GetAsync($"{Route}?from=2026-01-01&to=2025-12-31"), "To", "O fim do período não pode ser anterior ao início.");
        await AssertFieldAsync(await _alice.Client.GetAsync($"{Route}?from=2025-01-01&to=2026-01-02"), "To", "O período deve ter no máximo 366 dias."); // 367 dias
        await AssertFieldAsync(await _alice.Client.GetAsync($"{Route}?from=2026-01-01&to=2026-01-31&pageSize=101"), "PageSize", "O tamanho da página deve ser de 1 a 100.");
        await AssertFieldAsync(await _alice.Client.GetAsync($"{Route}?from=2026-01-01&to=2026-01-31&status=3"), "status", InvalidModelStateResponse.InvalidValueMessage);

        // Ano bissexto inteiro (366 dias) é aceito.
        Assert.Equal(HttpStatusCode.OK, (await _alice.Client.GetAsync($"{Route}?from=2028-01-01&to=2028-12-31")).StatusCode);
    }

    [Fact]
    public async Task Listar_FiltraPorPeriodoFonteCategoriaTipoESituacao_EOrdenaDoMaisRecente()
    {
        var market = await CreateCategoryAsync(_alice, new { name = "Mercado", parentId = Alimentacao });
        var old = await CreateAsync(_alice, Expense(date: Today.AddDays(-40)));
        var groceries = await CreateAsync(_alice, Expense(date: Today.AddDays(-2), categoryId: market));
        var lunch = await CreateAsync(_alice, Expense(date: Today.AddDays(-1)));
        var transfer = await CreateAsync(_alice, new { type = "Transfer", amount = 50m, date = Today, sourceId = _bank, destinationSourceId = _wallet });
        var planned = await CreateAsync(_alice, Expense(date: Today.AddDays(5), pending: true));

        var period = $"from={Today.AddDays(-30):yyyy-MM-dd}&to={Today.AddDays(30):yyyy-MM-dd}";

        Assert.Equal([planned.Id, transfer.Id, lunch.Id, groceries.Id], (await ListAsync(_alice, period)).Items.Select(t => t.Id));
        // Por fonte: a carteira só aparece como destino da transferência.
        Assert.Equal([transfer.Id], (await ListAsync(_alice, $"{period}&sourceId={_wallet}")).Items.Select(t => t.Id));
        // Por categoria principal: inclui a subcategoria (Mercado) e a global (Alimentação).
        Assert.Equal([planned.Id, lunch.Id, groceries.Id], (await ListAsync(_alice, $"{period}&categoryId={Alimentacao}")).Items.Select(t => t.Id));
        Assert.Equal([groceries.Id], (await ListAsync(_alice, $"{period}&categoryId={market}")).Items.Select(t => t.Id));
        Assert.Equal([transfer.Id], (await ListAsync(_alice, $"{period}&type=transfer")).Items.Select(t => t.Id));
        Assert.Equal([planned.Id], (await ListAsync(_alice, $"{period}&status=Pending")).Items.Select(t => t.Id));
        Assert.DoesNotContain(old.Id, (await ListAsync(_alice, period)).Items.Select(t => t.Id));
    }

    [Fact]
    public async Task Listar_Pagina_ComTotal()
    {
        var ids = new List<Guid>();
        for (var day = 1; day <= 5; day++)
        {
            ids.Add((await CreateAsync(_alice, Expense(date: Today.AddDays(-day)))).Id);
        }

        var period = $"from={Today.AddDays(-5):yyyy-MM-dd}&to={Today:yyyy-MM-dd}";
        var first = await ListAsync(_alice, $"{period}&page=1&pageSize=2");
        var third = await ListAsync(_alice, $"{period}&page=3&pageSize=2");

        Assert.Equal((5, 1, 2), (first.TotalCount, first.Page, first.PageSize));
        Assert.Equal(ids.Take(2), first.Items.Select(t => t.Id));
        Assert.Equal([ids[4]], third.Items.Select(t => t.Id));
    }

    // ---------- Editar ----------

    [Fact]
    public async Task EditarPrevisto_MudaSoOsCamposEnviados()
    {
        var planned = await CreateAsync(_alice, Expense(amount: 100m, date: Today.AddDays(3), pending: true, description: "Conta de luz"));
        var energia = await CreateCategoryAsync(_alice, new { name = "Energia", kind = "Expense" });

        var edited = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}",
            new { amount = 123.45m, categoryId = energia, sourceId = _wallet }), HttpStatusCode.OK);

        Assert.Equal((123.45m, Today.AddDays(3), "Conta de luz", _wallet, (Guid?)energia, TransactionStatus.Pending),
            (edited.Amount, edited.Date, edited.Description, edited.SourceId, edited.CategoryId, edited.Status));

        var cleared = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { description = "" }), HttpStatusCode.OK);
        Assert.Null(cleared.Description);
    }

    [Fact]
    public async Task EditarConfirmado_SoDescricaoECategoria_ValorDa422()
    {
        var confirmed = await CreateAsync(_alice, Expense(amount: 30m));
        var delivery = await CreateCategoryAsync(_alice, new { name = "Delivery", kind = "Expense" });

        var edited = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{confirmed.Id}",
            new { description = "Pizza", categoryId = delivery }), HttpStatusCode.OK);

        Assert.Equal(("Pizza", (Guid?)delivery, 30m), (edited.Description, edited.CategoryId, edited.Amount));
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{confirmed.Id}", new { amount = 31m }),
            HttpStatusCode.UnprocessableEntity, Transaction.OnlyPendingValuesMessage);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{confirmed.Id}", new { categoryId = Salario }),
            HttpStatusCode.UnprocessableEntity, "Despesa exige uma categoria de despesa.");
    }

    [Fact]
    public async Task RecategorizarTransferenciaOuAjusteConfirmado_Da422_ENaoMuda()
    {
        var transfer = await CreateAsync(_alice, new { type = "Transfer", amount = 50m, date = Today, sourceId = _bank, destinationSourceId = _wallet });
        var adjustment = await CreateAsync(_alice, new { type = "Adjustment", amount = 100m, date = Today, sourceId = _bank });

        foreach (var id in new[] { transfer.Id, adjustment.Id })
        {
            await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{id}", new { categoryId = Alimentacao }),
                HttpStatusCode.UnprocessableEntity, Transaction.NoCategoryMessage);

            var unchanged = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{id}"), HttpStatusCode.OK);
            Assert.Null(unchanged.CategoryId);
        }
    }

    [Fact]
    public async Task EditarCancelado_Da422_ECorpoVazio_Da400()
    {
        var planned = await CreateAsync(_alice, Expense(pending: true));
        await ReadAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/cancel", null), HttpStatusCode.OK);

        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { description = "x" }),
            HttpStatusCode.UnprocessableEntity, Transaction.CanceledIsFinalMessage);
        await AssertFieldAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { }), "body", "Informe ao menos um campo para alterar.");
    }

    // ---------- Confirmar, cancelar e estornar ----------

    [Fact]
    public async Task Confirmar_Previsto_Responde200_ERegrasDa422()
    {
        var planned = await CreateAsync(_alice, Expense(date: Today, pending: true));
        var future = await CreateAsync(_alice, Expense(date: Today.AddDays(2), pending: true));

        var confirmed = await ReadAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/confirm", null), HttpStatusCode.OK);

        Assert.Equal(TransactionStatus.Confirmed, confirmed.Status);
        Assert.NotNull(confirmed.ConfirmedAt);
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/confirm", null),
            HttpStatusCode.UnprocessableEntity, "Só um lançamento previsto pode ser confirmado.");
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{future.Id}/confirm", null),
            HttpStatusCode.UnprocessableEntity, "Lançamento com data futura não pode ser confirmado. Altere a data antes.");
    }

    [Fact]
    public async Task FonteArquivada_NaoConfirma_MasCancelaEEstorna()
    {
        var source = await CreateSourceAsync(_alice, "Vai arquivar");
        var planned = await CreateAsync(_alice, Expense(sourceId: source, pending: true));
        var plannedToCancel = await CreateAsync(_alice, Expense(sourceId: source, pending: true));
        var confirmed = await CreateAsync(_alice, Expense(sourceId: source));
        await PostAsync(_alice, $"/api/v1/financial-sources/{source}/archive", HttpStatusCode.NoContent);

        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/confirm", null),
            HttpStatusCode.UnprocessableEntity, "A fonte financeira \"Vai arquivar\" está arquivada e não recebe lançamentos novos.");
        Assert.Equal(TransactionStatus.Canceled,
            (await ReadAsync(await _alice.Client.PostAsync($"{Route}/{plannedToCancel.Id}/cancel", null), HttpStatusCode.OK)).Status);
        await ReadAsync(await _alice.Client.PostAsync($"{Route}/{confirmed.Id}/reverse", null), HttpStatusCode.Created);
    }

    [Fact]
    public async Task Cancelar_SoPrevisto()
    {
        var planned = await CreateAsync(_alice, Expense(pending: true));
        var confirmed = await CreateAsync(_alice, Expense());

        var canceled = await ReadAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/cancel", null), HttpStatusCode.OK);

        Assert.Equal(TransactionStatus.Canceled, canceled.Status);
        Assert.NotNull(canceled.CanceledAt);
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{confirmed.Id}/cancel", null),
            HttpStatusCode.UnprocessableEntity, "Só um lançamento previsto pode ser cancelado. Lançamento confirmado é estornado.");
    }

    [Fact]
    public async Task Estornar_Responde201ComOEstorno_LigadoAoOriginal()
    {
        var expense = await CreateAsync(_alice, Expense(amount: 80m, date: Today.AddDays(-3), description: "Pizza"));

        using var response = await _alice.Client.PostAsJsonAsync($"{Route}/{expense.Id}/reverse", new { description = "Cobrança indevida" });
        var reversal = await ReadAsync(response, HttpStatusCode.Created);

        Assert.Equal($"{Route}/{reversal.Id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal((expense.Id, TransactionType.Expense, TransactionStatus.Confirmed, 80m, Today, "Cobrança indevida"),
            (reversal.ReversalOfId!.Value, reversal.Type, reversal.Status, reversal.Amount, reversal.Date, reversal.Description));
        Assert.NotNull((await ReadAsync(await _alice.Client.GetAsync($"{Route}/{expense.Id}"), HttpStatusCode.OK)).ReversedAt);

        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{expense.Id}/reverse", null),
            HttpStatusCode.UnprocessableEntity, "O lançamento já foi estornado.");
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{reversal.Id}/reverse", null),
            HttpStatusCode.UnprocessableEntity, "Um estorno não pode ser estornado.");
    }

    [Fact]
    public async Task Estornar_RegrasDeData_EPrevistoDa422()
    {
        var expense = await CreateAsync(_alice, Expense(date: Today.AddDays(-1)));
        var planned = await CreateAsync(_alice, Expense(pending: true));

        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync($"{Route}/{expense.Id}/reverse", new { date = Today.AddDays(1) }),
            HttpStatusCode.UnprocessableEntity, "A data do estorno não pode ser futura.");
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync($"{Route}/{expense.Id}/reverse", new { date = Today.AddDays(-2) }),
            HttpStatusCode.UnprocessableEntity, "A data do estorno não pode ser anterior à do lançamento.");
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/reverse", null),
            HttpStatusCode.UnprocessableEntity, "Só um lançamento confirmado pode ser estornado. Lançamento previsto é cancelado.");
    }

    [Fact]
    public async Task EstornosSimultaneos_SoUmCriaOEstorno()
    {
        var expense = await CreateAsync(_alice, Expense());

        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => _alice.Client.PostAsync($"{Route}/{expense.Id}/reverse", null)));

        // O primeiro cria; os outros esbarram na versão do original (409) ou já o veem estornado (422).
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity }));
        var period = $"from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}";
        Assert.Single((await ListAsync(_alice, period)).Items, t => t.ReversalOfId == expense.Id);
    }

    // ---------- Limites do valor (revisão da PR #3) ----------

    public static TheoryData<string, string> OutOfRangeAmounts => new()
    {
        // tipo e valor (texto JSON), todos recusados com 400 e a mensagem certa
        { "Expense", "-79228162514264337593543950335" },          // decimal.MinValue: regra do sinal
        { "Adjustment", "-79228162514264337593543950335" },       // decimal.MinValue: limite
        { "Expense", "1000000000000.00" },                        // acima do limite positivo
        { "Adjustment", "-1000000000000.00" },                    // abaixo do limite negativo
        { "Adjustment", "-10.005" },                              // mais de 2 casas
    };

    [Theory]
    [MemberData(nameof(OutOfRangeAmounts))]
    public async Task ValoresExtremos_Dao400ComAMensagemCerta_SemErro500(string type, string amount)
    {
        var category = type == "Expense" ? $", \"categoryId\": \"{Alimentacao}\"" : "";
        using var content = new StringContent(
            $$"""{ "type": "{{type}}", "amount": {{amount}}, "date": "{{Today:yyyy-MM-dd}}", "sourceId": "{{_bank}}"{{category}} }""",
            System.Text.Encoding.UTF8, "application/json");

        using var response = await _alice.Client.PostAsync(Route, content);
        using var json = await ProblemAsync(response, HttpStatusCode.BadRequest);

        var expected = (type, amount) switch
        {
            ("Expense", "-79228162514264337593543950335") => "O valor deve ser maior que zero.",
            (_, "-10.005") => "O valor deve ter no máximo 2 casas decimais.",
            _ => Transaction.AmountOutOfRangeMessage,
        };
        Assert.Equal(expected, json.RootElement.GetProperty("errors").GetProperty("Amount")[0].GetString());
    }

    [Fact]
    public async Task ValoresNosLimites_SaoAceitos()
    {
        var max = await CreateAsync(_alice, Expense(amount: Transaction.MaxAmount));
        var minAdjustment = await CreateAsync(_alice, new { type = "Adjustment", amount = -Transaction.MaxAmount, date = Today, sourceId = _wallet });

        Assert.Equal(Transaction.MaxAmount, max.Amount);
        Assert.Equal(-Transaction.MaxAmount, minAdjustment.Amount);
    }

    [Fact]
    public async Task EditarPrevistoComDecimalMinValue_Da400_ENadaMuda()
    {
        var planned = await CreateAsync(_alice, new { type = "Adjustment", amount = -5m, date = Today, sourceId = _bank, pending = true });
        using var content = new StringContent("""{ "amount": -79228162514264337593543950335 }""", System.Text.Encoding.UTF8, "application/json");

        await AssertFieldAsync(await _alice.Client.PatchAsync($"{Route}/{planned.Id}", content), "Amount", Transaction.AmountOutOfRangeMessage);
        Assert.Equal(-5m, (await ReadAsync(await _alice.Client.GetAsync($"{Route}/{planned.Id}"), HttpStatusCode.OK)).Amount);
    }

    // ---------- Previsto com fonte ou categoria arquivada (revisão da PR #3) ----------

    [Fact]
    public async Task PrevistoComFonteArquivada_EditaADescricao_MasNaoValorNemConfirma()
    {
        var source = await CreateSourceAsync(_alice, "Conta encerrada");
        var planned = await CreateAsync(_alice, Expense(sourceId: source, pending: true, description: "Luz"));
        await PostAsync(_alice, $"/api/v1/financial-sources/{source}/archive", HttpStatusCode.NoContent);
        const string archived = "A fonte financeira \"Conta encerrada\" está arquivada e não recebe lançamentos novos.";

        var edited = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { description = "Conta de luz" }), HttpStatusCode.OK);
        Assert.Equal(("Conta de luz", TransactionStatus.Pending, source, 10m), (edited.Description, edited.Status, edited.SourceId, edited.Amount));
        var cleared = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { description = "" }), HttpStatusCode.OK);
        Assert.Null(cleared.Description);

        // Alteração financeira (mesmo mantendo a fonte) e confirmação continuam bloqueadas.
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { amount = 11m, description = "x" }), HttpStatusCode.UnprocessableEntity, archived);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { date = Today.AddDays(-1) }), HttpStatusCode.UnprocessableEntity, archived);
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{planned.Id}/confirm", null), HttpStatusCode.UnprocessableEntity, archived);
        var after = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{planned.Id}"), HttpStatusCode.OK);
        Assert.Equal((10m, (string?)null, TransactionStatus.Pending), (after.Amount, after.Description, after.Status));
    }

    [Fact]
    public async Task PrevistoComCategoriaArquivada_EditaADescricao_MasNaoACategoria()
    {
        var old = await CreateCategoryAsync(_alice, new { name = "Assinaturas", kind = "Expense" });
        var planned = await CreateAsync(_alice, Expense(categoryId: old, pending: true));
        await PostAsync(_alice, $"/api/v1/categories/{old}/archive", HttpStatusCode.NoContent);
        const string archived = "A categoria está arquivada (ou a categoria principal dela está) e não recebe lançamentos novos.";

        var edited = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { description = "Streaming" }), HttpStatusCode.OK);
        Assert.Equal(("Streaming", (Guid?)old), (edited.Description, edited.CategoryId));

        // Mudar valor mantendo a categoria arquivada, ou trocar por outra arquivada: recusado.
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { amount = 20m }), HttpStatusCode.UnprocessableEntity, archived);
        var other = await CreateCategoryAsync(_alice, new { name = "Antiga", kind = "Expense" });
        await PostAsync(_alice, $"/api/v1/categories/{other}/archive", HttpStatusCode.NoContent);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { categoryId = other }), HttpStatusCode.UnprocessableEntity, archived);

        // Trocar para uma categoria ativa resolve e libera as demais alterações.
        var fixedUp = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { categoryId = Alimentacao, amount = 20m }), HttpStatusCode.OK);
        Assert.Equal(((Guid?)Alimentacao, 20m, "Streaming"), (fixedUp.CategoryId, fixedUp.Amount, fixedUp.Description));
    }

    [Fact]
    public async Task EditarPrevisto_TrocarOrigemOuDestinoPorFonteArquivada_Da422()
    {
        var closed = await CreateSourceAsync(_alice, "Fechada");
        await PostAsync(_alice, $"/api/v1/financial-sources/{closed}/archive", HttpStatusCode.NoContent);
        var expense = await CreateAsync(_alice, Expense(pending: true));
        var transfer = await CreateAsync(_alice, new { type = "Transfer", amount = 30m, date = Today, sourceId = _bank, destinationSourceId = _wallet, pending = true });
        const string archived = "A fonte financeira \"Fechada\" está arquivada e não recebe lançamentos novos.";

        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{expense.Id}", new { sourceId = closed }), HttpStatusCode.UnprocessableEntity, archived);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{transfer.Id}", new { sourceId = closed }), HttpStatusCode.UnprocessableEntity, archived);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{transfer.Id}", new { destinationSourceId = closed }), HttpStatusCode.UnprocessableEntity, archived);

        var after = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{transfer.Id}"), HttpStatusCode.OK);
        Assert.Equal((_bank, (Guid?)_wallet), (after.SourceId, after.DestinationSourceId));
    }

    [Fact]
    public async Task ConfirmadoComFonteECategoriaArquivadas_EditaADescricao_ECanceladoContinuaFechado()
    {
        var source = await CreateSourceAsync(_alice, "Antiga");
        var category = await CreateCategoryAsync(_alice, new { name = "Velha", kind = "Expense" });
        var confirmed = await CreateAsync(_alice, Expense(sourceId: source, categoryId: category));
        var canceled = await CreateAsync(_alice, Expense(sourceId: source, categoryId: category, pending: true));
        await ReadAsync(await _alice.Client.PostAsync($"{Route}/{canceled.Id}/cancel", null), HttpStatusCode.OK);
        await PostAsync(_alice, $"/api/v1/financial-sources/{source}/archive", HttpStatusCode.NoContent);
        await PostAsync(_alice, $"/api/v1/categories/{category}/archive", HttpStatusCode.NoContent);

        var edited = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{confirmed.Id}", new { description = "Corrigido" }), HttpStatusCode.OK);
        Assert.Equal("Corrigido", edited.Description);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{confirmed.Id}", new { amount = 1m }),
            HttpStatusCode.UnprocessableEntity, Transaction.OnlyPendingValuesMessage);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{canceled.Id}", new { description = "x" }),
            HttpStatusCode.UnprocessableEntity, Transaction.CanceledIsFinalMessage);
    }

    [Fact]
    public async Task CriarComFonteOuCategoriaArquivada_ContinuaBloqueado()
    {
        var source = await CreateSourceAsync(_alice, "Arquivo");
        var category = await CreateCategoryAsync(_alice, new { name = "Arquivo", kind = "Expense" });
        await PostAsync(_alice, $"/api/v1/financial-sources/{source}/archive", HttpStatusCode.NoContent);
        await PostAsync(_alice, $"/api/v1/categories/{category}/archive", HttpStatusCode.NoContent);

        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(sourceId: source, pending: true)),
            HttpStatusCode.UnprocessableEntity, "A fonte financeira \"Arquivo\" está arquivada e não recebe lançamentos novos.");
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(categoryId: category, pending: true)),
            HttpStatusCode.UnprocessableEntity, "A categoria está arquivada (ou a categoria principal dela está) e não recebe lançamentos novos.");
    }

    // ---------- Isolamento entre usuários ----------

    [Fact]
    public async Task LancamentoDeOutroUsuario_Da404_EmTodasAsRotas_ENadaMuda()
    {
        var alicePlanned = await CreateAsync(_alice, Expense(pending: true, description: "Da Alice"));
        var aliceConfirmed = await CreateAsync(_alice, Expense(description: "Da Alice"));
        using var bob = await LoggedInSessionAsync();
        var bobSource = await CreateSourceAsync(bob, "Conta do Bob");

        foreach (var id in new[] { alicePlanned.Id, aliceConfirmed.Id })
        {
            foreach (var (route, response) in new (string, HttpResponseMessage)[]
            {
                ("GET", await bob.Client.GetAsync($"{Route}/{id}")),
                ("PATCH descrição", await bob.Client.PatchAsJsonAsync($"{Route}/{id}", new { description = "Roubado" })),
                ("PATCH valor", await bob.Client.PatchAsJsonAsync($"{Route}/{id}", new { amount = 1m })),
                ("PATCH fonte do Bob", await bob.Client.PatchAsJsonAsync($"{Route}/{id}", new { sourceId = bobSource })),
                ("confirm", await bob.Client.PostAsync($"{Route}/{id}/confirm", null)),
                ("cancel", await bob.Client.PostAsync($"{Route}/{id}/cancel", null)),
                ("reverse", await bob.Client.PostAsync($"{Route}/{id}/reverse", null)),
                ("reverse com corpo", await bob.Client.PostAsJsonAsync($"{Route}/{id}/reverse", new { description = "x" })),
            })
            {
                using (response)
                {
                    Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{route} em {id}: {response.StatusCode}");
                }
            }
        }

        // Nada mudou para a Alice.
        var planned = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{alicePlanned.Id}"), HttpStatusCode.OK);
        var confirmed = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{aliceConfirmed.Id}"), HttpStatusCode.OK);
        Assert.Equal(alicePlanned, planned);
        Assert.Equal(aliceConfirmed, confirmed);

        // A listagem do Bob não mostra nada da Alice, nem filtrando pela fonte dela.
        var period = $"from={Today.AddDays(-1):yyyy-MM-dd}&to={Today.AddDays(1):yyyy-MM-dd}";
        Assert.Empty((await ListAsync(bob, period)).Items);
        Assert.Empty((await ListAsync(bob, $"{period}&sourceId={_bank}")).Items);
    }

    [Fact]
    public async Task FonteOuCategoriaDeOutroUsuario_Da404_AoCriarEAoEditar()
    {
        using var bob = await LoggedInSessionAsync();
        var bobSource = await CreateSourceAsync(bob, "Do Bob");
        var bobCategory = await CreateCategoryAsync(bob, new { name = "Do Bob", kind = "Expense" });
        var planned = await CreateAsync(_alice, Expense(pending: true));
        var confirmed = await CreateAsync(_alice, Expense());

        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(sourceId: bobSource)), HttpStatusCode.NotFound, null);
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Expense(categoryId: bobCategory)), HttpStatusCode.NotFound, null);
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route,
            new { type = "Transfer", amount = 10m, date = Today, sourceId = _bank, destinationSourceId = bobSource }), HttpStatusCode.NotFound, null);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{planned.Id}", new { sourceId = bobSource }), HttpStatusCode.NotFound, null);
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{confirmed.Id}", new { categoryId = bobCategory }), HttpStatusCode.NotFound, null);
    }

    [Fact]
    public async Task NaoHaDelete_SemLoginDa401_ESemCsrfDa400()
    {
        var created = await CreateAsync(_alice, Expense());
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _alice.Client.DeleteAsync($"{Route}/{created.Id}")).StatusCode);

        using var anonymous = _factory.CreateSession();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Client.GetAsync($"{Route}/{created.Id}")).StatusCode);

        using var noCsrf = new HttpRequestMessage(HttpMethod.Post, $"{Route}/{created.Id}/reverse");
        _alice.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.BadRequest, (await _alice.Client.SendAsync(noCsrf)).StatusCode);
    }

    // ---------- Apoio ----------

    private object Expense(decimal amount = 10m, DateOnly? date = null, bool pending = false, string? description = null,
        Guid? sourceId = null, Guid? categoryId = null) => new
    {
        type = "Expense", amount, date = date ?? Today, description, sourceId = sourceId ?? _bank,
        categoryId = categoryId ?? Alimentacao, pending,
    };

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
        using var response = await session.Client.PostAsJsonAsync("/api/v1/categories", body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<TransactionResponse> CreateAsync(ApiSession session, object body) =>
        await ReadAsync(await session.Client.PostAsJsonAsync(Route, body), HttpStatusCode.Created);

    private static async Task PostAsync(ApiSession session, string url, HttpStatusCode expected)
    {
        using var response = await session.Client.PostAsync(url, null);
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<PagedResponse<TransactionResponse>> ListAsync(ApiSession session, string query)
    {
        using var response = await session.Client.GetAsync($"{Route}?{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<PagedResponse<TransactionResponse>>(JsonOptions))!;
    }

    private static async Task<TransactionResponse> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<TransactionResponse>(JsonOptions))!;
        }
    }

    private static async Task<JsonDocument> ProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(body);
    }

    private static async Task AssertDetailAsync(HttpResponseMessage response, HttpStatusCode expected, string? expectedDetail)
    {
        using (response)
        {
            using var json = await ProblemAsync(response, expected);
            Assert.Equal(expectedDetail, json.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
        }
    }

    private static async Task AssertFieldAsync(HttpResponseMessage response, string field, string message)
    {
        using (response)
        {
            using var json = await ProblemAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}
