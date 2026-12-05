using PFM.Domain.Common;

namespace PFM.Domain.Categories;

/// <summary>
/// Categoria de receita ou despesa.
/// <list type="bullet">
/// <item>Global (<see cref="UserId"/> nulo): visível a todos, somente leitura para os usuários.</item>
/// <item>Do usuário: pode ser renomeada, arquivada e reativada; nunca apagada.</item>
/// <item>No máximo dois níveis: categoria principal e subcategoria. A subcategoria herda o tipo da principal.</item>
/// </list>
/// <para>
/// REQUISITO PENDENTE OBRIGATÓRIO (casos de uso de categorias, Application): ao criar ou renomear,
/// recusar nome igual (sem diferenciar maiúsculas) ao de outra categoria visível do mesmo nível e tipo,
/// incluindo as globais. O índice único do banco só garante a unicidade dentro do mesmo dono.
/// </para>
/// </summary>
public sealed class Category : Entity, IUserOwned
{
    public const int NameMaxLength = 100;

    /// <summary>Dono da categoria; <c>null</c> para categorias globais.</summary>
    public Guid? UserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public CategoryKind Kind { get; private set; }

    /// <summary>Categoria principal; <c>null</c> quando esta é uma categoria principal.</summary>
    public Guid? ParentId { get; private set; }

    public DateTimeOffset? ArchivedAt { get; private set; }

    public bool IsGlobal => UserId is null;

    public bool IsSubcategory => ParentId is not null;

    public bool IsArchived => ArchivedAt is not null;

    /// <summary>Usado pelo EF Core.</summary>
    private Category()
    {
    }

    private Category(Guid? userId, string name, CategoryKind kind, Guid? parentId, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = userId;
        Name = name;
        Kind = kind;
        ParentId = parentId;
    }

    /// <summary>Cria uma categoria principal do usuário.</summary>
    public static Category Create(Guid userId, string name, CategoryKind kind, DateTimeOffset createdAt) =>
        new(
            Guard.NotEmpty(userId, "Usuário"),
            Guard.Name(name, NameMaxLength),
            Guard.DefinedEnum(kind, "Tipo de categoria"),
            parentId: null,
            createdAt);

    /// <summary>Cria uma categoria principal global (sem dono).</summary>
    public static Category CreateGlobal(string name, CategoryKind kind, DateTimeOffset createdAt) =>
        new(
            userId: null,
            Guard.Name(name, NameMaxLength),
            Guard.DefinedEnum(kind, "Tipo de categoria"),
            parentId: null,
            createdAt);

    /// <summary>
    /// Cria uma subcategoria do usuário sob esta categoria, que pode ser do próprio usuário ou global.
    /// A categoria principal não é alterada.
    /// </summary>
    public Category CreateSubcategory(Guid userId, string name, DateTimeOffset createdAt)
    {
        Guard.NotEmpty(userId, "Usuário");

        if (IsSubcategory)
        {
            throw new DomainException("Subcategorias não podem ter subcategorias (máximo de dois níveis).");
        }

        if (!IsGlobal && UserId != userId)
        {
            throw new DomainException("A categoria principal não pertence ao usuário.");
        }

        if (IsArchived)
        {
            throw new DomainException("Não é possível criar subcategoria em uma categoria arquivada.");
        }

        return new Category(userId, Guard.Name(name, NameMaxLength), Kind, Id, createdAt);
    }

    public void Rename(string name)
    {
        EnsureNotGlobal();
        Name = Guard.Name(name, NameMaxLength);
    }

    /// <summary>
    /// Indica se a categoria pode ser usada em novos lançamentos: ela precisa estar ativa e,
    /// se for subcategoria, a categoria principal também (o arquivamento da principal não é
    /// propagado, mas bloqueia o uso das subcategorias). Globais ativas são utilizáveis.
    /// </summary>
    /// <param name="parent">
    /// A categoria principal desta subcategoria; <c>null</c> quando esta é uma categoria principal.
    /// </param>
    public bool IsUsableForNewEntries(Category? parent)
    {
        if (IsSubcategory)
        {
            if (parent is null || parent.Id != ParentId)
            {
                throw new DomainException("Informe a categoria principal desta subcategoria.");
            }
        }
        else if (parent is not null)
        {
            throw new DomainException("Uma categoria principal não tem categoria principal.");
        }

        return !IsArchived && parent?.IsArchived != true;
    }

    public void Archive(DateTimeOffset archivedAt)
    {
        EnsureNotGlobal();

        if (IsArchived)
        {
            throw new DomainException("A categoria já está arquivada.");
        }

        ArchivedAt = archivedAt.ToUniversalTime();
    }

    public void Unarchive()
    {
        EnsureNotGlobal();

        if (!IsArchived)
        {
            throw new DomainException("A categoria não está arquivada.");
        }

        ArchivedAt = null;
    }

    private void EnsureNotGlobal()
    {
        if (IsGlobal)
        {
            throw new DomainException("Categorias globais não podem ser alteradas.");
        }
    }
}
