using Microsoft.AspNetCore.Mvc;
using PFM.Application.Reports;

namespace PFM.API.Controllers;

/// <summary>
/// Patrimônio líquido do usuário logado: situação de hoje e registros do fim de cada mês (<c>month</c> no formato AAAA-MM).
/// Exige login (política padrão) e CSRF nos métodos que gravam. O usuário vem da sessão, nunca de um parâmetro. Erros: 400
/// dados inválidos, 404 mês sem registro, 409 correção simultânea, 422 regra (ex.: mês que não terminou).
/// </summary>
[ApiController]
[Route("api/v1/reports/net-worth")]
[Produces("application/json")]
public sealed class NetWorthController(NetWorthService netWorth) : ControllerBase
{
    /// <summary>Ativos, passivos e patrimônio líquido de hoje, com o que compõe cada grupo. Não grava nada.</summary>
    [HttpGet]
    [ProducesResponseType<NetWorthResponse>(StatusCodes.Status200OK)]
    public Task<NetWorthResponse> Get(CancellationToken cancellationToken) => netWorth.GetAsync(cancellationToken);

    /// <summary>
    /// Registros de <c>from</c> a <c>to</c> (<c>AAAA-MM</c>, até 60 meses), do mais antigo para o mais novo. Mês sem
    /// registro não aparece.
    /// </summary>
    [HttpGet("history")]
    [ProducesResponseType<IReadOnlyList<NetWorthSnapshotResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<IReadOnlyList<NetWorthSnapshotResponse>> History([FromQuery] string? from, [FromQuery] string? to, CancellationToken cancellationToken) =>
        netWorth.HistoryAsync(new NetWorthHistoryQuery(from, to), cancellationToken);

    /// <summary>Um registro, com os valores originais e as correções.</summary>
    [HttpGet("snapshots/{month}")]
    [ProducesResponseType<NetWorthSnapshotResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<NetWorthSnapshotResponse> Snapshot(string month, CancellationToken cancellationToken) =>
        netWorth.GetSnapshotAsync(month, cancellationToken);

    /// <summary>
    /// Registra o patrimônio do fim de um mês terminado: <c>201</c>. Se o mês já tem registro, <c>200</c> com o existente,
    /// sem recalcular.
    /// </summary>
    [HttpPost("snapshots")]
    [ProducesResponseType<NetWorthSnapshotResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<NetWorthSnapshotResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Generate(CreateNetWorthSnapshotRequest request, CancellationToken cancellationToken)
    {
        var (snapshot, created) = await netWorth.GenerateAsync(request, cancellationToken);
        return created ? CreatedAtAction(nameof(Snapshot), new { month = snapshot.Month }, snapshot) : Ok(snapshot);
    }

    /// <summary>Recalcula um mês registrado e guarda a correção. Os valores originais continuam no registro.</summary>
    [HttpPost("snapshots/{month}/corrections")]
    [ProducesResponseType<NetWorthSnapshotResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Correct(string month, CorrectNetWorthSnapshotRequest request, CancellationToken cancellationToken) =>
        CreatedAtAction(nameof(Snapshot), new { month }, await netWorth.CorrectAsync(month, request, cancellationToken));
}
