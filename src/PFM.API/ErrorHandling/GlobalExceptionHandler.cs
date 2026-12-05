using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace PFM.API.ErrorHandling;

/// <summary>
/// Último recurso para exceções não tratadas: registra o erro completo no log
/// e devolve ao cliente um ProblemDetails 500 genérico, sem detalhes internos.
/// <para>
/// REQUISITO FUTURO (junto com os casos de uso, ver README "Requisitos pendentes"): classificar os erros
/// esperados antes deste handler — DomainException → 400/422, OwnershipViolationException e
/// DbUpdateConcurrencyException de dono forjado → 404, nome duplicado → 409, validação → 400.
/// </para>
/// </summary>
internal sealed class GlobalExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        logger.LogError(
            exception,
            "Exceção não tratada ao processar {Method} {Path}. TraceId: {TraceId}",
            httpContext.Request.Method,
            httpContext.Request.Path,
            traceId);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;

        var problemDetails = new ProblemDetails
        {
            Status = StatusCodes.Status500InternalServerError,
            Title = "Ocorreu um erro inesperado.",
            Type = "https://tools.ietf.org/html/rfc9110#section-15.6.1",
        };
        problemDetails.Extensions["traceId"] = traceId;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails,
            Exception = exception,
        });
    }
}
