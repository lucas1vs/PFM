using PFM.Domain.Categories;
using PFM.Domain.Common;

namespace PFM.Tests.Domain;

public sealed class CategoryTests
{
    private static readonly Guid UserA = Guid.NewGuid();
    private static readonly Guid UserB = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static Category UserRoot(Guid? owner = null, CategoryKind kind = CategoryKind.Expense, string name = "Moradia") =>
        Category.Create(owner ?? UserA, name, kind, Now);

    private static Category GlobalRoot(CategoryKind kind = CategoryKind.Expense, string name = "Alimentação") =>
        Category.CreateGlobal(name, kind, Now);

    // ---------- Criação de categoria principal do usuário ----------

    [Fact]
    public void Create_ComDadosValidos_CriaCategoriaPrincipalDoUsuario()
    {
        var category = Category.Create(UserA, "Salário", CategoryKind.Income, Now);

        Assert.NotEqual(Guid.Empty, category.Id);
        Assert.Equal(UserA, category.UserId);
        Assert.Equal("Salário", category.Name);
        Assert.Equal(CategoryKind.Income, category.Kind);
        Assert.Null(category.ParentId);
        Assert.False(category.IsGlobal);
        Assert.False(category.IsSubcategory);
        Assert.False(category.IsArchived);
        Assert.Equal(Now, category.CreatedAt);
    }

    [Fact]
    public void Create_ConverteCreatedAtParaUtcERemoveEspacosDoNome()
    {
        var local = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.FromHours(-3));

        var category = Category.Create(UserA, "  Lazer ", CategoryKind.Expense, local);

        Assert.Equal("Lazer", category.Name);
        Assert.Equal(TimeSpan.Zero, category.CreatedAt.Offset);
        Assert.Equal(local.UtcDateTime, category.CreatedAt.UtcDateTime);
    }

    [Fact]
    public void Create_SemUsuario_LancaDomainException()
    {
        Assert.Throws<DomainException>(() => Category.Create(Guid.Empty, "Lazer", CategoryKind.Expense, Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_SemNome_LancaDomainException(string? name)
    {
        Assert.Throws<DomainException>(() => Category.Create(UserA, name!, CategoryKind.Expense, Now));
    }

    [Fact]
    public void Create_NomeNoLimite_EhAceitoEAcimaDoLimite_LancaDomainException()
    {
        var limit = new string('c', Category.NameMaxLength);

        Assert.Equal(limit, Category.Create(UserA, limit, CategoryKind.Expense, Now).Name);
        Assert.Throws<DomainException>(() => Category.Create(UserA, limit + "c", CategoryKind.Expense, Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public void Create_TipoInexistente_LancaDomainException(int kind)
    {
        Assert.Throws<DomainException>(() => Category.Create(UserA, "Lazer", (CategoryKind)kind, Now));
    }

    // ---------- Categorias globais ----------

    [Fact]
    public void CreateGlobal_CriaCategoriaSemDono()
    {
        var category = GlobalRoot(CategoryKind.Income, "Salário");

        Assert.Null(category.UserId);
        Assert.True(category.IsGlobal);
        Assert.Null(category.ParentId);
        Assert.Equal(CategoryKind.Income, category.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void CreateGlobal_SemNome_LancaDomainException(string? name)
    {
        Assert.Throws<DomainException>(() => Category.CreateGlobal(name!, CategoryKind.Expense, Now));
    }

    [Fact]
    public void Global_NaoPodeSerRenomeada()
    {
        var global = GlobalRoot();

        Assert.Throws<DomainException>(() => global.Rename("Comida"));
        Assert.Equal("Alimentação", global.Name);
    }

    [Fact]
    public void Global_NaoPodeSerArquivada()
    {
        var global = GlobalRoot();

        Assert.Throws<DomainException>(() => global.Archive(Now));
        Assert.False(global.IsArchived);
    }

    [Fact]
    public void Global_NaoPodeSerReativada()
    {
        Assert.Throws<DomainException>(() => GlobalRoot().Unarchive());
    }

    // ---------- Subcategorias ----------

    [Fact]
    public void CreateSubcategory_SobCategoriaPropria_HerdaTipoEApontaParaAPrincipal()
    {
        var parent = UserRoot(kind: CategoryKind.Income, name: "Salário");

        var sub = parent.CreateSubcategory(UserA, "13º salário", Now);

        Assert.Equal(parent.Id, sub.ParentId);
        Assert.Equal(CategoryKind.Income, sub.Kind);
        Assert.Equal(UserA, sub.UserId);
        Assert.True(sub.IsSubcategory);
        Assert.False(sub.IsGlobal);
        Assert.NotEqual(parent.Id, sub.Id);
    }

    [Fact]
    public void CreateSubcategory_SobCategoriaGlobal_PertenceAoUsuarioESemAlterarAGlobal()
    {
        var global = GlobalRoot(CategoryKind.Expense, "Alimentação");

        var sub = global.CreateSubcategory(UserA, "Delivery", Now);

        Assert.Equal(UserA, sub.UserId);
        Assert.Equal(global.Id, sub.ParentId);
        Assert.Equal(CategoryKind.Expense, sub.Kind);
        Assert.True(global.IsGlobal);
        Assert.Null(global.UserId);
        Assert.Equal("Alimentação", global.Name);
        Assert.False(global.IsArchived);
    }

    [Fact]
    public void CreateSubcategory_SobCategoriaDeOutroUsuario_LancaDomainException()
    {
        var parentOfB = UserRoot(owner: UserB);

        Assert.Throws<DomainException>(() => parentOfB.CreateSubcategory(UserA, "Aluguel", Now));
    }

    [Fact]
    public void CreateSubcategory_TerceiroNivel_LancaDomainException()
    {
        var sub = UserRoot().CreateSubcategory(UserA, "Aluguel", Now);

        Assert.Throws<DomainException>(() => sub.CreateSubcategory(UserA, "Reajuste", Now));
    }

    [Fact]
    public void CreateSubcategory_SobCategoriaArquivada_LancaDomainException()
    {
        var parent = UserRoot();
        parent.Archive(Now);

        Assert.Throws<DomainException>(() => parent.CreateSubcategory(UserA, "Aluguel", Now));
    }

    [Fact]
    public void CreateSubcategory_SemUsuario_LancaDomainException()
    {
        Assert.Throws<DomainException>(() => GlobalRoot().CreateSubcategory(Guid.Empty, "Delivery", Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CreateSubcategory_SemNome_LancaDomainException(string? name)
    {
        Assert.Throws<DomainException>(() => UserRoot().CreateSubcategory(UserA, name!, Now));
    }

    [Fact]
    public void CreateSubcategory_NomeAcimaDoLimite_LancaDomainException()
    {
        Assert.Throws<DomainException>(() =>
            UserRoot().CreateSubcategory(UserA, new string('s', Category.NameMaxLength + 1), Now));
    }

    [Fact]
    public void Subcategorias_ComMesmoNome_EmPrincipaisDiferentes_SaoPermitidas()
    {
        var moradia = UserRoot(name: "Moradia");
        var lazer = UserRoot(name: "Lazer");

        var a = moradia.CreateSubcategory(UserA, "Outros", Now);
        var b = lazer.CreateSubcategory(UserA, "Outros", Now);

        Assert.Equal(a.Name, b.Name);
        Assert.NotEqual(a.ParentId, b.ParentId);
    }

    // ---------- Renomear, arquivar e reativar (categoria do usuário) ----------

    [Fact]
    public void Rename_CategoriaDoUsuario_TrocaONome()
    {
        var category = UserRoot();

        category.Rename("  Casa ");

        Assert.Equal("Casa", category.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Rename_SemNome_LancaDomainExceptionEMantemNome(string? name)
    {
        var category = UserRoot();

        Assert.Throws<DomainException>(() => category.Rename(name!));
        Assert.Equal("Moradia", category.Name);
    }

    [Fact]
    public void Rename_Subcategoria_TrocaONome()
    {
        var sub = GlobalRoot().CreateSubcategory(UserA, "Delivery", Now);

        sub.Rename("iFood");

        Assert.Equal("iFood", sub.Name);
    }

    [Fact]
    public void Archive_CategoriaAtiva_ArquivaComDataEmUtc()
    {
        var category = UserRoot();
        var local = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.FromHours(-3));

        category.Archive(local);

        Assert.True(category.IsArchived);
        Assert.Equal(TimeSpan.Zero, category.ArchivedAt!.Value.Offset);
        Assert.Equal(local.UtcDateTime, category.ArchivedAt.Value.UtcDateTime);
    }

    [Fact]
    public void Archive_DuasVezes_LancaDomainExceptionEMantemDataOriginal()
    {
        var category = UserRoot();
        category.Archive(Now);

        Assert.Throws<DomainException>(() => category.Archive(Now.AddDays(1)));
        Assert.Equal(Now, category.ArchivedAt);
    }

    [Fact]
    public void Unarchive_CategoriaArquivada_Reativa()
    {
        var category = UserRoot();
        category.Archive(Now);

        category.Unarchive();

        Assert.False(category.IsArchived);
        Assert.Null(category.ArchivedAt);
    }

    [Fact]
    public void Unarchive_CategoriaAtiva_LancaDomainException()
    {
        Assert.Throws<DomainException>(() => UserRoot().Unarchive());
    }

    [Fact]
    public void Subcategoria_PodeSerArquivadaEReativada()
    {
        var sub = UserRoot().CreateSubcategory(UserA, "Aluguel", Now);

        sub.Archive(Now);
        Assert.True(sub.IsArchived);

        sub.Unarchive();
        Assert.False(sub.IsArchived);
    }

    // ---------- Uso em novos lançamentos ----------

    [Fact]
    public void IsUsableForNewEntries_PrincipalAtiva_EhUtilizavel()
    {
        Assert.True(UserRoot().IsUsableForNewEntries(parent: null));
    }

    [Fact]
    public void IsUsableForNewEntries_PrincipalArquivada_NaoEhUtilizavel()
    {
        var root = UserRoot();
        root.Archive(Now);

        Assert.False(root.IsUsableForNewEntries(parent: null));
    }

    [Fact]
    public void IsUsableForNewEntries_GlobalAtiva_EhUtilizavel()
    {
        Assert.True(GlobalRoot().IsUsableForNewEntries(parent: null));
    }

    [Fact]
    public void IsUsableForNewEntries_SubcategoriaAtivaComPrincipalAtiva_EhUtilizavel()
    {
        var root = UserRoot();
        var sub = root.CreateSubcategory(UserA, "Aluguel", Now);

        Assert.True(sub.IsUsableForNewEntries(root));
    }

    [Fact]
    public void IsUsableForNewEntries_SubcategoriaSobGlobalAtiva_EhUtilizavel()
    {
        var global = GlobalRoot();
        var sub = global.CreateSubcategory(UserA, "Delivery", Now);

        Assert.True(sub.IsUsableForNewEntries(global));
    }

    [Fact]
    public void IsUsableForNewEntries_SubcategoriaAtivaComPrincipalArquivada_NaoEhUtilizavelENaoEhArquivada()
    {
        var root = UserRoot();
        var sub = root.CreateSubcategory(UserA, "Aluguel", Now);
        root.Archive(Now);

        Assert.False(sub.IsUsableForNewEntries(root));
        Assert.False(sub.IsArchived); // o arquivamento da principal não é propagado
    }

    [Fact]
    public void IsUsableForNewEntries_SubcategoriaArquivadaComPrincipalAtiva_NaoEhUtilizavel()
    {
        var root = UserRoot();
        var sub = root.CreateSubcategory(UserA, "Aluguel", Now);
        sub.Archive(Now);

        Assert.False(sub.IsUsableForNewEntries(root));
    }

    [Fact]
    public void IsUsableForNewEntries_PrincipalReativada_VoltaALiberarASubcategoria()
    {
        var root = UserRoot();
        var sub = root.CreateSubcategory(UserA, "Aluguel", Now);
        root.Archive(Now);
        root.Unarchive();

        Assert.True(sub.IsUsableForNewEntries(root));
    }

    [Fact]
    public void IsUsableForNewEntries_SubcategoriaSemPrincipalInformada_LancaDomainException()
    {
        var sub = UserRoot().CreateSubcategory(UserA, "Aluguel", Now);

        Assert.Throws<DomainException>(() => sub.IsUsableForNewEntries(parent: null));
    }

    [Fact]
    public void IsUsableForNewEntries_SubcategoriaComOutraPrincipal_LancaDomainException()
    {
        var sub = UserRoot().CreateSubcategory(UserA, "Aluguel", Now);
        var otherRoot = UserRoot(name: "Lazer");

        Assert.Throws<DomainException>(() => sub.IsUsableForNewEntries(otherRoot));
    }

    [Fact]
    public void IsUsableForNewEntries_PrincipalComPrincipalInformada_LancaDomainException()
    {
        Assert.Throws<DomainException>(() => UserRoot().IsUsableForNewEntries(UserRoot(name: "Lazer")));
    }

    [Fact]
    public void Propriedades_NaoTemSettersPublicos()
    {
        var publicSetters = typeof(Category)
            .GetProperties()
            .Where(p => p.SetMethod?.IsPublic == true)
            .Select(p => p.Name);

        Assert.Empty(publicSetters);
    }
}
