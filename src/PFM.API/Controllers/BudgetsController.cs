using Microsoft.AspNetCore.Mvc;
using PFM.Application.Budgets;

namespace PFM.API.Controllers;

/// <summary>
/// Orçamento mensal por categoria do usuário logado (<c>month</c> no formato AAAA-MM). Exige login (política padrão) e CSRF
/// nos métodos que alteram dados. Erros: 400 dados inválidos, 404 mês sem orçamento ou categoria inexistente, 409
/// alteração simultânea, 422 regra (ex.: mês fechado, principal e subcategoria juntas).
/// </summary>
[ApiController]
[Route("api/v1/budgets/{month}")]
[Produces("application/json")]
[ProducesResponseType<BudgetResponse>(StatusCodes.Status200OK)]
[ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
public sealed class BudgetsController(BudgetService budgets) : ControllerBase
{
    /// <summary>Orçado contra realizado: renda considerada, limites, consumo e situação de cada categoria.</summary>
    [HttpGet]
    public Task<BudgetResponse> Get(string month, CancellationToken cancellationToken) => budgets.GetAsync(month, cancellationToken);

    /// <summary>Define a distribuição inteira do mês (cria o orçamento, se ainda não existe).</summary>
    [HttpPut]
    public Task<BudgetResponse> Set(string month, SetBudgetRequest request, CancellationToken cancellationToken) =>
        budgets.SetAsync(month, request, cancellationToken);

    /// <summary>Cria o orçamento do mês com os limites de outro (sem <c>from</c>, o anterior).</summary>
    [HttpPost("copy")]
    [ProducesResponseType<CopyBudgetResponse>(StatusCodes.Status201Created)]
    public async Task<IActionResult> Copy(string month, CopyBudgetRequest request, CancellationToken cancellationToken) =>
        CreatedAtAction(nameof(Get), new { month }, await budgets.CopyAsync(month, request, cancellationToken));

    /// <summary>Preserva a renda confirmada até agora; os limites percentuais param de recalcular.</summary>
    [HttpPost("fix-income")]
    public Task<BudgetResponse> FixIncome(string month, CancellationToken cancellationToken) => budgets.FixIncomeAsync(month, cancellationToken);

    /// <summary>Volta a acompanhar a renda confirmada do mês.</summary>
    [HttpPost("release-income")]
    public Task<BudgetResponse> ReleaseIncome(string month, CancellationToken cancellationToken) => budgets.ReleaseIncomeAsync(month, cancellationToken);

    /// <summary>Fecha um mês terminado: renda e limites ficam congelados. O fim do mês, sozinho, não fecha nada.</summary>
    [HttpPost("close")]
    public Task<BudgetResponse> Close(string month, CancellationToken cancellationToken) => budgets.CloseAsync(month, cancellationToken);

    /// <summary>Reabre. O fechamento desfeito continua no histórico.</summary>
    [HttpPost("reopen")]
    public Task<BudgetResponse> Reopen(string month, CancellationToken cancellationToken) => budgets.ReopenAsync(month, cancellationToken);

    /// <summary>Histórico de fechamentos, com a renda e os limites que cada um congelou.</summary>
    [HttpGet("closures")]
    [ProducesResponseType<IReadOnlyList<BudgetClosureResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<BudgetClosureResponse>> Closures(string month, CancellationToken cancellationToken) =>
        budgets.ClosuresAsync(month, cancellationToken);
}
