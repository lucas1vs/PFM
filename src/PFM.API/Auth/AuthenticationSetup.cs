using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace PFM.API.Auth;

/// <summary>
/// Autenticação por cookie (ASP.NET Core Identity), autorização "fechada por padrão",
/// proteção CSRF (antiforgery) e limite de requisições nas rotas de login e cadastro.
/// </summary>
internal static class AuthenticationSetup
{
    public const string AuthCookieName = "__Host-pfm";
    public const string CsrfCookieName = "__Host-pfm-csrf";
    public const string CsrfHeaderName = "X-CSRF-TOKEN";

    public const string LoginRateLimitPolicy = "auth-login";
    public const string RegisterRateLimitPolicy = "auth-register";
    public const string VerifyRateLimitPolicy = "auth-verify";
    public const string ResendRateLimitPolicy = "auth-resend";

    public const string TwoFactorPendingCookieName = "__Host-pfm-2fa";
    public const string TrustedDeviceCookieName = "__Host-pfm-device";

    public static IServiceCollection AddCookieAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddIdentityCookies(cookies =>
            {
                // Login pendente (senha certa, esperando o código por e-mail): 5 minutos.
                cookies.TwoFactorUserIdCookie?.Configure(options =>
                {
                    ConfigureHostCookie(options, TwoFactorPendingCookieName);
                    options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
                });

                // "Confiar neste dispositivo": 30 dias. Invalidado pelo logout e pela troca de senha (SecurityStamp novo).
                cookies.TwoFactorRememberMeCookie?.Configure(options =>
                {
                    ConfigureHostCookie(options, TrustedDeviceCookieName);
                    options.ExpireTimeSpan = TimeSpan.FromDays(30);
                });
            });

        services.ConfigureApplicationCookie(options =>
        {
            ConfigureHostCookie(options, AuthCookieName);

            // Sessão de 30 minutos, renovada com o uso. O login é sempre não persistente (sem "lembrar de mim").
            options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            options.SlidingExpiration = true;

            // API: nunca redirecionar para uma página de login; responder 401/403.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        // Confere o SecurityStamp do cookie com o banco. Com 0 segundos, a cada requisição autenticada:
        // depois do logout (que troca o stamp), qualquer cookie antigo do usuário passa a dar 401 na hora.
        // Custo: uma consulta leve por requisição autenticada.
        var stampIntervalSeconds = configuration.GetValue("Authentication:SecurityStampValidationIntervalSeconds", 0);
        services.Configure<SecurityStampValidatorOptions>(options =>
            options.ValidationInterval = TimeSpan.FromSeconds(Math.Max(0, stampIntervalSeconds)));

        // Tudo exige usuário autenticado, a menos que o endpoint diga [AllowAnonymous].
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddAntiforgery(options =>
        {
            options.HeaderName = CsrfHeaderName;
            options.Cookie.Name = CsrfCookieName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.Path = "/";
        });

        services.AddRateLimiting(configuration);

        services.AddOptions<ResendTimingOptions>()
            .Bind(configuration.GetSection(ResendTimingOptions.SectionName))
            .Validate(options => options.ResendConfirmationMinimumMilliseconds >= 0 && options.RegisterMinimumMilliseconds >= 0
                && options.ForgotPasswordMinimumMilliseconds >= 0,
                $"'{ResendTimingOptions.SectionName}:ResendConfirmationMinimumMilliseconds', " +
                $"'{ResendTimingOptions.SectionName}:RegisterMinimumMilliseconds' e " +
                $"'{ResendTimingOptions.SectionName}:ForgotPasswordMinimumMilliseconds' não podem ser negativos.")
            .ValidateOnStart();

        return services;
    }

    /// <summary>
    /// Prefixo __Host-: o navegador só aceita o cookie com Secure, Path=/ e sem Domain.
    /// HttpOnly (JavaScript não lê) e SameSite=Strict (não vai em requisições vindas de outros sites).
    /// </summary>
    private static void ConfigureHostCookie(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions options, string name)
    {
        options.Cookie.Name = name;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.Path = "/";
        options.Cookie.Domain = null;
    }

    private static void AddRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RateLimitingOptions>()
            .Bind(configuration.GetSection(RateLimitingOptions.SectionName))
            .Validate(options => options.Login.IsValid && options.Register.IsValid && options.Verify.IsValid && options.Resend.IsValid,
                $"Configuração '{RateLimitingOptions.SectionName}' inválida: PermitLimit e WindowSeconds devem ser maiores que zero.")
            .ValidateOnStart();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteTooManyRequestsAsync;

            options.AddPolicy(LoginRateLimitPolicy, context =>
                CreatePerIpLimiter(context, context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Login));
            options.AddPolicy(RegisterRateLimitPolicy, context =>
                CreatePerIpLimiter(context, context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Register));
            options.AddPolicy(VerifyRateLimitPolicy, context =>
                CreatePerIpLimiter(context, context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Verify));
            options.AddPolicy(ResendRateLimitPolicy, context =>
                CreatePerIpLimiter(context, context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Resend));
        });
    }

    /// <summary>
    /// Janela fixa por IP, sem fila. Atrás de proxy, o IP é o do cliente só se o proxy estiver em
    /// ForwardedHeaders:KnownProxies (senão todos os clientes dividem o limite do IP do proxy).
    /// </summary>
    private static RateLimitPartition<string> CreatePerIpLimiter(HttpContext context, RateLimitRule rule) =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "ip-desconhecido",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rule.PermitLimit,
                Window = TimeSpan.FromSeconds(rule.WindowSeconds),
                QueueLimit = 0,
                AutoReplenishment = true,
            });

    private static async ValueTask WriteTooManyRequestsAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var httpContext = context.HttpContext;

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            httpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
        }

        var problemDetailsService = httpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Muitas tentativas.",
                Detail = "Aguarde um pouco antes de tentar novamente.",
                Type = "https://tools.ietf.org/html/rfc6585#section-4",
            },
        });
    }
}

/// <summary>
/// Tempo mínimo de resposta de POST /confirm-email/resend, /register e /password/forgot (seção "Authentication").
/// Nenhum deles espera o SMTP, mas a conta existente ainda custa uma gravação a mais na Outbox: sem um piso igual, essa
/// diferença poderia revelar quais e-mails têm conta. Deve ficar acima do tempo normal da requisição.
/// </summary>
public sealed class ResendTimingOptions
{
    public const string SectionName = "Authentication";

    public int ResendConfirmationMinimumMilliseconds { get; set; } = 1000;

    public int RegisterMinimumMilliseconds { get; set; } = 1000;

    public int ForgotPasswordMinimumMilliseconds { get; set; } = 1000;
}

/// <summary>Limites da seção "RateLimiting" do appsettings.</summary>
internal sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public RateLimitRule Login { get; set; } = new();

    public RateLimitRule Register { get; set; } = new();

    /// <summary>Conferência de códigos (login e confirmação de e-mail), de token de recuperação e da senha atual na troca.</summary>
    public RateLimitRule Verify { get; set; } = new();

    /// <summary>Pedidos que enviam e-mail: reenvio de códigos (login e confirmação) e recuperação de senha.</summary>
    public RateLimitRule Resend { get; set; } = new();
}

internal sealed class RateLimitRule
{
    public int PermitLimit { get; set; }

    public int WindowSeconds { get; set; }

    public bool IsValid => PermitLimit > 0 && WindowSeconds > 0;
}
