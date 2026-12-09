using PFM.Domain.Categories;

namespace PFM.Application.Categories;

/// <summary>
/// Categoria como a API devolve. Nas principais, <see cref="Subcategories"/> traz as subcategorias do usuário;
/// nas subcategorias, vem vazia. <see cref="IsGlobal"/> marca as categorias do sistema (somente leitura).
/// </summary>
public sealed record CategoryResponse(
    Guid Id,
    string Name,
    CategoryKind Kind,
    Guid? ParentId,
    bool IsGlobal,
    bool IsArchived,
    DateTimeOffset? ArchivedAt,
    DateTimeOffset CreatedAt,
    IReadOnlyList<CategoryResponse> Subcategories)
{
    public static CategoryResponse From(Category category, IReadOnlyList<CategoryResponse>? subcategories = null) =>
        new(category.Id, category.Name, category.Kind, category.ParentId, category.IsGlobal, category.IsArchived,
            category.ArchivedAt, category.CreatedAt, subcategories ?? []);
}

/// <summary>
/// POST /categories. Sem <see cref="ParentId"/>: categoria principal, com <see cref="Kind"/> obrigatório.
/// Com <see cref="ParentId"/>: subcategoria (da principal do usuário ou global); <see cref="Kind"/> é opcional
/// e, se vier, precisa ser igual ao da principal.
/// </summary>
public sealed record CreateCategoryRequest(string? Name, CategoryKind? Kind, Guid? ParentId);

/// <summary>PATCH /categories/{id}: só o nome pode mudar.</summary>
public sealed record RenameCategoryRequest(string? Name);
