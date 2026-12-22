using Microsoft.AspNetCore.Mvc;
using PFM.Application.InstallmentPlans;
using PFM.Domain.InstallmentPlans;

namespace PFM.API.Controllers;

/// <summary>
/// Parcelamentos fora do cartão, do usuário logado. Exige login (política padrão) e CSRF nos métodos que alteram dados.
/// Não há DELETE: parcelas são canceladas, e pagamentos, estornados em <c>POST /transactions/{id}/reverse</c>.
/// Erros: 400 dados inválidos, 404 inexistente ou de outro usuário, 409 operação simultânea no compromisso, 422 regra
/// (ex.: parcela já paga, fonte arquivada, quitação maior que o restante).
/// </summary>
[ApiController]
[Route("api/v1/installment-plans")]
[Produces("application/json")]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
public sealed class InstallmentPlansController(InstallmentPlanService plans) : ControllerBase
{
    /// <summary>Lista com os valores calculados; <c>?status=Active|Settled|Ended</c> filtra.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<InstallmentPlanResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<InstallmentPlanResponse>> List([FromQuery] InstallmentPlanStatus? status, CancellationToken cancellationToken) =>
        plans.ListAsync(status, cancellationToken);

    /// <summary>Todos os compromissos: totais, o mês (<c>?month=AAAA-MM</c>, padrão o atual), atrasadas e próximos vencimentos.</summary>
    [HttpGet("summary")]
    [ProducesResponseType<InstallmentSummaryResponse>(StatusCodes.Status200OK)]
    public Task<InstallmentSummaryResponse> Summary([FromQuery] string? month, CancellationToken cancellationToken) =>
        plans.SummaryAsync(month, cancellationToken);

    /// <summary>O compromisso com as parcelas, os pagamentos (inclusive estornados) e as alterações.</summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType<InstallmentPlanDetailResponse>(StatusCodes.Status200OK)]
    public Task<InstallmentPlanDetailResponse> Get(Guid id, CancellationToken cancellationToken) => plans.GetAsync(id, cancellationToken);

    /// <summary>Cadastra, inclusive um já começado (<c>paidInstallments</c>). Não cria lançamento.</summary>
    [HttpPost]
    [ProducesResponseType<InstallmentPlanDetailResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(CreateInstallmentPlanRequest request, CancellationToken cancellationToken)
    {
        var created = await plans.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Plan.Id }, created);
    }

    /// <summary>Descrição, observações, e a fonte e a categoria dos próximos pagamentos.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<InstallmentPlanDetailResponse>(StatusCodes.Status200OK)]
    public Task<InstallmentPlanDetailResponse> Update(Guid id, UpdateInstallmentPlanRequest request, CancellationToken cancellationToken) =>
        plans.UpdateAsync(id, request, cancellationToken);

    /// <summary>Muda valor ou vencimento de parcelas em aberto (antecipar é mudar o vencimento). O total atual acompanha.</summary>
    [HttpPatch("{id:guid}/installments")]
    [ProducesResponseType<PlanOperationResponse>(StatusCodes.Status200OK)]
    public Task<PlanOperationResponse> ChangeInstallments(Guid id, ChangeInstallmentsRequest request, CancellationToken cancellationToken) =>
        plans.ChangeAsync(id, request, cancellationToken);

    /// <summary>Paga a parcela inteira: cria a despesa confirmada na fonte escolhida.</summary>
    [HttpPost("{id:guid}/installments/{number:int}/pay")]
    [ProducesResponseType<PlanOperationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Pay(Guid id, int number, PayInstallmentRequest request, CancellationToken cancellationToken) =>
        Paid(await plans.PayAsync(id, number, request, cancellationToken));

    [HttpPost("{id:guid}/installments/{number:int}/cancel")]
    [ProducesResponseType<PlanOperationResponse>(StatusCodes.Status200OK)]
    public Task<PlanOperationResponse> Cancel(Guid id, int number, CancellationToken cancellationToken) =>
        plans.CancelAsync(id, number, cancellationToken);

    /// <summary>Quita todas as parcelas em aberto com uma despesa só, do valor realmente pago (até o restante).</summary>
    [HttpPost("{id:guid}/pay-off")]
    [ProducesResponseType<PlanOperationResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> PayOff(Guid id, PayOffPlanRequest request, CancellationToken cancellationToken) =>
        Paid(await plans.PayOffAsync(id, request, cancellationToken));

    /// <summary>Encerra: cancela as parcelas em aberto. O que foi pago continua como está.</summary>
    [HttpPost("{id:guid}/end")]
    [ProducesResponseType<PlanOperationResponse>(StatusCodes.Status200OK)]
    public Task<PlanOperationResponse> End(Guid id, CancellationToken cancellationToken) => plans.EndAsync(id, cancellationToken);

    /// <summary>201 apontando para a despesa criada.</summary>
    private CreatedAtActionResult Paid(PlanOperationResponse result) =>
        CreatedAtAction(nameof(TransactionsController.Get), "Transactions", new { id = result.TransactionId }, result);
}
