using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using PFM.Application.Common;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Persistence;

/// <summary>
/// Contexto do EF Core. Centraliza o isolamento por usuário (proteção BOLA/IDOR):
/// <list type="bullet">
/// <item><b>Leitura:</b> filtro global em toda entidade <see cref="IUserOwned"/> — só aparecem registros do
/// usuário autenticado (e os globais, quando a entidade admite <c>UserId</c> nulo). Sem usuário: nada do usuário.</item>
/// <item><b>Gravação:</b> o <c>SaveChanges</c> recusa criar, alterar ou remover registros de outro usuário
/// e registros globais. Em alterações e remoções o <c>UserId</c> é também conferido pelo próprio banco
/// (coluna usada como token de concorrência no <c>WHERE</c> do UPDATE/DELETE).</item>
/// </list>
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    /// <summary>Nome do filtro global de isolamento por usuário.</summary>
    public const string UserIsolationFilter = "UserIsolation";

    private bool _systemOperation;

    public DbSet<FinancialSource> FinancialSources => Set<FinancialSource>();

    public DbSet<Category> Categories => Set<Category>();

    /// <summary>
    /// Lido pelo EF Core a cada consulta (parametrizado por instância do contexto).
    /// Sem usuário autenticado vale null.
    /// </summary>
    internal Guid? CurrentUserId => currentUser.UserId;

    /// <summary>
    /// Libera a gravação de registros sem a checagem de dono, para processos internos
    /// (ex.: cadastrar categorias globais, jobs). Precisa ser chamado explicitamente no código;
    /// nenhuma requisição da API entra neste modo. As consultas continuam filtradas
    /// (use <c>IgnoreQueryFilters</c> explicitamente quando um processo interno precisar ver tudo).
    /// </summary>
    public IDisposable BeginSystemOperation()
    {
        if (_systemOperation)
        {
            throw new InvalidOperationException("Já existe uma operação de sistema em andamento neste contexto.");
        }

        _systemOperation = true;
        return new SystemOperationScope(this);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        ConfigureUserIsolation(builder);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Decisão do projeto: valores monetários em decimal(18,2), apenas BRL.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceOwnership();
        EnsureCategoryParentsAreVisible(ids => Categories.Where(c => ids.Contains(c.Id)).Select(ToParentInfo).ToList());
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceOwnership();
        var parents = await LoadVisibleParentsAsync(cancellationToken);
        EnsureCategoryParentsAreVisible(_ => parents);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Para cada entidade <see cref="IUserOwned"/>:
    /// filtro <c>UserId == usuário atual</c> (+ <c>OR UserId IS NULL</c> quando a coluna aceita nulo, para os globais)
    /// e <c>UserId</c> como token de concorrência, para o banco conferir o dono em UPDATE/DELETE.
    /// </summary>
    private void ConfigureUserIsolation(ModelBuilder builder)
    {
        var ownedTypes = builder.Model.GetEntityTypes()
            .Where(t => typeof(IUserOwned).IsAssignableFrom(t.ClrType))
            .ToList();

        foreach (var entityType in ownedTypes)
        {
            var userIdProperty = entityType.ClrType.GetProperty(nameof(IUserOwned.UserId))
                ?? throw new InvalidOperationException($"{entityType.ClrType.Name} precisa de uma propriedade pública UserId.");

            var entity = Expression.Parameter(entityType.ClrType, "entity");
            var ownerId = Expression.Convert(Expression.Property(entity, userIdProperty), typeof(Guid?));
            var currentUserId = Expression.Property(Expression.Constant(this), nameof(CurrentUserId));

            // Sem usuário autenticado, CurrentUserId é null e nenhuma linha com dono é retornada.
            Expression visible = Expression.AndAlso(
                Expression.NotEqual(currentUserId, Expression.Constant(null, typeof(Guid?))),
                Expression.Equal(ownerId, currentUserId));

            if (Nullable.GetUnderlyingType(userIdProperty.PropertyType) is not null)
            {
                // Registros globais (UserId nulo) são visíveis a todos.
                visible = Expression.OrElse(Expression.Equal(ownerId, Expression.Constant(null, typeof(Guid?))), visible);
            }

            var entityBuilder = builder.Entity(entityType.ClrType);
            entityBuilder.HasQueryFilter(UserIsolationFilter, Expression.Lambda(visible, entity));
            entityBuilder.Property(userIdProperty.Name).IsConcurrencyToken();
        }
    }

    /// <summary>
    /// Validação de dono antes de qualquer comando ser enviado ao banco.
    /// <list type="bullet">
    /// <item>Added: o <c>UserId</c> precisa ser o do usuário autenticado (registros globais só em operação de sistema).</item>
    /// <item>Modified/Deleted: o <c>UserId</c> original e o atual precisam ser o do usuário autenticado.
    /// O original é o que vai no <c>WHERE</c>; se o objeto foi montado à mão com um dono falso,
    /// o banco não encontra a linha e o EF lança <see cref="DbUpdateConcurrencyException"/>.</item>
    /// </list>
    /// </summary>
    private void EnforceOwnership()
    {
        if (_systemOperation)
        {
            return;
        }

        var userId = CurrentUserId;

        foreach (var entry in ChangeTracker.Entries<IUserOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var entityName = entry.Metadata.ClrType.Name;

            if (userId is null)
            {
                throw new OwnershipViolationException(
                    $"Gravação de {entityName} recusada: não há usuário autenticado.");
            }

            var ownerProperty = entry.Property(nameof(IUserOwned.UserId));
            var currentOwner = (Guid?)ownerProperty.CurrentValue;

            if (currentOwner != userId)
            {
                throw new OwnershipViolationException(
                    $"Gravação de {entityName} recusada: o registro não pertence ao usuário autenticado.");
            }

            if (entry.State != EntityState.Added && (Guid?)ownerProperty.OriginalValue != userId)
            {
                throw new OwnershipViolationException(
                    $"Gravação de {entityName} recusada: não é permitido transferir ou alterar registros de outro usuário.");
            }
        }
    }

    private sealed record ParentInfo(Guid Id, Guid? ParentId, CategoryKind Kind);

    private static readonly Expression<Func<Category, ParentInfo>> ToParentInfo =
        c => new ParentInfo(c.Id, c.ParentId, c.Kind);

    private List<Guid> ParentIdsToVerify() =>
        _systemOperation
            ? []
            : ChangeTracker.Entries<Category>()
                .Where(e => e.State == EntityState.Added
                            || (e.State == EntityState.Modified && e.Property(c => c.ParentId).IsModified))
                .Select(e => e.Entity.ParentId)
                .OfType<Guid>()
                .Where(id => !IsAddedHere(id))
                .Distinct()
                .ToList();

    private bool IsAddedHere(Guid categoryId) =>
        ChangeTracker.Entries<Category>().Any(e => e.State == EntityState.Added && e.Entity.Id == categoryId);

    private async Task<List<ParentInfo>> LoadVisibleParentsAsync(CancellationToken cancellationToken)
    {
        var ids = ParentIdsToVerify();
        return ids.Count == 0
            ? []
            : await Categories.Where(c => ids.Contains(c.Id)).Select(ToParentInfo).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// A categoria principal de uma subcategoria precisa ser visível ao usuário (própria ou global),
    /// ser de primeiro nível e ter o mesmo tipo. A consulta passa pelo filtro global, então a categoria
    /// de outro usuário simplesmente "não existe" aqui.
    /// </summary>
    private void EnsureCategoryParentsAreVisible(Func<List<Guid>, List<ParentInfo>> loadVisibleParents)
    {
        var ids = ParentIdsToVerify();
        if (ids.Count == 0)
        {
            return;
        }

        var parents = loadVisibleParents(ids).ToDictionary(p => p.Id);

        foreach (var entry in ChangeTracker.Entries<Category>())
        {
            if (entry.Entity.ParentId is not Guid parentId || !ids.Contains(parentId))
            {
                continue;
            }

            if (!parents.TryGetValue(parentId, out var parent)
                || parent.ParentId is not null
                || parent.Kind != entry.Entity.Kind)
            {
                throw new OwnershipViolationException(
                    "Gravação de Category recusada: a categoria principal não existe, não é visível ao usuário ou é inválida.");
            }
        }
    }

    private sealed class SystemOperationScope(AppDbContext context) : IDisposable
    {
        public void Dispose() => context._systemOperation = false;
    }
}
