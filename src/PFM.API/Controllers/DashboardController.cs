using Microsoft.AspNetCore.Mvc;
using PFM.Application.Dashboard;

namespace PFM.API.Controllers;

/// <summary>
/// Visão financeira consolidada do usuário logado, só leitura. Exige login (política padrão). O usuário vem da sessão,
/// nunca de um parâmetro. Erros: 400 ano ou mês inválido.
/// </summary>
[ApiController]
[Route("api/v1/dashboard")]
[Produces("application/json")]
public sealed class DashboardController(DashboardService dashboard) : ControllerBase
{
    /// <summary>
    /// Tudo o que o dashboard mostra, em duas partes. <c>period</c> é o mês pedido (<c>year</c> e <c>month</c> juntos; sem os
    /// dois, o atual): receitas, despesas, comparação com o mês anterior e orçamento. <c>current</c> é a situação de hoje,
    /// que não muda com o mês pedido: disponibilidade, compromissos, caixinhas e patrimônio líquido. Não grava nada.
    /// </summary>
    [HttpGet("overview")]
    [ProducesResponseType<DashboardOverviewResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<DashboardOverviewResponse> Overview([FromQuery] int? year, [FromQuery] int? month, CancellationToken cancellationToken) =>
        dashboard.GetOverviewAsync(new DashboardOverviewQuery(year, month), cancellationToken);
}
