using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Domain.Categories;

namespace PFM.Application.Categories;

/// <summary>
/// Casos de uso das categorias. O usuário vê as próprias e as globais (filtro do AppDbContext); as de outro
/// usuário não existem para ele (404). Globais são somente leitura (403), mas aceitam subcategorias do usuário.
/// </summary>
public sealed class CategoryService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<CreateCategoryRequest> createValidator,
    IValidator<RenameCategoryRequest> renameValidator)
{
    public const string DuplicatePrincipalMessage = "Já existe uma categoria com esse nome e tipo (incluindo as categorias padrão).";
    public const string DuplicateSubcategoryMessage = "Já existe uma subcategoria com esse nome nesta categoria.";
    public const string GlobalReadOnlyMessage = "Categorias padrão do sistema não podem ser alteradas.";
    public const string KindMismatchMessage = "O tipo da subcategoria deve ser o mesmo da categoria principal.";

    /// <summary>
    /// Árvore: principais (do usuário e globais) com as subcategorias do usuário, em ordem de nome.
    /// Sem <paramref name="includeArchived"/>, some o que está arquivado (e as subcategorias de uma principal arquivada).
    /// </summary>
    public async Task<IReadOnlyList<CategoryResponse>> ListAsync(CategoryKind? kind, bool includeArchived, CancellationToken cancellationToken = default)
    {
        var query = db.Categories.AsNoTracking();
        if (kind is not null)
        {
            query = query.Where(category => category.Kind == kind);
        }

        if (!includeArchived)
        {
            query = query.Where(category => category.ArchivedAt == null);
        }

        var categories = await query.OrderBy(category => category.Name).ToListAsync(cancellationToken);
        var subcategoriesByParent = categories.Where(c => c.IsSubcategory).ToLookup(c => c.ParentId);

        return categories
            .Where(category => !category.IsSubcategory)
            .Select(principal => CategoryResponse.From(principal,
                subcategoriesByParent[principal.Id].Select(sub => CategoryResponse.From(sub)).ToList()))
            .ToList();
    }

    /// <summary>A categoria; se for principal, com as subcategorias do usuário (arquivadas só com <paramref name="includeArchived"/>).</summary>
    public async Task<CategoryResponse> GetAsync(Guid id, bool includeArchived, CancellationToken cancellationToken = default)
    {
        var category = await FindAsync(id, cancellationToken, tracking: false);
        if (category.IsSubcategory)
        {
            return CategoryResponse.From(category);
        }

        var subcategories = await db.Categories.AsNoTracking()
            .Where(sub => sub.ParentId == id && (includeArchived || sub.ArchivedAt == null))
            .OrderBy(sub => sub.Name)
            .ToListAsync(cancellationToken);

        return CategoryResponse.From(category, subcategories.Select(sub => CategoryResponse.From(sub)).ToList());
    }

    public async Task<CategoryResponse> CreateAsync(CreateCategoryRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = timeProvider.GetUtcNow();
        Category category;
        if (request.ParentId is Guid parentId)
        {
            // Principal de outro usuário não é visível: 404, como se não existisse.
            var parent = await FindAsync(parentId, cancellationToken, tracking: false);
            if (request.Kind is CategoryKind kind && kind != parent.Kind)
            {
                throw new ValidationException([new ValidationFailure(nameof(CreateCategoryRequest.Kind), KindMismatchMessage)]);
            }

            // Regras do domínio: no máximo dois níveis e principal ativa (senão 422).
            category = parent.CreateSubcategory(UserId(), request.Name!, now);
        }
        else
        {
            category = Category.Create(UserId(), request.Name!, request.Kind!.Value, now);
        }

        await EnsureNameIsFreeAsync(category, cancellationToken);

        db.Categories.Add(category);
        await db.SaveChangesAsync(cancellationToken);
        return CategoryResponse.From(category);
    }

    /// <summary>Só o nome muda (tipo e principal são imutáveis). Devolve a categoria atualizada.</summary>
    public async Task<CategoryResponse> RenameAsync(Guid id, RenameCategoryRequest request, CancellationToken cancellationToken = default)
    {
        await renameValidator.ValidateAndThrowAsync(request, cancellationToken);

        var category = await FindEditableAsync(id, cancellationToken);
        category.Rename(request.Name!);
        await EnsureNameIsFreeAsync(category, cancellationToken);

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, includeArchived: false, cancellationToken);
    }

    public async Task ArchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var category = await FindEditableAsync(id, cancellationToken);
        category.Archive(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task UnarchiveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var category = await FindEditableAsync(id, cancellationToken);
        category.Unarchive();
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<Category> FindAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.Categories : db.Categories.AsNoTracking();
        return await query.SingleOrDefaultAsync(category => category.Id == id, cancellationToken) ?? throw new NotFoundException();
    }

    /// <summary>Categoria do usuário. A global é visível, mas não pode ser alterada: 403 (antes da regra do domínio).</summary>
    private async Task<Category> FindEditableAsync(Guid id, CancellationToken cancellationToken)
    {
        var category = await FindAsync(id, cancellationToken);
        return category.IsGlobal ? throw new ForbiddenOperationException(GlobalReadOnlyMessage) : category;
    }

    /// <summary>
    /// Nome único entre as categorias visíveis do mesmo nível, sem diferenciar maiúsculas (collation da coluna),
    /// inclusive arquivadas:
    /// principal → outras principais do mesmo tipo, do usuário e globais;
    /// subcategoria → as irmãs na mesma principal.
    /// O índice único do banco segura requisições simultâneas do mesmo usuário (também 409).
    /// </summary>
    private async Task EnsureNameIsFreeAsync(Category category, CancellationToken cancellationToken)
    {
        var sameLevel = category.ParentId is Guid parentId
            ? db.Categories.Where(other => other.ParentId == parentId)
            : db.Categories.Where(other => other.ParentId == null && other.Kind == category.Kind);

        if (await sameLevel.AnyAsync(other => other.Name == category.Name && other.Id != category.Id, cancellationToken))
        {
            throw new DuplicateNameException(category.IsSubcategory ? DuplicateSubcategoryMessage : DuplicatePrincipalMessage);
        }
    }

    private Guid UserId() => currentUser.UserId
        ?? throw new InvalidOperationException("Categoria sem usuário autenticado.");
}
