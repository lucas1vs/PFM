using Microsoft.AspNetCore.Mvc;
using PFM.Application.Categories;
using PFM.Domain.Categories;

namespace PFM.API.Controllers;

/// <summary>
/// Categorias de receita e despesa: as do usuário logado e as globais (do sistema, somente leitura, marcadas com
/// <c>isGlobal</c>). Exige login (política padrão) e CSRF nos métodos que alteram dados. Não há DELETE: categorias
/// são arquivadas. Erros: 400 dados inválidos, 403 alterar global, 404 inexistente ou de outro usuário,
/// 409 nome repetido no mesmo nível (inclusive igual a uma global), 422 regra (ex.: já arquivada, terceiro nível).
/// </summary>
[ApiController]
[Route("api/v1/categories")]
[Produces("application/json")]
public sealed class CategoriesController(CategoryService service) : ControllerBase
{
    /// <summary>Árvore (principais com subcategorias), em ordem de nome. Filtro opcional por tipo; arquivadas só com <c>?includeArchived=true</c>.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<CategoryResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<CategoryResponse>> List(
        [FromQuery] CategoryKind? kind, [FromQuery] bool includeArchived, CancellationToken cancellationToken) =>
        service.ListAsync(kind, includeArchived, cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<CategoryResponse> Get(Guid id, [FromQuery] bool includeArchived, CancellationToken cancellationToken) =>
        service.GetAsync(id, includeArchived, cancellationToken);

    /// <summary>
    /// Principal: <c>{ name, kind }</c>. Subcategoria: <c>{ name, parentId }</c> (<c>kind</c> opcional, igual ao da principal);
    /// a principal pode ser global.
    /// </summary>
    [HttpPost]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateCategoryRequest request, CancellationToken cancellationToken)
    {
        var created = await service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Renomeia (tipo e principal não mudam). Devolve a categoria atualizada.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<CategoryResponse> Rename(Guid id, RenameCategoryRequest request, CancellationToken cancellationToken) =>
        service.RenameAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/archive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
    {
        await service.ArchiveAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/unarchive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Unarchive(Guid id, CancellationToken cancellationToken)
    {
        await service.UnarchiveAsync(id, cancellationToken);
        return NoContent();
    }
}
