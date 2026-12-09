using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PFM.API.ErrorHandling;
using PFM.Application.Categories;
using PFM.Domain.Categories;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Categories;

/// <summary>Etapa 3: /api/v1/categories pela API real, com banco real (Testcontainers) e as globais da migration.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class CategoriesEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/categories";

    private static readonly Guid Alimentacao = GlobalId("Alimentação");
    private static readonly Guid Salario = GlobalId("Salário");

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

    // ---------- Árvore ----------

    [Fact]
    public async Task Listar_TrazAsGlobaisMarcadas_EAsDoUsuarioComSubcategorias()
    {
        var mercado = await CreateAsync(_alice, new { name = "Mercado", parentId = Alimentacao });
        var pets = await CreateAsync(_alice, new { name = "Pets", kind = "Expense" });
        var racao = await CreateAsync(_alice, new { name = "Ração", parentId = pets.Id });

        var tree = await ListAsync(_alice);

        var alimentacao = tree.Single(c => c.Id == Alimentacao);
        Assert.True(alimentacao.IsGlobal);
        Assert.Equal(CategoryKind.Expense, alimentacao.Kind);
        Assert.Equal([mercado.Id], alimentacao.Subcategories.Select(s => s.Id));

        var myPets = tree.Single(c => c.Id == pets.Id);
        Assert.False(myPets.IsGlobal);
        Assert.Equal([racao.Id], myPets.Subcategories.Select(s => s.Id));
        Assert.Equal(pets.Id, myPets.Subcategories[0].ParentId);

        // Só principais no primeiro nível; subcategorias não aparecem soltas.
        Assert.All(tree, c => Assert.Null(c.ParentId));
        Assert.DoesNotContain(tree, c => c.Id == racao.Id || c.Id == mercado.Id);
        Assert.Contains(tree, c => c.Id == Salario && c.IsGlobal);
    }

    [Fact]
    public async Task Listar_FiltraPorTipo_EOrdenaPorNome()
    {
        var b = await CreateAsync(_alice, new { name = "Bolsa de estudos", kind = "Income" });
        var a = await CreateAsync(_alice, new { name = "Aluguel recebido", kind = "Income" });

        var income = await ListAsync(_alice, "?kind=Income");

        Assert.All(income, c => Assert.Equal(CategoryKind.Income, c.Kind));
        Assert.Contains(income, c => c.Id == Salario);
        Assert.DoesNotContain(income, c => c.Id == Alimentacao);
        var mine = income.Where(c => c.Id == a.Id || c.Id == b.Id).Select(c => c.Name);
        Assert.Equal(["Aluguel recebido", "Bolsa de estudos"], mine);
    }

    [Theory]
    [InlineData("expense")]
    [InlineData("EXPENSE")]
    public async Task FiltroPorTipo_AceitaONomeSemDiferenciarMaiusculas(string kind)
    {
        var expense = await ListAsync(_alice, $"?kind={kind}");

        Assert.Contains(expense, c => c.Id == Alimentacao);
        Assert.All(expense, c => Assert.Equal(CategoryKind.Expense, c.Kind));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("-1")]
    [InlineData("Income,Expense")]
    [InlineData("Investment")]
    public async Task FiltroPorTipo_NumeroOuValorInexistente_Da400(string kind)
    {
        using var response = await _alice.Client.GetAsync($"{Route}?kind={Uri.EscapeDataString(kind)}");
        using var json = await ProblemAsync(response, HttpStatusCode.BadRequest);

        Assert.Equal(InvalidModelStateResponse.InvalidValueMessage, json.RootElement.GetProperty("errors").GetProperty("kind")[0].GetString());
    }

    [Fact]
    public async Task ArquivarPrincipal_NaoArquivaNemApagaAsSubcategorias_EReativarSubcategoriaContinuaPermitido()
    {
        var principal = await CreateAsync(_alice, new { name = "Carro", kind = "Expense" });
        var combustivel = await CreateAsync(_alice, new { name = "Combustível", parentId = principal.Id });
        var seguro = await CreateAsync(_alice, new { name = "Seguro", parentId = principal.Id });
        await PostAsync(_alice, $"{Route}/{seguro.Id}/archive", HttpStatusCode.NoContent);

        await PostAsync(_alice, $"{Route}/{principal.Id}/archive", HttpStatusCode.NoContent);

        // A subcategoria ativa continua ativa e consultável (o domínio a torna inutilizável enquanto a principal
        // estiver arquivada: CategoryTests.IsUsableForNewEntries_*).
        var fetched = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{combustivel.Id}"), HttpStatusCode.OK);
        Assert.False(fetched.IsArchived);
        Assert.Equal(principal.Id, fetched.ParentId);

        // Reativar subcategoria com a principal arquivada é permitido (decisão de 09/12).
        await PostAsync(_alice, $"{Route}/{seguro.Id}/unarchive", HttpStatusCode.NoContent);

        var tree = await ListAsync(_alice, "?includeArchived=true");
        var archivedPrincipal = tree.Single(c => c.Id == principal.Id);
        Assert.True(archivedPrincipal.IsArchived);
        Assert.Equal(["Combustível", "Seguro"], archivedPrincipal.Subcategories.Select(s => s.Name));
        Assert.All(archivedPrincipal.Subcategories, s => Assert.False(s.IsArchived));

        // Reativar a principal devolve tudo à listagem padrão.
        await PostAsync(_alice, $"{Route}/{principal.Id}/unarchive", HttpStatusCode.NoContent);
        Assert.Equal(2, (await ListAsync(_alice)).Single(c => c.Id == principal.Id).Subcategories.Count);
    }

    [Fact]
    public async Task Listar_EscondeArquivadas_SemIncludeArchived_InclusiveSubsDePrincipalArquivada()
    {
        var viagens = await CreateAsync(_alice, new { name = "Viagens", kind = "Expense" });
        var hotel = await CreateAsync(_alice, new { name = "Hotel", parentId = viagens.Id });
        var oldSub = await CreateAsync(_alice, new { name = "Feira antiga", parentId = Alimentacao });
        await PostAsync(_alice, $"{Route}/{oldSub.Id}/archive", HttpStatusCode.NoContent);
        await PostAsync(_alice, $"{Route}/{viagens.Id}/archive", HttpStatusCode.NoContent);

        var active = await ListAsync(_alice);
        var all = await ListAsync(_alice, "?includeArchived=true");

        Assert.DoesNotContain(active, c => c.Id == viagens.Id);
        Assert.DoesNotContain(active.Single(c => c.Id == Alimentacao).Subcategories, s => s.Id == oldSub.Id);

        var archivedViagens = all.Single(c => c.Id == viagens.Id);
        Assert.True(archivedViagens.IsArchived);
        Assert.Equal([hotel.Id], archivedViagens.Subcategories.Select(s => s.Id));
        Assert.Contains(all.Single(c => c.Id == Alimentacao).Subcategories, s => s.Id == oldSub.Id && s.IsArchived);
    }

    [Fact]
    public async Task Detalhar_PrincipalComSubcategorias_ESubcategoriaSemFilhos()
    {
        var sub = await CreateAsync(_alice, new { name = "Padaria", parentId = Alimentacao });

        var global = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{Alimentacao}"), HttpStatusCode.OK);
        var fetchedSub = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{sub.Id}"), HttpStatusCode.OK);

        Assert.True(global.IsGlobal);
        Assert.Contains(global.Subcategories, s => s.Id == sub.Id);
        Assert.Equal(Alimentacao, fetchedSub.ParentId);
        Assert.False(fetchedSub.IsGlobal);
        Assert.Empty(fetchedSub.Subcategories);
    }

    // ---------- Criar ----------

    [Fact]
    public async Task CriarPrincipal_Responde201ComLocation()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Route, new { name = "  Assinaturas ", kind = "Expense" });
        var created = await ReadAsync(response, HttpStatusCode.Created);

        Assert.Equal("Assinaturas", created.Name);
        Assert.Equal(CategoryKind.Expense, created.Kind);
        Assert.Null(created.ParentId);
        Assert.False(created.IsGlobal);
        Assert.Equal($"{Route}/{created.Id}", response.Headers.Location?.AbsolutePath);
    }

    [Fact]
    public async Task CriarSubcategoria_HerdaOTipo_ComKindOpcional()
    {
        var withoutKind = await CreateAsync(_alice, new { name = "Freela", parentId = GlobalId("Renda extra") });
        var withSameKind = await CreateAsync(_alice, new { name = "13º", kind = "Income", parentId = Salario });

        Assert.Equal(CategoryKind.Income, withoutKind.Kind);
        Assert.Equal(CategoryKind.Income, withSameKind.Kind);
        Assert.Equal(Salario, withSameKind.ParentId);
    }

    [Fact]
    public async Task CriarSubcategoria_ComKindDiferenteDaPrincipal_Da400()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Route, new { name = "Bônus", kind = "Expense", parentId = Salario });
        using var json = await ProblemAsync(response, HttpStatusCode.BadRequest);

        Assert.Equal(CategoryService.KindMismatchMessage, json.RootElement.GetProperty("errors").GetProperty("Kind")[0].GetString());
    }

    [Fact]
    public async Task TerceiroNivel_Da422()
    {
        var sub = await CreateAsync(_alice, new { name = "Restaurante", parentId = Alimentacao });

        using var response = await _alice.Client.PostAsJsonAsync(Route, new { name = "Japonês", parentId = sub.Id });

        await AssertDetailAsync(response, HttpStatusCode.UnprocessableEntity, "Subcategorias não podem ter subcategorias (máximo de dois níveis).");
    }

    [Fact]
    public async Task SubcategoriaEmPrincipalArquivada_Da422()
    {
        var principal = await CreateAsync(_alice, new { name = "Hobbies", kind = "Expense" });
        await PostAsync(_alice, $"{Route}/{principal.Id}/archive", HttpStatusCode.NoContent);

        using var response = await _alice.Client.PostAsJsonAsync(Route, new { name = "Pintura", parentId = principal.Id });

        await AssertDetailAsync(response, HttpStatusCode.UnprocessableEntity, "Não é possível criar subcategoria em uma categoria arquivada.");
    }

    // ---------- Nome único ----------

    [Fact]
    public async Task PrincipalComNomeDeGlobal_Da409()
    {
        using var create = await _alice.Client.PostAsJsonAsync(Route, new { name = "ALIMENTAÇÃO", kind = "Expense" });
        var other = await CreateAsync(_alice, new { name = "Comida", kind = "Expense" });
        using var rename = await _alice.Client.PatchAsJsonAsync($"{Route}/{other.Id}", new { name = "alimentação" });

        await AssertDetailAsync(create, HttpStatusCode.Conflict, CategoryService.DuplicatePrincipalMessage);
        await AssertDetailAsync(rename, HttpStatusCode.Conflict, CategoryService.DuplicatePrincipalMessage);
    }

    [Fact]
    public async Task MesmoNomeEmTipoOuNivelDiferente_EhPermitido()
    {
        // "Alimentação" é global de despesa: como receita, ou como subcategoria, pode.
        var income = await CreateAsync(_alice, new { name = "Alimentação", kind = "Income" });
        var sub = await CreateAsync(_alice, new { name = "Alimentação", parentId = GlobalId("Saúde") });

        Assert.Equal(CategoryKind.Income, income.Kind);
        Assert.Equal(GlobalId("Saúde"), sub.ParentId);
    }

    [Fact]
    public async Task SubcategoriaComNomeDeIrma_Da409_MasEmOutraPrincipalPode()
    {
        await CreateAsync(_alice, new { name = "Uber", parentId = GlobalId("Transporte") });

        using var duplicate = await _alice.Client.PostAsJsonAsync(Route, new { name = "uber", parentId = GlobalId("Transporte") });
        var elsewhere = await CreateAsync(_alice, new { name = "Uber", parentId = GlobalId("Lazer") });

        await AssertDetailAsync(duplicate, HttpStatusCode.Conflict, CategoryService.DuplicateSubcategoryMessage);
        Assert.Equal(GlobalId("Lazer"), elsewhere.ParentId);
    }

    [Fact]
    public async Task RenomearSoTrocandoMaiusculas_EhPermitido()
    {
        var created = await CreateAsync(_alice, new { name = "farmácia", parentId = GlobalId("Saúde") });

        var renamed = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { name = "Farmácia" }), HttpStatusCode.OK);

        Assert.Equal("Farmácia", renamed.Name);
    }

    // ---------- Renomear e arquivar ----------

    [Fact]
    public async Task Renomear_PATCH_Responde200ComACategoriaAtualizada_SemMudarTipoNemPrincipal()
    {
        var principal = await CreateAsync(_alice, new { name = "Casa", kind = "Expense" });
        var sub = await CreateAsync(_alice, new { name = "Luz", parentId = principal.Id });

        // kind e parentId no corpo são ignorados.
        var renamed = await ReadAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{principal.Id}",
            new { name = "Casa própria", kind = "Income", parentId = Alimentacao }), HttpStatusCode.OK);

        Assert.Equal("Casa própria", renamed.Name);
        Assert.Equal(CategoryKind.Expense, renamed.Kind);
        Assert.Null(renamed.ParentId);
        Assert.Equal([sub.Id], renamed.Subcategories.Select(s => s.Id));
    }

    [Fact]
    public async Task ArquivarEReativar_Respondem204_EORepetidoDa422()
    {
        var created = await CreateAsync(_alice, new { name = "Academia", parentId = GlobalId("Saúde") });

        await PostAsync(_alice, $"{Route}/{created.Id}/archive", HttpStatusCode.NoContent);
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/archive", null),
            HttpStatusCode.UnprocessableEntity, "A categoria já está arquivada.");
        await PostAsync(_alice, $"{Route}/{created.Id}/unarchive", HttpStatusCode.NoContent);
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/unarchive", null),
            HttpStatusCode.UnprocessableEntity, "A categoria não está arquivada.");
    }

    [Fact]
    public async Task AlterarGlobal_Da403_ENadaMuda()
    {
        foreach (var response in new[]
        {
            await _alice.Client.PatchAsJsonAsync($"{Route}/{Alimentacao}", new { name = "Comidinha" }),
            await _alice.Client.PostAsync($"{Route}/{Alimentacao}/archive", null),
            await _alice.Client.PostAsync($"{Route}/{Alimentacao}/unarchive", null),
        })
        {
            await AssertDetailAsync(response, HttpStatusCode.Forbidden, CategoryService.GlobalReadOnlyMessage);
        }

        var global = await ReadAsync(await _alice.Client.GetAsync($"{Route}/{Alimentacao}"), HttpStatusCode.OK);
        Assert.Equal("Alimentação", global.Name);
        Assert.False(global.IsArchived);
    }

    // ---------- Isolamento entre usuários ----------

    [Fact]
    public async Task CategoriaDeOutroUsuario_NaoAparece_ETodaOperacaoDa404()
    {
        var alicePrincipal = await CreateAsync(_alice, new { name = "Coisas da Alice", kind = "Expense" });
        var aliceSub = await CreateAsync(_alice, new { name = "Sub da Alice", parentId = Alimentacao });
        using var bob = await LoggedInSessionAsync();

        var bobTree = await ListAsync(bob, "?includeArchived=true");
        Assert.DoesNotContain(bobTree, c => c.Id == alicePrincipal.Id);
        Assert.DoesNotContain(bobTree.Single(c => c.Id == Alimentacao).Subcategories, s => s.Id == aliceSub.Id);

        foreach (var id in new[] { alicePrincipal.Id, aliceSub.Id })
        {
            foreach (var response in new[]
            {
                await bob.Client.GetAsync($"{Route}/{id}"),
                await bob.Client.PatchAsJsonAsync($"{Route}/{id}", new { name = "Roubada" }),
                await bob.Client.PostAsync($"{Route}/{id}/archive", null),
                await bob.Client.PostAsync($"{Route}/{id}/unarchive", null),
            })
            {
                await AssertDetailAsync(response, HttpStatusCode.NotFound, expectedDetail: null);
            }
        }

        // Subcategoria sob a principal da Alice: 404 (não existe para o Bob).
        await AssertDetailAsync(await bob.Client.PostAsJsonAsync(Route, new { name = "Invasão", parentId = alicePrincipal.Id }),
            HttpStatusCode.NotFound, expectedDetail: null);

        // O Bob pode usar os mesmos nomes: a unicidade é entre as categorias visíveis a ele.
        Assert.Equal("Coisas da Alice", (await CreateAsync(bob, new { name = "Coisas da Alice", kind = "Expense" })).Name);
        Assert.Equal("Sub da Alice", (await CreateAsync(bob, new { name = "Sub da Alice", parentId = Alimentacao })).Name);
        Assert.Equal("Coisas da Alice", (await ReadAsync(await _alice.Client.GetAsync($"{Route}/{alicePrincipal.Id}"), HttpStatusCode.OK)).Name);
    }

    // ---------- Validação e acesso ----------

    public static TheoryData<string, string, string> InvalidCreates => new()
    {
        // corpo, campo, mensagem
        { """{ "name": "", "kind": "Expense" }""", "Name", "Nome é obrigatório." },
        { $$"""{ "name": "{{new string('x', 101)}}", "kind": "Expense" }""", "Name", "Nome deve ter no máximo 100 caracteres." },
        { """{ "name": "Sem tipo" }""", "Kind", "Tipo é obrigatório." },
        { """{ "name": "Tipo ruim", "kind": "Investment" }""", "kind", InvalidModelStateResponse.InvalidValueMessage },
        { """{ "name": "Pai vazio", "parentId": "00000000-0000-0000-0000-000000000000" }""", "ParentId", "Categoria principal inválida." },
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
    public async Task PrincipalInexistente_Da404()
    {
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, new { name = "Órfã", parentId = Guid.NewGuid() }),
            HttpStatusCode.NotFound, expectedDetail: null);
    }

    [Fact]
    public async Task NaoHaDelete_ESemLoginDa401()
    {
        var created = await CreateAsync(_alice, new { name = "Indelével", kind = "Expense" });
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await _alice.Client.DeleteAsync($"{Route}/{created.Id}")).StatusCode);

        using var anonymous = _factory.CreateSession();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.Client.GetAsync(Route)).StatusCode);
    }

    // ---------- Apoio ----------

    private static Guid GlobalId(string name) => GlobalCategorySeed.Categories.Single(c => c.Name == name).Id;

    private async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private static async Task<CategoryResponse> CreateAsync(ApiSession session, object body) =>
        await ReadAsync(await session.Client.PostAsJsonAsync(Route, body), HttpStatusCode.Created);

    private static async Task PostAsync(ApiSession session, string url, HttpStatusCode expected)
    {
        using var response = await session.Client.PostAsync(url, null);
        Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<IReadOnlyList<CategoryResponse>> ListAsync(ApiSession session, string query = "")
    {
        using var response = await session.Client.GetAsync(Route + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<CategoryResponse>>(JsonOptions))!;
    }

    private static async Task<CategoryResponse> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<CategoryResponse>(JsonOptions))!;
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

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}
