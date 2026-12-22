using Microsoft.AspNetCore.Mvc;
using PFM.Application.Recurrences;
using PFM.Application.SavingsBoxes;
using PFM.Application.Transactions;

namespace PFM.API.Controllers;

/// <summary>
/// Caixinhas e reservas do usuário logado. Exige login (política padrão) e CSRF nos métodos que alteram dados. Cada
/// movimento é um lançamento de transferência, estornado em <c>POST /transactions/{id}/reverse</c>. Não há DELETE: a
/// caixinha é encerrada. Erros: 400 dados inválidos, 404 inexistente ou de outro usuário, 409 nome repetido ou operação
/// simultânea na caixinha, 422 regra (ex.: saldo insuficiente, caixinha encerrada, fonte que não é a vinculada, vínculo com fonte que não é conta bancária).
/// </summary>
[ApiController]
[Route("api/v1/savings-boxes")]
[Produces("application/json")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
public sealed class SavingsBoxesController(SavingsBoxService boxes, RecurrenceService recurrences) : ControllerBase
{
    /// <summary>Em ordem de nome, com saldo e progresso da meta. Encerradas só com <c>?includeClosed=true</c>.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<SavingsBoxResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<SavingsBoxResponse>> List([FromQuery] bool includeClosed, CancellationToken cancellationToken) =>
        boxes.ListAsync(includeClosed, cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<SavingsBoxResponse>(StatusCodes.Status200OK)]
    public Task<SavingsBoxResponse> Get(Guid id, CancellationToken cancellationToken) => boxes.GetAsync(id, cancellationToken);

    /// <summary>
    /// Cria, independente ou integrada a uma conta bancária (<c>linkedSourceId</c>). O saldo inicial sai de uma fonte ou, com
    /// <c>initialBalanceOutsideSources</c>, é dinheiro que ainda não está em nenhuma.
    /// </summary>
    [HttpPost]
    [ProducesResponseType<SavingsBoxResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateSavingsBoxRequest request, CancellationToken cancellationToken)
    {
        var created = await boxes.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Nome, finalidade, meta e prazo. O saldo só muda por movimentação.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<SavingsBoxResponse>(StatusCodes.Status200OK)]
    public Task<SavingsBoxResponse> Update(Guid id, UpdateSavingsBoxRequest request, CancellationToken cancellationToken) =>
        boxes.UpdateAsync(id, request, cancellationToken);

    [HttpPost("{id:guid}/deposits")]
    [ProducesResponseType<SavingsOperationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Deposit(Guid id, DepositRequest request, CancellationToken cancellationToken) =>
        Moved(await boxes.DepositAsync(id, request, cancellationToken));

    /// <summary>Retira para uma fonte. Sem <c>amount</c>, retira tudo.</summary>
    [HttpPost("{id:guid}/withdrawals")]
    [ProducesResponseType<SavingsOperationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Withdraw(Guid id, WithdrawRequest request, CancellationToken cancellationToken) =>
        Moved(await boxes.WithdrawAsync(id, request, cancellationToken));

    /// <summary>Transfere para outra caixinha. Sem <c>amount</c>, transfere tudo.</summary>
    [HttpPost("{id:guid}/transfers")]
    [ProducesResponseType<SavingsOperationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Transfer(Guid id, TransferToBoxRequest request, CancellationToken cancellationToken) =>
        Moved(await boxes.TransferAsync(id, request, cancellationToken));

    /// <summary>Histórico paginado, do mais recente para o mais antigo. Período (<c>from</c>, <c>to</c>) opcional.</summary>
    [HttpGet("{id:guid}/movements")]
    [ProducesResponseType<PagedResponse<SavingsMovementResponse>>(StatusCodes.Status200OK)]
    public Task<PagedResponse<SavingsMovementResponse>> Movements(
        Guid id, [FromQuery] SavingsMovementQuery query, CancellationToken cancellationToken) =>
        boxes.MovementsAsync(id, query, cancellationToken);

    /// <summary>Encerra, com saldo zero e nenhum depósito a caminho. O histórico continua disponível.</summary>
    [HttpPost("{id:guid}/close")]
    [ProducesResponseType<SavingsBoxResponse>(StatusCodes.Status200OK)]
    public Task<SavingsBoxResponse> Close(Guid id, CancellationToken cancellationToken) => boxes.CloseAsync(id, cancellationToken);

    /// <summary>Reabre, sem lançamento e sem mudar o saldo. Necessário para estornar um movimento de uma caixinha encerrada.</summary>
    [HttpPost("{id:guid}/reopen")]
    [ProducesResponseType<SavingsBoxResponse>(StatusCodes.Status200OK)]
    public Task<SavingsBoxResponse> Reopen(Guid id, CancellationToken cancellationToken) => boxes.ReopenAsync(id, cancellationToken);

    /// <summary>Histórico de encerramentos e reaberturas, do mais recente para o mais antigo.</summary>
    [HttpGet("{id:guid}/closures")]
    [ProducesResponseType<IReadOnlyList<SavingsBoxClosureResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<SavingsBoxClosureResponse>> Closures(Guid id, CancellationToken cancellationToken) =>
        boxes.ClosuresAsync(id, cancellationToken);

    /// <summary>Depósitos recorrentes da caixinha, inclusive os encerrados.</summary>
    [HttpGet("{id:guid}/recurring-deposits")]
    [ProducesResponseType<IReadOnlyList<RecurrenceResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<RecurrenceResponse>> RecurringDeposits(Guid id, CancellationToken cancellationToken) =>
        recurrences.ListDepositsAsync(id, cancellationToken);

    /// <summary>
    /// Cria um depósito recorrente. Ele é uma recorrência: editar, pausar, reativar, encerrar e confirmar cada depósito
    /// ficam em <c>/recurrences/{id}</c>.
    /// </summary>
    [HttpPost("{id:guid}/recurring-deposits")]
    [ProducesResponseType<RecurrenceResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateRecurringDeposit(Guid id, CreateRecurringDepositRequest request, CancellationToken cancellationToken)
    {
        var created = await recurrences.CreateDepositAsync(id, request, cancellationToken);
        return CreatedAtAction(nameof(RecurrencesController.Get), "Recurrences", new { id = created.Id }, created);
    }

    /// <summary>201 apontando para o lançamento criado.</summary>
    private CreatedAtActionResult Moved(SavingsOperationResponse result) =>
        CreatedAtAction(nameof(TransactionsController.Get), "Transactions", new { id = result.TransactionId }, result);
}
