using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using Testcontainers.MsSql;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// SQL Server 2022 descartável (Testcontainers), compartilhado pelos testes de integração.
/// Exige o Docker em execução. Cada teste usa usuários novos, então os testes não interferem entre si.
/// <para>
/// Há dois bancos, ambos criados aplicando as migrations: o padrão (collation do servidor) e um
/// criado com collation que DIFERENCIA maiúsculas, para provar que as regras do modelo não dependem dela.
/// </para>
/// <para>
/// O banco padrão é preparado como em produção: scripts/sql/create-app-logins.sql cria os logins, as migrations são
/// aplicadas com o <c>pfm_migrator</c>, e a API e os testes usam o <c>pfm_app</c>. Uma operação que precise de mais do que ler
/// e gravar dados quebra os testes.
/// </para>
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string DefaultDatabase = "PFM";
    public const string CaseSensitiveDatabase = "PFM_CaseSensitive";
    public const string CaseSensitiveCollation = "Latin1_General_100_CS_AS";

    // Só existem neste container descartável.
    private const string AppPassword = "App-Teste-123!";
    private const string MigratorPassword = "Migrator-Teste-123!";

    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using (var connection = new SqlConnection(_container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{DefaultDatabase}]";
            await command.ExecuteNonQueryAsync();
            command.CommandText = $"CREATE DATABASE [{CaseSensitiveDatabase}] COLLATE {CaseSensitiveCollation}";
            await command.ExecuteNonQueryAsync();
        }

        await CreateLoginsAsync();
        await CreateLoginsAsync(); // o script pode ser rodado de novo sem erro

        await using (var context = CreateContext(MigratorConnectionString, currentUserId: null))
        {
            await context.Database.MigrateAsync();
        }

        await using (var context = CreateContext(currentUserId: null, CaseSensitiveDatabase))
        {
            await context.Database.MigrateAsync();
        }
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Banco padrão (já migrado) com o <c>pfm_app</c>, para subir a API real nos testes.</summary>
    internal string ConnectionString => ConnectionStringFor("pfm_app", AppPassword);

    /// <summary>Banco padrão com o login que só aplica migrations.</summary>
    internal string MigratorConnectionString => ConnectionStringFor("pfm_migrator", MigratorPassword);

    private string ConnectionStringFor(string login, string password) => new SqlConnectionStringBuilder(_container.GetConnectionString())
    {
        InitialCatalog = DefaultDatabase,
        UserID = login,
        Password = password,
    }.ConnectionString;

    /// <summary>Roda o script do repositório com o sqlcmd do container, com as senhas em variáveis de ambiente, como no README.</summary>
    private async Task CreateLoginsAsync()
    {
        var script = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "scripts", "sql", "create-app-logins.sql"));
        await _container.CopyAsync(script, "/tmp/create-app-logins.sql");
        var admin = new SqlConnectionStringBuilder(_container.GetConnectionString());
        var result = await _container.ExecAsync([
            "env", $"SQLCMDPASSWORD={admin.Password}", $"DatabaseName={DefaultDatabase}",
            $"AppPassword={AppPassword}", $"MigratorPassword={MigratorPassword}",
            "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", admin.UserID, "-C", "-b", "-i", "/tmp/create-app-logins.sql"]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"create-app-logins.sql falhou: {result.Stdout} {result.Stderr}");
        }
    }

    internal static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "PFM.slnx")))
        {
            folder = folder.Parent;
        }

        return folder.FullName;
    }

    /// <summary>
    /// Cria um contexto "logado" como <paramref name="currentUserId"/> (null = anônimo). No banco padrão usa o <c>pfm_app</c>;
    /// em outro <paramref name="database"/> (criado pelo próprio teste), o administrador.
    /// </summary>
    internal AppDbContext CreateContext(Guid? currentUserId, string? database = null) => CreateContext(
        database is null
            ? ConnectionString
            : new SqlConnectionStringBuilder(_container.GetConnectionString()) { InitialCatalog = database }.ConnectionString,
        currentUserId);

    internal static AppDbContext CreateContext(string connectionString, Guid? currentUserId)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        return new AppDbContext(options, new FakeCurrentUser(currentUserId));
    }

    /// <summary>Cadastra um usuário do Identity diretamente (as entidades têm FK para AspNetUsers).</summary>
    internal async Task<Guid> CreateUserAsync(string? database = null)
    {
        var id = Guid.NewGuid();
        await using var context = CreateContext(currentUserId: null, database);
        context.Users.Add(new AppUser { Id = id, UserName = $"user-{id:N}", NormalizedUserName = $"USER-{id:N}" });
        await context.SaveChangesAsync();
        return id;
    }

    /// <summary>Salva as entidades logado como <paramref name="userId"/> e devolve a primeira.</summary>
    internal async Task<T> SaveAsync<T>(Guid userId, T entity, params object[] others)
        where T : class
    {
        await using var context = CreateContext(userId);
        context.Add(entity);
        context.AddRange(others);
        await context.SaveChangesAsync();
        return entity;
    }

    /// <summary>Categoria global criada pelo caminho administrativo interno.</summary>
    internal async Task<Category> CreateGlobalCategoryAsync(string name, CategoryKind kind, string? database = null)
    {
        await using var context = CreateContext(currentUserId: null, database);
        return await new GlobalCategoryAdministration(context, TimeProvider.System).CreateAsync(name, kind);
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SQL Server (Testcontainers)";
}
