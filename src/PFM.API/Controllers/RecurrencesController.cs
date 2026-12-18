using Microsoft.AspNetCore.Mvc;
using PFM.Application.Recurrences;
using PFM.Domain.Recurrences;

namespace PFM.API.Controllers;

/// <summary>
/// Recorrências (receitas e despesas que se repetem) e as ocorrências delas, do usuário logado. Exige login
/// (política padrão) e CSRF nos métodos que alteram dados. Cada ocorrência gera um lançamento previsto comum;
/// confirmar, cancelar e editar usam o fluxo de lançamentos. Não há DELETE: a recorrência é pausada ou encerrada.
/// Erros: 400 dados inválidos, 404 recorrência, ocorrência, fonte ou categoria inexistente ou de outro usuário,
/// 409 alteração ou geração simultânea, 422 regra (ex.: encerrada, data inicial antiga, fonte arquivada).
/// </summary>
[ApiController]
[Route("api/v1/recurrences")]
[Produces("application/json")]
public sealed class RecurrencesController(RecurrenceService service) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<RecurrenceResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<RecurrenceResponse>> List([FromQuery] RecurrenceStatus? status, CancellationToken cancellationToken) =>
        service.ListAsync(status, cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<RecurrenceResponse> Get(Guid id, CancellationToken cancellationToken) => service.GetAsync(id, cancellationToken);

    /// <summary>Cria e já gera as ocorrências atrasadas e as próximas (até hoje + 29) como lançamentos previstos.</summary>
    [HttpPost]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateRecurrenceRequest request, CancellationToken cancellationToken)
    {
        var created = await service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Só os campos enviados mudam. As previstas já geradas só mudam com <c>applyToPending: true</c>.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<RecurrenceResponse> Update(Guid id, UpdateRecurrenceRequest request, CancellationToken cancellationToken) =>
        service.UpdateAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/pause")]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<RecurrenceResponse> Pause(Guid id, RecurrenceStopRequest? request, CancellationToken cancellationToken) =>
        service.PauseAsync(id, request ?? new RecurrenceStopRequest(null), cancellationToken);

    [HttpPost("{id:guid}/resume")]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<RecurrenceResponse> Resume(Guid id, CancellationToken cancellationToken) => service.ResumeAsync(id, cancellationToken);

    [HttpPost("{id:guid}/end")]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<RecurrenceResponse> End(Guid id, RecurrenceStopRequest? request, CancellationToken cancellationToken) =>
        service.EndAsync(id, request ?? new RecurrenceStopRequest(null), cancellationToken);

    /// <summary>Mantém a janela de todas as recorrências ativas: atrasadas e próximas até hoje + 29. O front chama ao abrir.</summary>
    [HttpPost("generate")]
    [ProducesResponseType<GenerationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<GenerationResponse> Generate(CancellationToken cancellationToken) => service.GenerateAsync(cancellationToken);

    [HttpGet("{id:guid}/occurrences")]
    [ProducesResponseType<IReadOnlyList<OccurrenceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<IReadOnlyList<OccurrenceResponse>> Occurrences(
        Guid id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken) =>
        service.ListOccurrencesAsync(id, from, to, cancellationToken);

    [HttpGet("{id:guid}/occurrences/{occurrenceId:guid}")]
    [ProducesResponseType<OccurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<OccurrenceResponse> Occurrence(Guid id, Guid occurrenceId, CancellationToken cancellationToken) =>
        service.GetOccurrenceAsync(id, occurrenceId, cancellationToken);

    /// <summary>Edita o lançamento previsto da ocorrência (antecipar ou adiar = mudar <c>date</c>). A data programada não muda.</summary>
    [HttpPatch("{id:guid}/occurrences/{occurrenceId:guid}")]
    [ProducesResponseType<OccurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<OccurrenceResponse> UpdateOccurrence(Guid id, Guid occurrenceId, UpdateOccurrenceRequest request, CancellationToken cancellationToken) =>
        service.UpdateOccurrenceAsync(id, occurrenceId, request, cancellationToken);

    /// <summary>Ignora: cancela o lançamento previsto e marca a ocorrência; a data não é gerada de novo.</summary>
    [HttpPost("{id:guid}/occurrences/{occurrenceId:guid}/skip")]
    [ProducesResponseType<OccurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<OccurrenceResponse> SkipOccurrence(Guid id, Guid occurrenceId, CancellationToken cancellationToken) =>
        service.SkipOccurrenceAsync(id, occurrenceId, cancellationToken);

    [HttpPost("{id:guid}/occurrences/{occurrenceId:guid}/cancel")]
    [ProducesResponseType<OccurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<OccurrenceResponse> CancelOccurrence(Guid id, Guid occurrenceId, CancellationToken cancellationToken) =>
        service.CancelOccurrenceAsync(id, occurrenceId, cancellationToken);

    [HttpPost("{id:guid}/occurrences/{occurrenceId:guid}/confirm")]
    [ProducesResponseType<OccurrenceResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<OccurrenceResponse> ConfirmOccurrence(Guid id, Guid occurrenceId, CancellationToken cancellationToken) =>
        service.ConfirmOccurrenceAsync(id, occurrenceId, cancellationToken);

    /// <summary>Ignora uma data futura da regra antes de ela ser gerada.</summary>
    [HttpPost("{id:guid}/skips")]
    [ProducesResponseType<OccurrenceResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> SkipDate(Guid id, SkipDateRequest request, CancellationToken cancellationToken)
    {
        var occurrence = await service.SkipDateAsync(id, request, cancellationToken);
        return CreatedAtAction(nameof(Occurrence), new { id, occurrenceId = occurrence.Id }, occurrence);
    }
}
