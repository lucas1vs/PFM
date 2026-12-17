using Microsoft.AspNetCore.Mvc;
using PFM.Application.Reports;

namespace PFM.API.Controllers;

/// <summary>
/// Relatórios do usuário logado, só leitura. Exige login (política padrão). O usuário vem da sessão, nunca de um
/// parâmetro. Erros: 400 parâmetros inválidos.
/// </summary>
[ApiController]
[Route("api/v1/reports")]
[Produces("application/json")]
public sealed class ReportsController(MonthlySummaryService monthlySummary) : ControllerBase
{
    /// <summary>
    /// Resumo do mês (<c>year</c> e <c>month</c> obrigatórios), pela data do lançamento e com todas as fontes:
    /// receitas e despesas realizadas e o resultado, os previstos à parte, e as categorias em árvore.
    /// </summary>
    [HttpGet("monthly-summary")]
    [ProducesResponseType<MonthlySummaryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<MonthlySummaryResponse> MonthlySummary([FromQuery] int? year, [FromQuery] int? month, CancellationToken cancellationToken) =>
        monthlySummary.GetAsync(new MonthlySummaryQuery(year, month), cancellationToken);
}
