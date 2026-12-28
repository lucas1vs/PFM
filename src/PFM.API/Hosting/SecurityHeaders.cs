namespace PFM.API.Hosting;

/// <summary>
/// Headers de segurança das respostas da API: sem adivinhação de tipo, sem cache (são dados financeiros) e sem uso dentro de
/// páginas de terceiros. Só em /api, para não quebrar o Swagger e o Scalar em Development.
/// </summary>
internal static class SecurityHeaders
{
    public static IApplicationBuilder UseApiSecurityHeaders(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            // No OnStarting porque o tratamento de exceções limpa os headers já definidos.
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.CacheControl = "no-store";
                headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
                headers["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            });
        }

        return next(context);
    });
}
