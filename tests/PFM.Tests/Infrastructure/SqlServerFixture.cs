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
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    public const string CaseSensitiveDatabase = "PFM_CaseSensitive";
    public const string CaseSensitiveCollation = "Latin1_General_100_CS_AS";

    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using (var context = CreateContext(currentUserId: null))
        {
            await context.Database.MigrateAsync();
        }

        await using (var connection = new SqlConnection(_container.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"CREATE DATABASE [{CaseSensitiveDatabase}] COLLATE {CaseSensitiveCollation}";
            await command.ExecuteNonQueryAsync();
        }

        await using (var context = CreateContext(currentUserId: null, CaseSensitiveDatabase))
        {
            await context.Database.MigrateAsync();
        }
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Connection string do banco padrão (já migrado), para subir a API real nos testes.</summary>
    internal string ConnectionString => _container.GetConnectionString();

    /// <summary>Cria um contexto "logado" como <paramref name="currentUserId"/> (null = anônimo).</summary>
    internal AppDbContext CreateContext(Guid? currentUserId, string? database = null)
    {
        var connectionString = new SqlConnectionStringBuilder(_container.GetConnectionString());
        if (database is not null)
        {
            connectionString.InitialCatalog = database;
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString.ConnectionString)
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
