using Microsoft.AspNetCore.Mvc;
using PFM.Application.Reports;

namespace PFM.API.Controllers;

/// <summary>
/// Relatórios do usuário logado, só leitura (o histórico do patrimônio fica em <see cref="NetWorthController"/>). Exige login (política padrão). O usuário vem da sessão, nunca de um
/// parâmetro. Erros: 400 parâmetros inválidos, 404 categoria inexistente ou de outro usuário, 422 categoria de receita.
/// </summary>
[ApiController]
[Route("api/v1/reports")]
[Produces("application/json")]
public sealed class ReportsController(MonthlySummaryService monthlySummary, ExpenseReportService expenses) : ControllerBase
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

    /// <summary>
    /// Despesas realizadas mês a mês, no total e por categoria, com participação e indicadores. Período: <c>months</c>
    /// (ex.: 3, 6 ou 12, até o mês atual) ou <c>from</c> e <c>to</c> (<c>AAAA-MM</c>). Mês sem movimento aparece zerado.
    /// </summary>
    [HttpGet("expenses")]
    [ProducesResponseType<ExpenseHistoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<ExpenseHistoryResponse> Expenses(
        [FromQuery] int? months, [FromQuery] string? from, [FromQuery] string? to, [FromQuery] Guid? categoryId,
        CancellationToken cancellationToken) =>
        expenses.GetHistoryAsync(new ExpenseHistoryQuery(months, from, to, categoryId), cancellationToken);

    /// <summary>
    /// Compara as despesas de dois períodos de meses (<c>AAAA-MM</c>). Sem <c>from</c> e <c>to</c>, o mês atual; sem
    /// <c>baseFrom</c> e <c>baseTo</c>, o período anterior com a mesma quantidade de meses.
    /// </summary>
    [HttpGet("expenses/comparison")]
    [ProducesResponseType<ExpenseComparisonResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public Task<ExpenseComparisonResponse> CompareExpenses(
        [FromQuery] string? from, [FromQuery] string? to, [FromQuery] string? baseFrom, [FromQuery] string? baseTo,
        CancellationToken cancellationToken) =>
        expenses.CompareAsync(new ExpenseComparisonQuery(from, to, baseFrom, baseTo), cancellationToken);
}
