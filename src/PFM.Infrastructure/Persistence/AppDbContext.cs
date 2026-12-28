using System.Data;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using PFM.Application.Common;
using PFM.Application.Common.Persistence;
using PFM.Domain.Accounts;
using PFM.Domain.Budgets;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.CreditCards;
using PFM.Domain.InstallmentPlans;
using PFM.Domain.NetWorth;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Email.Outbox;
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
/// <item><b>Hierarquia de categorias:</b> validada no <c>SaveChanges</c>, inclusive contra alterações
/// feitas diretamente pelo ChangeTracker.</item>
/// </list>
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options), IAppDbContext
{
    /// <summary>Nome do filtro global de isolamento por usuário.</summary>
    public const string UserIsolationFilter = "UserIsolation";

    private const int ConsistentReadAttempts = 3;

    /// <summary>Erro do SQL Server para a transação escolhida como vítima de um deadlock.</summary>
    private const int DeadlockVictim = 1205;

    private bool _systemOperation;

    public DbSet<FinancialSource> FinancialSources => Set<FinancialSource>();

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Transaction> Transactions => Set<Transaction>();

    public DbSet<Recurrence> Recurrences => Set<Recurrence>();

    public DbSet<RecurrenceOccurrence> RecurrenceOccurrences => Set<RecurrenceOccurrence>();

    public DbSet<CreditCard> CreditCards => Set<CreditCard>();

    public DbSet<CardInvoice> CardInvoices => Set<CardInvoice>();

    public DbSet<CardPurchase> CardPurchases => Set<CardPurchase>();

    public DbSet<CardInstallment> CardInstallments => Set<CardInstallment>();

    public DbSet<CardRefund> CardRefunds => Set<CardRefund>();

    public DbSet<InstallmentPlan> InstallmentPlans => Set<InstallmentPlan>();

    public DbSet<PlanInstallment> PlanInstallments => Set<PlanInstallment>();

    public DbSet<InstallmentPayment> InstallmentPayments => Set<InstallmentPayment>();

    public DbSet<InstallmentChange> InstallmentChanges => Set<InstallmentChange>();

    public DbSet<SavingsBox> SavingsBoxes => Set<SavingsBox>();

    public DbSet<SavingsBoxClosure> SavingsBoxClosures => Set<SavingsBoxClosure>();

    public DbSet<Budget> Budgets => Set<Budget>();

    public DbSet<BudgetItem> BudgetItems => Set<BudgetItem>();

    public DbSet<BudgetClosure> BudgetClosures => Set<BudgetClosure>();

    public DbSet<BudgetClosureItem> BudgetClosureItems => Set<BudgetClosureItem>();

    public DbSet<NetWorthSnapshot> NetWorthSnapshots => Set<NetWorthSnapshot>();

    public DbSet<NetWorthCorrection> NetWorthCorrections => Set<NetWorthCorrection>();

    /// <summary>E-mails a enviar. Interno: só a Infrastructure usa (não está no <see cref="IAppDbContext"/>).</summary>
    internal DbSet<EmailOutboxMessage> EmailOutbox => Set<EmailOutboxMessage>();

    /// <summary>
    /// Lido pelo EF Core a cada consulta (parametrizado por instância do contexto).
    /// Sem usuário autenticado vale null.
    /// </summary>
    internal Guid? CurrentUserId => currentUser.UserId;

    /// <summary>
    /// Libera a gravação de registros sem a checagem de dono. É <c>internal</c>: só componentes
    /// controlados do próprio Infrastructure (ex.: <see cref="GlobalCategoryAdministration"/>) podem usá-lo;
    /// a API e a Application não têm acesso. A validação da hierarquia de categorias continua valendo
    /// e as consultas continuam filtradas.
    /// </summary>
    internal IDisposable BeginSystemOperation()
    {
        if (_systemOperation)
        {
            throw new InvalidOperationException("Já existe uma operação de sistema em andamento neste contexto.");
        }

        _systemOperation = true;
        return new SystemOperationScope(this);
    }

    /// <summary>
    /// Transação <see cref="IsolationLevel.Serializable"/>: o que foi lido, inclusive a faixa em que uma linha nova entraria,
    /// fica travado até o fim, e quem grava espera. READ COMMITTED (mesmo com versões de linha) só é consistente dentro de
    /// cada consulta, e REPEATABLE READ deixa entrar linha nova. SNAPSHOT não bloquearia, mas exige mudar o banco
    /// (<c>ALLOW_SNAPSHOT_ISOLATION</c>).
    /// <para>
    /// Se houver deadlock com uma gravação, o SQL Server desfaz a transação mais barata, em regra esta, que não gravou nada:
    /// a leitura recomeça do zero.
    /// </para>
    /// <para>
    /// Chamada dentro de outra, participa da transação dela, e quem recomeça é a de fora.
    /// </para>
    /// </summary>
    public async Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction is { } current)
        {
            return current.GetDbTransaction().IsolationLevel == IsolationLevel.Serializable
                ? await read(cancellationToken)
                : throw new InvalidOperationException("Leitura consistente dentro de uma transação que não é Serializable.");
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
                var result = await read(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch (Exception exception) when (attempt < ConsistentReadAttempts && IsDeadlock(exception))
            {
                // Tudo foi desfeito, e nada foi gravado: é só ler de novo.
            }
        }
    }

    private static bool IsDeadlock(Exception? exception) =>
        exception is not null && (exception is SqlException { Number: DeadlockVictim } || IsDeadlock(exception.InnerException));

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
        EnsureCategoryKindAndParentAreImmutable();
        var ids = ParentIdsToLoad();
        var parents = ids.Count == 0 ? [] : ParentsQuery(ids).ToList();
        EnsureCategoryHierarchy(parents);
        EnsureTransactionChangesAreAllowed();
        EnsureCardEntriesAreConsistent();
        EnsureInstallmentPlansAreConsistent();
        EnsureSavingsBoxesAreConsistent();
        EnsureBudgetHistoryIsPreserved();
        EnsureNetWorthHistoryIsPreserved();
        var categoryIds = TransactionCategoryIdsToCheck();
        EnsureTransactionCategoriesAreVisible(categoryIds, categoryIds.Count == 0 ? [] : VisibleCategoryIds(categoryIds).ToList());
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceOwnership();
        EnsureCategoryKindAndParentAreImmutable();
        var ids = ParentIdsToLoad();
        var parents = ids.Count == 0 ? [] : await ParentsQuery(ids).ToListAsync(cancellationToken);
        EnsureCategoryHierarchy(parents);
        EnsureTransactionChangesAreAllowed();
        EnsureCardEntriesAreConsistent();
        EnsureInstallmentPlansAreConsistent();
        EnsureSavingsBoxesAreConsistent();
        EnsureBudgetHistoryIsPreserved();
        EnsureNetWorthHistoryIsPreserved();
        var categoryIds = TransactionCategoryIdsToCheck();
        EnsureTransactionCategoriesAreVisible(categoryIds, categoryIds.Count == 0 ? [] : await VisibleCategoryIds(categoryIds).ToListAsync(cancellationToken));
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

    /// <summary>
    /// O domínio não oferece operação para mudar o tipo nem a categoria principal depois da criação.
    /// Bloquear essas alterações aqui impede, por construção, qualquer inconsistência entre a principal
    /// e suas subcategorias (troca de tipo de um lado só, subcategoria virando principal, terceiro nível etc.).
    /// </summary>
    private void EnsureCategoryKindAndParentAreImmutable()
    {
        foreach (var entry in ChangeTracker.Entries<Category>())
        {
            if (entry.State == EntityState.Modified
                && (entry.Property(c => c.Kind).IsModified || entry.Property(c => c.ParentId).IsModified))
            {
                throw new DomainException("O tipo e a categoria principal de uma categoria não podem ser alterados.");
            }
        }
    }

    /// <summary>
    /// Segunda barreira para os lançamentos (o domínio já não oferece essas operações): tipo, vínculo de estorno
    /// e fatura paga nunca mudam; valor, data e fontes só mudam enquanto o lançamento original era previsto.
    /// </summary>
    private void EnsureTransactionChangesAreAllowed()
    {
        foreach (var entry in ChangeTracker.Entries<Transaction>().Where(e => e.State == EntityState.Modified))
        {
            if (entry.Property(t => t.Type).IsModified || entry.Property(t => t.ReversalOfId).IsModified
                || entry.Property(t => t.CardInvoiceId).IsModified)
            {
                throw new DomainException("O tipo, o vínculo de estorno e a fatura de um lançamento não podem ser alterados.");
            }

            var wasPending = (TransactionStatus)entry.Property(t => t.Status).OriginalValue! == TransactionStatus.Pending;
            var valuesChanged = entry.Property(t => t.Amount).IsModified || entry.Property(t => t.Date).IsModified
                || entry.Property(t => t.SourceId).IsModified || entry.Property(t => t.DestinationSourceId).IsModified;
            if (valuesChanged && !wasPending)
            {
                throw new DomainException("Valor, data e fonte só podem ser alterados em lançamento previsto.");
            }
        }
    }

    /// <summary>
    /// Segunda barreira para o cartão (o domínio já não oferece essas operações): parcelas e estornos nunca mudam, da
    /// compra só mudam descrição e categoria, e a compra nova é gravada junto com todas as parcelas, cuja soma é o total.
    /// </summary>
    private void EnsureCardEntriesAreConsistent()
    {
        if (ChangeTracker.Entries().Any(e => e.State is EntityState.Modified or EntityState.Deleted
                && (e.Entity is CardInstallment or CardRefund || (e.Entity is CardPurchase && e.State == EntityState.Deleted)))
            || ChangeTracker.Entries<CardPurchase>().Any(e => e.State == EntityState.Modified && e.Properties.Any(p => p.IsModified
                && p.Metadata.Name is not (nameof(CardPurchase.Description) or nameof(CardPurchase.CategoryId)))))
        {
            throw new DomainException("Valor, data e parcelas de uma compra (e os estornos dela) não podem ser alterados.");
        }

        var purchases = ChangeTracker.Entries<CardPurchase>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        var installments = ChangeTracker.Entries<CardInstallment>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).ToLookup(i => i.PurchaseId);
        if (purchases.Any(p => installments[p.Id].Count() != p.InstallmentCount || installments[p.Id].Sum(i => i.Amount) != p.TotalAmount)
            || installments.Any(group => purchases.All(p => p.Id != group.Key)))
        {
            throw new DomainException("A compra e as parcelas dela precisam ser gravadas juntas, com a soma igual ao total.");
        }
    }

    /// <summary>
    /// Segunda barreira para os parcelamentos: total original e pagamentos nunca mudam, nada é apagado, e o compromisso
    /// novo é gravado junto com todas as parcelas, cuja soma é o total.
    /// </summary>
    private void EnsureInstallmentPlansAreConsistent()
    {
        if (ChangesOutside<InstallmentPlan>(nameof(InstallmentPlan.Description), nameof(InstallmentPlan.Notes),
                nameof(InstallmentPlan.CategoryId), nameof(InstallmentPlan.SourceId), nameof(InstallmentPlan.OperationCount))
            || ChangesOutside<PlanInstallment>(nameof(PlanInstallment.Amount), nameof(PlanInstallment.DueDate), nameof(PlanInstallment.CanceledAt))
            || ChangesOutside<InstallmentPayment>()
            || ChangesOutside<InstallmentChange>())
        {
            throw new DomainException("O histórico de um parcelamento não pode ser alterado nem apagado.");
        }

        var plans = ChangeTracker.Entries<InstallmentPlan>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        var installments = ChangeTracker.Entries<PlanInstallment>().Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity).ToLookup(i => i.PlanId);
        if (plans.Any(p => installments[p.Id].Count() != p.InstallmentCount || installments[p.Id].Sum(i => i.Amount) != p.OriginalAmount)
            || installments.Any(group => plans.All(p => p.Id != group.Key)))
        {
            throw new DomainException("O compromisso e as parcelas dele precisam ser gravados juntos, com a soma igual ao total.");
        }
    }

    /// <summary>
    /// Segunda barreira para as caixinhas: o tipo de uma fonte nunca muda, a caixinha e a fonte dela nascem juntas, nenhuma
    /// das duas é apagada, e o vínculo e o saldo inicial ficam como nasceram. Os encerramentos só ganham a data de reabertura.
    /// </summary>
    private void EnsureSavingsBoxesAreConsistent()
    {
        if (ChangesOutside<SavingsBox>(nameof(SavingsBox.Purpose), nameof(SavingsBox.TargetAmount), nameof(SavingsBox.Deadline),
                nameof(SavingsBox.OperationCount))
            || ChangesOutside<SavingsBoxClosure>(nameof(SavingsBoxClosure.ReopenedAt))
            || ChangeTracker.Entries<FinancialSource>().Any(e =>
                (e.State == EntityState.Modified && e.Property(s => s.Type).IsModified)
                || (e.State == EntityState.Deleted && e.Entity.IsSavingsBox)))
        {
            throw new DomainException("O vínculo, o saldo inicial e os encerramentos de uma caixinha não podem ser alterados, e ela não pode ser apagada.");
        }

        var boxes = ChangeTracker.Entries<SavingsBox>().Where(e => e.State == EntityState.Added).Select(e => e.Entity.Id).ToHashSet();
        var accounts = ChangeTracker.Entries<FinancialSource>()
            .Where(e => e.State == EntityState.Added && e.Entity.IsSavingsBox).Select(e => e.Entity.Id);
        if (!boxes.SetEquals(accounts))
        {
            throw new DomainException("A caixinha e a fonte dela precisam ser gravadas juntas.");
        }
    }

    /// <summary>Fechamentos de orçamento são histórico: só ganham a data de reabertura. O orçamento nunca é apagado.</summary>
    private void EnsureBudgetHistoryIsPreserved()
    {
        if (ChangesOutside<BudgetClosure>(nameof(BudgetClosure.ReopenedAt))
            || ChangesOutside<BudgetClosureItem>()
            || ChangeTracker.Entries<Budget>().Any(e => e.State == EntityState.Deleted
                || (e.State == EntityState.Modified && e.Property(b => b.Month).IsModified)))
        {
            throw new DomainException("O histórico de um orçamento não pode ser alterado nem apagado.");
        }
    }

    /// <summary>O patrimônio registrado e as correções dele nunca mudam nem são apagados: corrigir cria outro registro.</summary>
    private void EnsureNetWorthHistoryIsPreserved()
    {
        if (ChangesOutside<NetWorthSnapshot>(nameof(NetWorthSnapshot.CorrectionCount)) || ChangesOutside<NetWorthCorrection>())
        {
            throw new DomainException("O histórico do patrimônio não pode ser alterado nem apagado.");
        }
    }

    /// <summary>Alguma entidade do tipo vai ser apagada, ou alterada em algo além das propriedades permitidas.</summary>
    private bool ChangesOutside<T>(params string[] allowed)
        where T : class =>
        ChangeTracker.Entries<T>().Any(e => e.State == EntityState.Deleted
            || (e.State == EntityState.Modified && e.Properties.Any(p => p.IsModified && !allowed.Contains(p.Metadata.Name))));

    /// <summary>
    /// Categorias de lançamentos novos ou recategorizados. A categoria criada no mesmo SaveChanges ainda não está
    /// no banco, mas já passou por <see cref="EnforceOwnership"/> (é do usuário): não precisa ser consultada.
    /// </summary>
    private List<Guid> TransactionCategoryIdsToCheck()
    {
        var addedCategories = ChangeTracker.Entries<Category>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity.Id)
            .ToHashSet();

        var fromTransactions = ChangeTracker.Entries<Transaction>()
            .Where(e => e.State == EntityState.Added || (e.State == EntityState.Modified && e.Property(t => t.CategoryId).IsModified))
            .Select(e => e.Entity.CategoryId)
            .OfType<Guid>();

        // A categoria de uma recorrência segue a mesma regra (FK simples, dono conferido aqui).
        var fromRecurrences = ChangeTracker.Entries<Recurrence>()
            .Where(e => e.State == EntityState.Added || (e.State == EntityState.Modified && e.Property(r => r.CategoryId).IsModified))
            .Select(e => e.Entity.CategoryId)
            .OfType<Guid>();

        var fromPurchases = ChangeTracker.Entries<CardPurchase>()
            .Where(e => e.State == EntityState.Added || (e.State == EntityState.Modified && e.Property(p => p.CategoryId).IsModified))
            .Select(e => e.Entity.CategoryId);

        var fromPlans = ChangeTracker.Entries<InstallmentPlan>()
            .Where(e => e.State == EntityState.Added || (e.State == EntityState.Modified && e.Property(p => p.CategoryId).IsModified))
            .Select(e => e.Entity.CategoryId);

        var fromBudgets = ChangeTracker.Entries<BudgetItem>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified)
            .Select(e => e.Entity.CategoryId);

        return fromTransactions.Concat(fromRecurrences).Concat(fromPurchases).Concat(fromPlans).Concat(fromBudgets)
            .Where(id => !addedCategories.Contains(id))
            .Distinct()
            .ToList();
    }

    /// <summary>Pelo filtro global: só as categorias do usuário e as globais aparecem.</summary>
    private IQueryable<Guid> VisibleCategoryIds(List<Guid> ids) => Categories.Where(c => ids.Contains(c.Id)).Select(c => c.Id);

    /// <summary>
    /// A categoria de um lançamento precisa ser visível ao usuário (dele ou global). A FK é simples (categoria
    /// global não tem dono), então o dono é conferido aqui, antes de qualquer comando ir para o banco.
    /// </summary>
    private static void EnsureTransactionCategoriesAreVisible(List<Guid> requested, List<Guid> visible)
    {
        if (requested.Except(visible).Any())
        {
            throw new OwnershipViolationException(
                "Gravação de lançamento, recorrência, compra, parcelamento ou orçamento recusada: a categoria não existe ou não é visível ao usuário.");
        }
    }

    private sealed record ParentInfo(Guid Id, Guid? ParentId, CategoryKind Kind, DateTimeOffset? ArchivedAt);

    /// <summary>Principais de subcategorias novas que não estão sendo criadas neste mesmo SaveChanges.</summary>
    private List<Guid> ParentIdsToLoad()
    {
        var addedHere = AddedCategories().Select(c => c.Id).ToHashSet();

        return AddedCategories()
            .Select(c => c.ParentId)
            .OfType<Guid>()
            .Where(id => !addedHere.Contains(id))
            .Distinct()
            .ToList();
    }

    /// <summary>
    /// Para o usuário, a consulta passa pelo filtro global: a categoria de outro usuário "não existe".
    /// Em operação de sistema, a existência é verificada sem filtro.
    /// </summary>
    private IQueryable<ParentInfo> ParentsQuery(List<Guid> ids)
    {
        var source = _systemOperation ? Categories.IgnoreQueryFilters() : Categories;
        return source
            .Where(c => ids.Contains(c.Id))
            .Select(c => new ParentInfo(c.Id, c.ParentId, c.Kind, c.ArchivedAt));
    }

    /// <summary>
    /// Toda subcategoria nova precisa de uma principal visível, de primeiro nível, do mesmo tipo e ativa.
    /// Vale também quando a principal está sendo criada no mesmo SaveChanges.
    /// </summary>
    private void EnsureCategoryHierarchy(List<ParentInfo> loadedParents)
    {
        var parents = loadedParents.ToDictionary(p => p.Id);
        foreach (var added in AddedCategories())
        {
            parents.TryAdd(added.Id, new ParentInfo(added.Id, added.ParentId, added.Kind, added.ArchivedAt));
        }

        foreach (var category in AddedCategories())
        {
            if (category.ParentId is not Guid parentId)
            {
                continue;
            }

            if (!parents.TryGetValue(parentId, out var parent))
            {
                throw new OwnershipViolationException(
                    "Gravação de Category recusada: a categoria principal não existe ou não é visível ao usuário.");
            }

            if (parent.ParentId is not null)
            {
                throw new DomainException("Subcategorias não podem ter subcategorias (máximo de dois níveis).");
            }

            if (parent.Kind != category.Kind)
            {
                throw new DomainException("A subcategoria precisa ter o mesmo tipo da categoria principal.");
            }

            if (parent.ArchivedAt is not null)
            {
                throw new DomainException("Não é possível criar subcategoria em uma categoria arquivada.");
            }
        }
    }

    private IEnumerable<Category> AddedCategories() =>
        ChangeTracker.Entries<Category>()
            .Where(e => e.State == EntityState.Added)
            .Select(e => e.Entity);

    private sealed class SystemOperationScope(AppDbContext context) : IDisposable
    {
        public void Dispose() => context._systemOperation = false;
    }
}
