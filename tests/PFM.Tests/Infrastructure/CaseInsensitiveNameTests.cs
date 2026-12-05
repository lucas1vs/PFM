using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// A unicidade dos nomes não diferencia maiúsculas mesmo num banco cuja collation padrão DIFERENCIA
/// (<see cref="SqlServerFixture.CaseSensitiveDatabase"/>): a regra vem da collation explícita na coluna.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CaseInsensitiveNameTests(SqlServerFixture db)
{
    private const string Database = SqlServerFixture.CaseSensitiveDatabase;
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private async Task SaveInCaseSensitiveDbAsync(Guid userId, params object[] entities)
    {
        await using var context = db.CreateContext(userId, Database);
        context.AddRange(entities);
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task BancoDeTeste_RealmenteDiferenciaMaiusculasPorPadrao()
    {
        await using var context = db.CreateContext(currentUserId: null, Database);
        var connection = (SqlConnection)context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)), CASE WHEN N'a' = N'A' THEN 1 ELSE 0 END";
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();

        Assert.Equal(SqlServerFixture.CaseSensitiveCollation, reader.GetString(0));
        Assert.Equal(0, reader.GetInt32(1)); // 'a' <> 'A' no padrão deste banco
    }

    [Theory]
    [InlineData("FinancialSources")]
    [InlineData("Categories")]
    public async Task ColunaName_TemCollationCaseInsensitiveExplicita(string table)
    {
        await using var context = db.CreateContext(currentUserId: null, Database);
        var collation = await context.Database
            .SqlQuery<string>($"SELECT CAST(c.collation_name AS nvarchar(128)) AS [Value] FROM sys.columns c WHERE c.object_id = OBJECT_ID({table}) AND c.name = 'Name'")
            .SingleAsync();

        Assert.Equal("Latin1_General_100_CI_AS", collation);
    }

    [Theory]
    [InlineData("Nubank", "NUBANK")]
    [InlineData("Nubank", "nubank")]
    [InlineData("Conta Itaú", "CONTA ITAÚ")]
    public async Task Fonte_ComMesmoNomeEmOutraCaixa_EhRecusada(string original, string duplicate)
    {
        var user = await db.CreateUserAsync(Database);
        await SaveInCaseSensitiveDbAsync(user, FinancialSource.Create(user, original, FinancialSourceType.BankAccount, Now));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveInCaseSensitiveDbAsync(
            user, FinancialSource.Create(user, duplicate, FinancialSourceType.Cash, Now)));
    }

    [Fact]
    public async Task Fonte_ComNomeQueDifereSoNoAcento_EhPermitida()
    {
        var user = await db.CreateUserAsync(Database);

        await SaveInCaseSensitiveDbAsync(user,
            FinancialSource.Create(user, "Poupanca", FinancialSourceType.BankAccount, Now),
            FinancialSource.Create(user, "Poupança", FinancialSourceType.BankAccount, Now));

        await using var context = db.CreateContext(user, Database);
        Assert.Equal(2, await context.FinancialSources.CountAsync());
    }

    [Fact]
    public async Task Fonte_ComAcentoCompostoEDecomposto_ColideNoIndiceUnico()
    {
        var user = await db.CreateUserAsync(Database);
        await SaveInCaseSensitiveDbAsync(user, FinancialSource.Create(user, "Poupança", FinancialSourceType.BankAccount, Now));

        // Mesma palavra com "c" + cedilha combinante: o domínio normaliza para NFC e o banco recusa.
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveInCaseSensitiveDbAsync(
            user, FinancialSource.Create(user, "Poupança", FinancialSourceType.BankAccount, Now)));
    }

    [Fact]
    public async Task Categoria_ComAcentoCompostoEDecomposto_ColideNoIndiceUnico()
    {
        var user = await db.CreateUserAsync(Database);
        await SaveInCaseSensitiveDbAsync(user, Category.Create(user, "Educação", CategoryKind.Expense, Now));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveInCaseSensitiveDbAsync(
            user, Category.Create(user, "Educação", CategoryKind.Expense, Now)));
    }

    [Fact]
    public async Task CategoriaPrincipal_ComMesmoNomeEmOutraCaixa_EhRecusada()
    {
        var user = await db.CreateUserAsync(Database);
        await SaveInCaseSensitiveDbAsync(user, Category.Create(user, "Lazer", CategoryKind.Expense, Now));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveInCaseSensitiveDbAsync(
            user, Category.Create(user, "LAZER", CategoryKind.Expense, Now)));
    }

    [Fact]
    public async Task Subcategoria_ComMesmoNomeEmOutraCaixaNaMesmaPrincipal_EhRecusada()
    {
        var user = await db.CreateUserAsync(Database);
        var root = Category.Create(user, "Moradia", CategoryKind.Expense, Now);
        await SaveInCaseSensitiveDbAsync(user, root, root.CreateSubcategory(user, "Aluguel", Now));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveInCaseSensitiveDbAsync(
            user, root.CreateSubcategory(user, "aLuGuEl", Now)));
    }

    [Fact]
    public async Task CategoriaGlobal_ComMesmoNomeEmOutraCaixa_EhRecusada()
    {
        var name = $"Saúde {Guid.NewGuid():N}";
        await db.CreateGlobalCategoryAsync(name, CategoryKind.Expense, Database);

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            db.CreateGlobalCategoryAsync(name.ToUpperInvariant(), CategoryKind.Expense, Database));
    }

    [Fact]
    public async Task ConsultaPorNome_IgnoraMaiusculas()
    {
        var user = await db.CreateUserAsync(Database);
        await SaveInCaseSensitiveDbAsync(user, FinancialSource.Create(user, "Carteira", FinancialSourceType.Cash, Now));

        await using var context = db.CreateContext(user, Database);

        Assert.True(await context.FinancialSources.AnyAsync(s => s.Name == "CARTEIRA"));
    }
}
