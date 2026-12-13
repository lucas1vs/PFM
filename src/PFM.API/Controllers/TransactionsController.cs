using Microsoft.AspNetCore.Mvc;
using PFM.Application.Transactions;
using PFM.Domain.Transactions;

namespace PFM.API.Controllers;

/// <summary>
/// Lançamentos do usuário logado: receitas, despesas, transferências e ajustes de saldo. Exige login (política
/// padrão) e CSRF nos métodos que alteram dados. Não há DELETE: o previsto é cancelado e o confirmado, estornado.
/// Erros: 400 dados inválidos, 404 lançamento, fonte ou categoria inexistente ou de outro usuário,
/// 409 edição simultânea ou estorno repetido, 422 regra (ex.: data futura confirmada, fonte arquivada).
/// </summary>
[ApiController]
[Route("api/v1/transactions")]
[Produces("application/json")]
public sealed class TransactionsController(TransactionService service) : ControllerBase
{
    /// <summary>
    /// Período obrigatório (<c>from</c> e <c>to</c>, até 366 dias), do mais recente para o mais antigo, paginado.
    /// Filtros opcionais: fonte (origem ou destino), categoria (principal inclui as subcategorias), tipo e situação.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<PagedResponse<TransactionResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<PagedResponse<TransactionResponse>> List(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] Guid? sourceId, [FromQuery] Guid? categoryId,
        [FromQuery] TransactionType? type, [FromQuery] TransactionStatus? status,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery] int pageSize = TransactionQuery.DefaultPageSize) =>
        service.ListAsync(new TransactionQuery(from, to, sourceId, categoryId, type, status, page, pageSize), cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<TransactionResponse> Get(Guid id, CancellationToken cancellationToken) =>
        service.GetAsync(id, cancellationToken);

    [HttpPost]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(CreateTransactionRequest request, CancellationToken cancellationToken)
    {
        var created = await service.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Só os campos enviados mudam. Previsto: tudo menos o tipo. Confirmado: descrição e categoria.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<TransactionResponse> Update(Guid id, UpdateTransactionRequest request, CancellationToken cancellationToken) =>
        service.UpdateAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/confirm")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<TransactionResponse> Confirm(Guid id, CancellationToken cancellationToken) =>
        service.ConfirmAsync(id, cancellationToken);

    [HttpPost("{id:guid}/cancel")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<TransactionResponse> Cancel(Guid id, CancellationToken cancellationToken) =>
        service.CancelAsync(id, cancellationToken);

    /// <summary>Estorna um confirmado: cria o estorno (201, com <c>Location</c>) ligado ao original.</summary>
    [HttpPost("{id:guid}/reverse")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Reverse(Guid id, ReverseTransactionRequest? request, CancellationToken cancellationToken)
    {
        var reversal = await service.ReverseAsync(id, request ?? new ReverseTransactionRequest(null, null), cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = reversal.Id }, reversal);
    }
}
