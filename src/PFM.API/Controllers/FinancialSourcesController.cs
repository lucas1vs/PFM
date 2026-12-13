using Microsoft.AspNetCore.Mvc;
using PFM.Application.FinancialSources;

namespace PFM.API.Controllers;

/// <summary>
/// Fontes financeiras do usuário logado (conta bancária, carteira, vales...).
/// Exige login (política padrão) e CSRF nos métodos que alteram dados. Não há DELETE: fontes são arquivadas.
/// Erros: 400 dados inválidos, 404 inexistente ou de outro usuário, 409 nome repetido, 422 regra (ex.: já arquivada).
/// </summary>
[ApiController]
[Route("api/v1/financial-sources")]
[Produces("application/json")]
public sealed class FinancialSourcesController(FinancialSourceService service) : ControllerBase
{
    /// <summary>Lista em ordem de nome. Arquivadas só com <c>?includeArchived=true</c>.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<FinancialSourceResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<FinancialSourceResponse>> List([FromQuery] bool includeArchived, CancellationToken cancellationToken) =>
        service.ListAsync(includeArchived, cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<FinancialSourceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<FinancialSourceResponse> Get(Guid id, CancellationToken cancellationToken) =>
        service.GetAsync(id, cancellationToken);

    /// <summary>Saldo ao fim do dia <c>date</c> (AAAA-MM-DD; sem data: hoje, no horário de Brasília). Só lançamentos confirmados.</summary>
    [HttpGet("{id:guid}/balance")]
    [ProducesResponseType<FinancialSourceBalanceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<FinancialSourceBalanceResponse> GetBalance(Guid id, [FromQuery] DateOnly? date, CancellationToken cancellationToken) =>
        service.GetBalanceAsync(id, date, cancellationToken);

    [HttpPost]
    [ProducesResponseType<FinancialSourceResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CreateFinancialSourceRequest request, CancellationToken cancellationToken)
    {
        var created = await service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Renomeia (o tipo não muda). Devolve a fonte atualizada.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<FinancialSourceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<FinancialSourceResponse> Rename(Guid id, RenameFinancialSourceRequest request, CancellationToken cancellationToken) =>
        service.RenameAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/archive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
    {
        await service.ArchiveAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/unarchive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Unarchive(Guid id, CancellationToken cancellationToken)
    {
        await service.UnarchiveAsync(id, cancellationToken);
        return NoContent();
    }
}
