using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.API.ErrorHandling;
using PFM.Application.FinancialSources;
using PFM.Domain.Accounts;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.FinancialSources;

/// <summary>Etapa 2: /api/v1/financial-sources pela API real, com banco real (Testcontainers).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class FinancialSourcesEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/financial-sources";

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

    // ---------- Criar e ler ----------

    [Fact]
    public async Task Criar_Responde201ComLocation_EOGetDevolveAMesmaFonte()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Route, new { name = "  Nubank  ", type = "BankAccount" });
        var created = await ReadAsync(response, HttpStatusCode.Created);

        Assert.Equal("Nubank", created.Name); // sem espaços nas pontas
        Assert.Equal(FinancialSourceType.BankAccount, created.Type);
        Assert.False(created.IsArchived);
        Assert.Equal($"{Route}/{created.Id}", response.Headers.Location?.AbsolutePath);

        var fetched = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{created.Id}"), HttpStatusCode.OK);
        Assert.Equal(created, fetched);
    }

    [Fact]
    public async Task Json_TipoVaiComoTexto()
    {
        var created = await CreateAsync(_alice, "Carteira", "Cash");

        var json = await _alice.Client.GetStringAsync($"{Route}/{created.Id}");

        Assert.Contains("\"type\":\"Cash\"", json);
    }

    [Fact]
    public async Task Listar_OrdenaPorNome_EEscondeArquivadasSemIncludeArchived()
    {
        var zeta = await CreateAsync(_alice, "Zeta", "Other");
        var alfa = await CreateAsync(_alice, "Alfa", "Cash");
        var vr = await CreateAsync(_alice, "VR", "MealVoucher");
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.Client.PostAsync($"{Route}/{vr.Id}/archive", null)).StatusCode);

        var active = await ListAsync(_alice);
        var all = await ListAsync(_alice, includeArchived: true);

        Assert.Equal(["Alfa", "Zeta"], active.Select(s => s.Name));
        Assert.Equal(["Alfa", "VR", "Zeta"], all.Select(s => s.Name));
        Assert.True(all.Single(s => s.Id == vr.Id).IsArchived);
        Assert.Contains(all, s => s.Id == zeta.Id || s.Id == alfa.Id);
    }

    // ---------- Renomear ----------

    [Fact]
    public async Task Renomear_PATCH_Responde200ComAFonteAtualizada_ETipoNaoMuda()
    {
        var created = await CreateAsync(_alice, "Itaú", "BankAccount");

        // "type" no corpo é ignorado: o tipo é imutável.
        using var response = await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { name = "Itaú Personnalité", type = "Cash" });
        var renamed = await ReadAsync(response, HttpStatusCode.OK);

        Assert.Equal("Itaú Personnalité", renamed.Name);
        Assert.Equal(FinancialSourceType.BankAccount, renamed.Type);
        Assert.Equal(renamed, await ReadAsync(await _alice.Client.GetAsync($"{Route}/{created.Id}"), HttpStatusCode.OK));
    }

    [Fact]
    public async Task Renomear_SoTrocandoMaiusculas_DaProprioNome_EhPermitido()
    {
        var created = await CreateAsync(_alice, "nubank", "BankAccount");

        var renamed = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { name = "Nubank" }), HttpStatusCode.OK);

        Assert.Equal("Nubank", renamed.Name);
    }

    // ---------- Nome único ----------

    [Fact]
    public async Task NomeRepetido_SemDiferenciarMaiusculas_Da409()
    {
        await CreateAsync(_alice, "Inter", "BankAccount");
        var other = await CreateAsync(_alice, "C6", "BankAccount");

        using var create = await _alice.Client.PostAsJsonAsync(Route, new { name = "INTER", type = "Cash" });
        using var rename = await _alice.Client.PatchAsJsonAsync($"{Route}/{other.Id}", new { name = "inter" });

        await AssertProblemAsync(create, HttpStatusCode.Conflict, FinancialSourceService.DuplicateNameMessage);
        await AssertProblemAsync(rename, HttpStatusCode.Conflict, FinancialSourceService.DuplicateNameMessage);
    }

    [Fact]
    public async Task NomeDeFonteArquivada_PodeSerReusado_PorUmaFonteNova()
    {
        var archived = await CreateAsync(_alice, "Poupança", "BankAccount");
        await _alice.Client.PostAsync($"{Route}/{archived.Id}/archive", null);

        var reused = await CreateAsync(_alice, "poupança", "BankAccount");

        Assert.NotEqual(archived.Id, reused.Id);
        var all = await ListAsync(_alice, includeArchived: true);
        Assert.Equal(2, all.Count(s => s.Name.Equals("poupança", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task ReativarComONomeEmUsoPorOutraAtiva_Da409_EContinuaArquivada_AteRenomear()
    {
        var old = await CreateAsync(_alice, "Conta salário", "BankAccount");
        await _alice.Client.PostAsync($"{Route}/{old.Id}/archive", null);
        await CreateAsync(_alice, "CONTA SALÁRIO", "BankAccount");

        await AssertProblemAsync(await _alice.Client.PostAsync($"{Route}/{old.Id}/unarchive", null),
            HttpStatusCode.Conflict, FinancialSourceService.UnarchiveNameTakenMessage);
        Assert.True((await ReadAsync(await _alice.Client.GetAsync($"{Route}/{old.Id}"), HttpStatusCode.OK)).IsArchived);

        // Renomear a arquivada para um nome em uso por uma ativa é permitido; depois de um nome livre, reativa.
        await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{old.Id}", new { name = "conta salário" }), HttpStatusCode.OK);
        await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{old.Id}", new { name = "Conta salário antiga" }), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.Client.PostAsync($"{Route}/{old.Id}/unarchive", null)).StatusCode);
    }

    [Fact]
    public async Task ReativacoesSimultaneasComOMesmoNome_UmaPassa_AOutraDa409()
    {
        // Duas arquivadas com o mesmo nome: as duas podem passar pela checagem prévia; o índice filtrado segura a segunda.
        var name = $"Reativa {Guid.NewGuid():N}"[..30];
        var first = await CreateAsync(_alice, name, "Cash");
        await _alice.Client.PostAsync($"{Route}/{first.Id}/archive", null);
        var second = await CreateAsync(_alice, name, "Cash");
        await _alice.Client.PostAsync($"{Route}/{second.Id}/archive", null);

        var responses = await Task.WhenAll(new[] { first.Id, second.Id }.Select(id =>
            _alice.Client.PostAsync($"{Route}/{id}/unarchive", null)));

        Assert.Equal([HttpStatusCode.NoContent, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Single(await ListAsync(_alice), s => s.Name == name);
    }

    [Fact]
    public async Task RenomearAtivaComONomeDeUmaArquivada_EhPermitido_MasComODeOutraAtivaDa409()
    {
        var archived = await CreateAsync(_alice, "Cartão antigo", "Other");
        await _alice.Client.PostAsync($"{Route}/{archived.Id}/archive", null);
        var active = await CreateAsync(_alice, "Cartão novo", "Other");
        await CreateAsync(_alice, "Outro", "Other");

        var renamed = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{active.Id}", new { name = "cartão antigo" }), HttpStatusCode.OK);

        Assert.Equal("cartão antigo", renamed.Name);
        await AssertProblemAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{active.Id}", new { name = "OUTRO" }),
            HttpStatusCode.Conflict, FinancialSourceService.DuplicateNameMessage);
    }


    [Fact]
    public async Task CriacoesSimultaneasComOMesmoNome_UmaPassa_AOutraDa409()
    {
        // As duas podem passar pela checagem prévia: aí o índice único do banco segura a segunda (também 409).
        var name = $"Simultânea {Guid.NewGuid():N}"[..30];
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ =>
            _alice.Client.PostAsJsonAsync(Route, new { name, type = "Cash" })));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Single(await ListAsync(_alice), s => s.Name == name);
    }

    // ---------- Arquivar ----------

    [Fact]
    public async Task ArquivarEReativar_Respondem204_EORepetidoDa422()
    {
        var created = await CreateAsync(_alice, "Vale-transporte", "TransportVoucher");

        Assert.Equal(HttpStatusCode.NoContent, (await _alice.Client.PostAsync($"{Route}/{created.Id}/archive", null)).StatusCode);
        await AssertProblemAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/archive", null),
            HttpStatusCode.UnprocessableEntity, "A fonte financeira já está arquivada.");

        Assert.Equal(HttpStatusCode.NoContent, (await _alice.Client.PostAsync($"{Route}/{created.Id}/unarchive", null)).StatusCode);
        await AssertProblemAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/unarchive", null),
            HttpStatusCode.UnprocessableEntity, "A fonte financeira não está arquivada.");

        Assert.False((await ReadAsync(await _alice.Client.GetAsync($"{Route}/{created.Id}"), HttpStatusCode.OK)).IsArchived);
    }

    [Fact]
    public async Task FonteArquivada_PreservaOHistorico_ContinuaConsultavel_EPodeSerRenomeada()
    {
        var created = await CreateAsync(_alice, "Carteira antiga", "Cash");
        Assert.Equal(HttpStatusCode.NoContent, (await _alice.Client.PostAsync($"{Route}/{created.Id}/archive", null)).StatusCode);

        var archived = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{created.Id}"), HttpStatusCode.OK);
        var listed = (await ListAsync(_alice, includeArchived: true)).Single(s => s.Id == created.Id);

        // Nada apagado nem alterado além da data de arquivamento.
        Assert.True(archived.IsArchived);
        Assert.NotNull(archived.ArchivedAt);
        Assert.Equal(created with { IsArchived = true, ArchivedAt = archived.ArchivedAt }, archived);
        Assert.Equal(archived, listed);

        // Renomear a arquivada é permitido (decisão de 09/12) e ela continua arquivada.
        var renamed = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { name = "Carteira 2025" }),
            HttpStatusCode.OK);
        Assert.Equal("Carteira 2025", renamed.Name);
        Assert.True(renamed.IsArchived);
    }

    // ---------- Isolamento entre usuários ----------

    [Fact]
    public async Task FonteDeOutroUsuario_NaoAparece_ETodaOperacaoDa404()
    {
        var aliceSource = await CreateAsync(_alice, "Conta da Alice", "BankAccount");
        using var bob = await LoggedInSessionAsync();

        Assert.DoesNotContain(await ListAsync(bob, includeArchived: true), s => s.Id == aliceSource.Id);
        foreach (var response in new[]
        {
            await bob.Client.GetAsync($"{Route}/{aliceSource.Id}"),
            await bob.Client.PatchAsJsonAsync($"{Route}/{aliceSource.Id}", new { name = "Roubada" }),
            await bob.Client.PostAsync($"{Route}/{aliceSource.Id}/archive", null),
            await bob.Client.PostAsync($"{Route}/{aliceSource.Id}/unarchive", null),
        })
        {
            await AssertProblemAsync(response, HttpStatusCode.NotFound, expectedDetail: null);
        }

        // Nada mudou para a Alice; e o Bob pode usar o mesmo nome (a unicidade é por usuário).
        Assert.Equal(aliceSource, await ReadAsync(await _alice.Client.GetAsync($"{Route}/{aliceSource.Id}"), HttpStatusCode.OK));
        Assert.Equal("Conta da Alice", (await CreateAsync(bob, "Conta da Alice", "Cash")).Name);
    }

    [Fact]
    public async Task IdInexistente_Da404()
    {
        await AssertProblemAsync(await _alice.Client.GetAsync($"{Route}/{Guid.NewGuid()}"), HttpStatusCode.NotFound, expectedDetail: null);
    }

    // ---------- Validação ----------

    public static TheoryData<string, string, string> InvalidCreates => new()
    {
        // corpo, campo, mensagem
        { """{ "name": "   ", "type": "Cash" }""", "Name", "Nome é obrigatório." },
        { $$"""{ "name": "{{new string('a', 101)}}", "type": "Cash" }""", "Name", "Nome deve ter no máximo 100 caracteres." },
        { """{ "name": "Carteira" }""", "Type", "Tipo é obrigatório." },
        { """{ "name": "Carteira", "type": "Crypto" }""", "type", InvalidModelStateResponse.InvalidValueMessage },
        { """{ "name": "Carteira", "type": 2 }""", "type", InvalidModelStateResponse.InvalidValueMessage },
    };

    [Theory]
    [MemberData(nameof(InvalidCreates))]
    public async Task DadosInvalidos_Da400ComOCampoEAMensagem(string body, string field, string message)
    {
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await _alice.Client.PostAsync(Route, content);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    [Fact]
    public async Task RenomearComNomeVazio_Da400()
    {
        var created = await CreateAsync(_alice, "Nome bom", "Cash");

        using var response = await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { name = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- Acesso ----------

    [Fact]
    public async Task NaoHaDelete()
    {
        var created = await CreateAsync(_alice, "Indelével", "Cash");

        using var response = await _alice.Client.DeleteAsync($"{Route}/{created.Id}");

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    [Fact]
    public async Task SemLogin_Da401_ESemCsrf_Da400()
    {
        using var anonymous = _factory.CreateSession();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Client.GetAsync(Route)).StatusCode);

        using var noCsrf = _factory.CreateSession();
        var email = await noCsrf.RegisterConfirmedAsync();
        await noCsrf.LoginWithCodeAsync(email);
        noCsrf.Client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");

        Assert.Equal(HttpStatusCode.OK, (await noCsrf.Client.GetAsync(Route)).StatusCode); // GET não exige CSRF
        Assert.Equal(HttpStatusCode.BadRequest,
            (await noCsrf.Client.PostAsJsonAsync(Route, new { name = "Sem CSRF", type = "Cash" })).StatusCode);
        Assert.Empty(await ListAsync(noCsrf));
    }

    // ---------- Apoio ----------

    private async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private static async Task<FinancialSourceResponse> CreateAsync(ApiSession session, string name, string type) =>
        await ReadAsync(await session.Client.PostAsJsonAsync(Route, new { name, type }), HttpStatusCode.Created);

    private static async Task<IReadOnlyList<FinancialSourceResponse>> ListAsync(ApiSession session, bool includeArchived = false)
    {
        using var response = await session.Client.GetAsync(includeArchived ? $"{Route}?includeArchived=true" : Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<FinancialSourceResponse>>(JsonOptions))!;
    }

    private static async Task<FinancialSourceResponse> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<FinancialSourceResponse>(JsonOptions))!;
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode expected, string? expectedDetail)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {body}");
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(expectedDetail, json.RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}
