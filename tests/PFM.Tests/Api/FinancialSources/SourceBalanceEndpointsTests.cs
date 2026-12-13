using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.API.ErrorHandling;
using PFM.Application.Common;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.FinancialSources;

/// <summary>Etapa 4 (movimentações): saldo na fonte e saldo numa data, pela API real com SQL Server real.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SourceBalanceEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Sources = "/api/v1/financial-sources";
    private const string Transactions = "/api/v1/transactions";

    private static readonly DateOnly Today = BrasiliaTime.Today(TimeProvider.System);
    private static readonly Guid Alimentacao = GlobalCategorySeed.Categories.Single(c => c.Name == "Alimentação").Id;
    private static readonly Guid Salario = GlobalCategorySeed.Categories.Single(c => c.Name == "Salário").Id;

    private AuthApiFactory _factory = null!;
    private ApiSession _alice = null!;

    public async Task InitializeAsync()
    {
        _factory = new AuthApiFactory(database.ConnectionString);
        _alice = await LoggedInSessionAsync();
    }

    public Task DisposeAsync()
    {
        _alice.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task FonteNova_TemSaldoZero_EmTodasAsRespostas()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Sources, new { name = "Banco", type = "BankAccount" });
        var created = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();

        Assert.Equal(0m, created.GetProperty("balance").GetDecimal());
        Assert.Equal(0m, await BalanceAsync(_alice, id));
        Assert.Equal(0m, await BalanceAtAsync(_alice, id, null));
    }

    [Fact]
    public async Task Saldo_SomaSoConfirmados_ComTransferenciaEstornoEAjusteNegativo()
    {
        var bank = await CreateSourceAsync(_alice, "Banco");
        var wallet = await CreateSourceAsync(_alice, "Carteira");

        await CreateAsync(new { type = "Adjustment", amount = 1000m, date = Today.AddDays(-10), sourceId = bank, description = "Saldo inicial" });
        await CreateAsync(new { type = "Income", amount = 3000m, date = Today.AddDays(-5), sourceId = bank, categoryId = Salario });
        var pizza = await CreateAsync(new { type = "Expense", amount = 80m, date = Today.AddDays(-3), sourceId = bank, categoryId = Alimentacao });
        await CreateAsync(new { type = "Transfer", amount = 200m, date = Today.AddDays(-2), sourceId = bank, destinationSourceId = wallet });
        await CreateAsync(new { type = "Expense", amount = 50m, date = Today, sourceId = wallet, categoryId = Alimentacao });
        await CreateAsync(new { type = "Adjustment", amount = -10m, date = Today, sourceId = wallet });
        // Não entram: previsto e cancelado.
        await CreateAsync(new { type = "Expense", amount = 999m, date = Today.AddDays(5), sourceId = bank, categoryId = Alimentacao, pending = true });
        var canceled = await CreateAsync(new { type = "Income", amount = 777m, date = Today, sourceId = bank, categoryId = Salario, pending = true });
        await PostAsync($"{Transactions}/{canceled}/cancel", HttpStatusCode.OK);
        // Estorno da pizza (hoje): devolve os 80 ao banco.
        await PostAsync($"{Transactions}/{pizza}/reverse", HttpStatusCode.Created);

        Assert.Equal(1000m + 3000m - 80m - 200m + 80m, await BalanceAsync(_alice, bank));
        Assert.Equal(200m - 50m - 10m, await BalanceAsync(_alice, wallet));

        // Saldo numa data: fim do dia, só o que foi confirmado até ela.
        Assert.Equal(0m, await BalanceAtAsync(_alice, bank, Today.AddDays(-11)));
        Assert.Equal(1000m, await BalanceAtAsync(_alice, bank, Today.AddDays(-10)));
        Assert.Equal(4000m, await BalanceAtAsync(_alice, bank, Today.AddDays(-4)));
        Assert.Equal(3920m, await BalanceAtAsync(_alice, bank, Today.AddDays(-3)));
        Assert.Equal(3720m, await BalanceAtAsync(_alice, bank, Today.AddDays(-1)));
        Assert.Equal(3800m, await BalanceAtAsync(_alice, bank, Today));
        Assert.Equal(3800m, await BalanceAtAsync(_alice, bank, null));
        // Data futura: o previsto não entra, então é o saldo de hoje.
        Assert.Equal(3800m, await BalanceAtAsync(_alice, bank, Today.AddDays(30)));
        Assert.Equal(200m, await BalanceAtAsync(_alice, wallet, Today.AddDays(-1)));
    }

    [Fact]
    public async Task SaldoPodeSerNegativo_EFonteArquivadaMantemOSaldo()
    {
        var card = await CreateSourceAsync(_alice, "Conta");
        await CreateAsync(new { type = "Expense", amount = 120.55m, date = Today, sourceId = card, categoryId = Alimentacao });
        await PostAsync($"{Sources}/{card}/archive", HttpStatusCode.NoContent);

        Assert.Equal(-120.55m, await BalanceAsync(_alice, card, includeArchived: true));
        Assert.Equal(-120.55m, await BalanceAtAsync(_alice, card, null));
    }

    [Fact]
    public async Task SaldoDeFonteDeOutroUsuario_Da404_ENaoVazaNaListaDoOutro()
    {
        var aliceBank = await CreateSourceAsync(_alice, "Banco da Alice");
        await CreateAsync(new { type = "Adjustment", amount = 5000m, date = Today, sourceId = aliceBank });
        using var bob = await LoggedInSessionAsync();
        var bobBank = await CreateSourceAsync(bob, "Banco do Bob");

        using var response = await bob.Client.GetAsync($"{Sources}/{aliceBank}/balance");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0m, await BalanceAsync(bob, bobBank));
        Assert.Equal(5000m, await BalanceAsync(_alice, aliceBank));
    }

    [Fact]
    public async Task DataInvalida_Da400()
    {
        var bank = await CreateSourceAsync(_alice, "Banco");

        using var response = await _alice.Client.GetAsync($"{Sources}/{bank}/balance?date=31/12/2026");
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(InvalidModelStateResponse.InvalidValueMessage, json.GetProperty("errors").GetProperty("date")[0].GetString());
    }

    // ---------- Apoio ----------

    private async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private static async Task<Guid> CreateSourceAsync(ApiSession session, string name)
    {
        using var response = await session.Client.PostAsJsonAsync(Sources, new { name, type = "BankAccount" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task<Guid> CreateAsync(object body)
    {
        using var response = await _alice.Client.PostAsJsonAsync(Transactions, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task PostAsync(string url, HttpStatusCode expected)
    {
        using var response = await _alice.Client.PostAsync(url, null);
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>Saldo como aparece na listagem e no detalhe da fonte (os dois têm de concordar).</summary>
    private static async Task<decimal> BalanceAsync(ApiSession session, Guid id, bool includeArchived = false)
    {
        var listed = await session.Client.GetFromJsonAsync<JsonElement>($"{Sources}?includeArchived={includeArchived}");
        var fromList = listed.EnumerateArray().Single(s => s.GetProperty("id").GetGuid() == id).GetProperty("balance").GetDecimal();
        var fromGet = (await session.Client.GetFromJsonAsync<JsonElement>($"{Sources}/{id}")).GetProperty("balance").GetDecimal();
        Assert.Equal(fromList, fromGet);
        return fromList;
    }

    private static async Task<decimal> BalanceAtAsync(ApiSession session, Guid id, DateOnly? date)
    {
        var url = date is null ? $"{Sources}/{id}/balance" : $"{Sources}/{id}/balance?date={date:yyyy-MM-dd}";
        var json = await session.Client.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(id, json.GetProperty("sourceId").GetGuid());
        Assert.Equal(date ?? Today, DateOnly.Parse(json.GetProperty("date").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        return json.GetProperty("balance").GetDecimal();
    }
}
