using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace PFM.API.Auth;

/// <summary>
/// Filtro global de CSRF: valida o token antiforgery (header X-CSRF-TOKEN + cookie __Host-pfm-csrf)
/// em todo método inseguro (POST, PUT, PATCH, DELETE), inclusive login e cadastro.
/// <para>
/// Faz o mesmo que o [AutoValidateAntiforgeryToken] do MVC, que só funciona com os serviços de Views
/// (AddControllersWithViews). Aqui a falha vira um ProblemDetails 400 explícito.
/// Um endpoint pode abrir exceção com [IgnoreAntiforgeryToken] (hoje nenhum usa).
/// </para>
/// </summary>
internal sealed class AntiforgeryValidationFilter(IAntiforgery antiforgery, ILogger<AntiforgeryValidationFilter> logger)
    : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
        {
            return;
        }

        // Respeita a política mais próxima da action (ex.: [IgnoreAntiforgeryToken]).
        if (context.Filters.OfType<IAntiforgeryPolicy>().LastOrDefault() is IgnoreAntiforgeryTokenAttribute)
        {
            return;
        }

        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException ex)
        {
            logger.LogWarning("Token CSRF ausente ou inválido em {Method} {Path}: {Reason}",
                method, context.HttpContext.Request.Path, ex.Message);

            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Token CSRF ausente ou inválido.",
                Detail = "Obtenha um token em GET /api/v1/auth/csrf e envie-o no header X-CSRF-TOKEN.",
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
            })
            {
                StatusCode = StatusCodes.Status400BadRequest,
                ContentTypes = { "application/problem+json" },
            };
        }
    }
}
