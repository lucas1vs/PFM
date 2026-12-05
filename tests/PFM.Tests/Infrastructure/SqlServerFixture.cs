using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;
using Testcontainers.MsSql;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// SQL Server 2022 descartável (Testcontainers), compartilhado pelos testes de integração.
/// Exige o Docker em execução. Cada teste usa usuários novos, então os testes não interferem entre si.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var context = CreateContext(currentUserId: null);
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>Cria um contexto "logado" como <paramref name="currentUserId"/> (null = anônimo).</summary>
    internal AppDbContext CreateContext(Guid? currentUserId)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(_container.GetConnectionString())
            .Options;

        return new AppDbContext(options, new FakeCurrentUser(currentUserId));
    }

    /// <summary>Cadastra um usuário do Identity diretamente (as entidades têm FK para AspNetUsers).</summary>
    internal async Task<Guid> CreateUserAsync()
    {
        var id = Guid.NewGuid();
        await using var context = CreateContext(currentUserId: null);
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

    /// <summary>Categoria global criada por um processo interno (operação de sistema, sem usuário).</summary>
    internal async Task<Category> CreateGlobalCategoryAsync(string name, CategoryKind kind)
    {
        await using var context = CreateContext(currentUserId: null);
        var category = Category.CreateGlobal(name, kind, Now);
        using (context.BeginSystemOperation())
        {
            context.Categories.Add(category);
            await context.SaveChangesAsync();
        }

        return category;
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "SQL Server (Testcontainers)";
}
