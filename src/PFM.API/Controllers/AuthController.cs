using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using PFM.API.Auth;
using PFM.Application.Auth;
using PFM.Application.Common;

namespace PFM.API.Controllers;

/// <summary>
/// Cadastro, confirmação de e-mail, login em duas etapas (senha + código por e-mail), senha e sessão por cookie.
/// A regra fica no <see cref="IAuthService"/>; aqui só HTTP.
/// <para>
/// CSRF: todo POST exige o header X-CSRF-TOKEN com o token de GET /csrf. O token é ligado ao usuário,
/// então o cliente deve buscar um novo depois do login e depois do logout.
/// </para>
/// </summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(IAuthService authService) : ControllerBase
{
    public const string InvalidCredentialsMessage = "E-mail ou senha inválidos.";
    public const string RegisterAcceptedMessage =
        "Cadastro recebido. Se o e-mail puder ser usado, enviamos um código para confirmá-lo.";
    public const string LoginCodeSentMessage = "Enviamos um código de acesso para o seu e-mail.";
    public const string InvalidCodeMessage = "Código inválido ou expirado.";
    public const string NoPendingLoginMessage = "Não há login pendente. Entre com e-mail e senha novamente.";
    public const string EmailNotConfirmedTitle = "E-mail não confirmado.";
    public const string EmailNotConfirmedMessage = "Confirme seu e-mail para entrar. Enviamos um novo código.";
    public const string ConfirmationResentMessage =
        "Se houver uma conta aguardando confirmação com este e-mail, enviamos um novo código.";
    public const string PasswordResetRequestedMessage =
        "Se houver uma conta com este e-mail, enviamos as instruções para criar uma nova senha.";
    public const string InvalidResetTokenMessage = "Token inválido ou expirado.";
    public const string WrongCurrentPasswordMessage = "Senha atual incorreta.";
    public const string PasswordConflictTitle = "A conta foi alterada por outra requisição.";
    public const string PasswordConflictMessage = "A senha não foi alterada. Tente de novo.";
    public const string SessionsNotRevokedTitle = "Não foi possível encerrar as outras sessões.";
    public const string SessionsNotRevokedMessage =
        "Você saiu deste dispositivo, mas sessões em outros dispositivos podem continuar ativas. " +
        "Entre novamente e saia outra vez para tentar de novo.";

    [AllowAnonymous]
    [HttpPost("register")]
    [EnableRateLimiting(AuthenticationSetup.RegisterRateLimitPolicy)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register(
        RegisterRequest request,
        [FromServices] IValidator<RegisterRequest> validator,
        [FromServices] IOptions<ResendTimingOptions> timing,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        var started = timeProvider.GetTimestamp();
        var result = await authService.RegisterAsync(request, cancellationToken);
        if (!result.Accepted)
        {
            return ValidationFailed(result.Errors);
        }

        // Mesma resposta, no mesmo piso de tempo, para e-mail novo, conta pendente, conta confirmada e envio
        // limitado; não faz login automático.
        await WaitForMinimumAsync(started, timing.Value.RegisterMinimumMilliseconds, timeProvider, cancellationToken);
        return Accepted(new MessageResponse(RegisterAcceptedMessage));
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting(AuthenticationSetup.LoginRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<LoginCodeResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Login(
        LoginRequest request,
        [FromServices] IValidator<LoginRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        return await authService.LoginAsync(request, cancellationToken) switch
        {
            // Dispositivo confiável: a sessão já foi criada.
            LoginResult.Succeeded => NoContent(),
            LoginResult.RequiresCode => Accepted(new LoginCodeResponse(true, LoginCodeSentMessage)),
            LoginResult.EmailNotConfirmed => Problem(
                title: EmailNotConfirmedTitle, detail: EmailNotConfirmedMessage, statusCode: StatusCodes.Status403Forbidden),
            _ => InvalidCredentials(),
        };
    }

    /// <summary>Segunda etapa do login: o código enviado por e-mail. Com rememberDevice, não pede código por 30 dias.</summary>
    [AllowAnonymous]
    [HttpPost("login/verify")]
    [EnableRateLimiting(AuthenticationSetup.VerifyRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyLogin(
        VerifyLoginRequest request,
        [FromServices] IValidator<VerifyLoginRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        return await authService.VerifyLoginAsync(request, cancellationToken)
            ? NoContent()
            : Problem(title: InvalidCodeMessage, detail: InvalidCodeMessage, statusCode: StatusCodes.Status401Unauthorized);
    }

    [AllowAnonymous]
    [HttpPost("login/resend")]
    [EnableRateLimiting(AuthenticationSetup.ResendRateLimitPolicy)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ResendLoginCode(CancellationToken cancellationToken) =>
        await authService.ResendLoginCodeAsync(cancellationToken)
            ? Accepted(new MessageResponse(LoginCodeSentMessage))
            : Problem(title: NoPendingLoginMessage, detail: NoPendingLoginMessage, statusCode: StatusCodes.Status401Unauthorized);

    [AllowAnonymous]
    [HttpPost("confirm-email")]
    [EnableRateLimiting(AuthenticationSetup.VerifyRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfirmEmail(
        ConfirmEmailRequest request,
        [FromServices] IValidator<ConfirmEmailRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        return await authService.ConfirmEmailAsync(request, cancellationToken)
            ? NoContent()
            : Problem(title: InvalidCodeMessage, detail: InvalidCodeMessage, statusCode: StatusCodes.Status400BadRequest);
    }

    /// <summary>Resposta sempre igual, exista ou não o e-mail.</summary>
    [AllowAnonymous]
    [HttpPost("confirm-email/resend")]
    [EnableRateLimiting(AuthenticationSetup.ResendRateLimitPolicy)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ResendConfirmation(
        ResendConfirmationRequest request,
        [FromServices] IValidator<ResendConfirmationRequest> validator,
        [FromServices] IOptions<ResendTimingOptions> timing,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        // Piso de tempo igual para e-mail inexistente, conta já confirmada, reenvio limitado e conta pendente
        // (que grava a mensagem): o tempo de resposta não pode revelar quais e-mails têm conta.
        var started = timeProvider.GetTimestamp();
        await authService.ResendConfirmationAsync(request, cancellationToken);

        await WaitForMinimumAsync(started, timing.Value.ResendConfirmationMinimumMilliseconds, timeProvider, cancellationToken);
        return Accepted(new MessageResponse(ConfirmationResentMessage));
    }

    /// <summary>Pede o token de recuperação de senha. Resposta e tempo mínimo iguais, exista ou não a conta.</summary>
    [AllowAnonymous]
    [HttpPost("password/forgot")]
    [EnableRateLimiting(AuthenticationSetup.ResendRateLimitPolicy)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ForgotPassword(
        ForgotPasswordRequest request,
        [FromServices] IValidator<ForgotPasswordRequest> validator,
        [FromServices] IOptions<ResendTimingOptions> timing,
        [FromServices] TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        var started = timeProvider.GetTimestamp();
        await authService.ForgotPasswordAsync(request, cancellationToken);

        await WaitForMinimumAsync(started, timing.Value.ForgotPasswordMinimumMilliseconds, timeProvider, cancellationToken);
        return Accepted(new MessageResponse(PasswordResetRequestedMessage));
    }

    /// <summary>
    /// Cria a senha nova com o token do e-mail. Encerra todas as sessões e dispositivos confiáveis; não faz login.
    /// E-mail inexistente e token inválido, vencido ou já usado têm a mesma resposta.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("password/reset")]
    [EnableRateLimiting(AuthenticationSetup.VerifyRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResetPassword(
        ResetPasswordRequest request,
        [FromServices] IValidator<ResetPasswordRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        var result = await authService.ResetPasswordAsync(request, cancellationToken);
        return result.Status == PasswordUpdateStatus.Refused
            ? Problem(title: InvalidResetTokenMessage, detail: InvalidResetTokenMessage, statusCode: StatusCodes.Status400BadRequest)
            : PasswordUpdated(result);
    }

    /// <summary>
    /// Troca a senha do usuário logado. A sessão atual continua (cookie renovado na resposta); as outras e todos os
    /// dispositivos confiáveis, inclusive este, deixam de valer.
    /// </summary>
    [HttpPost("password/change")]
    [EnableRateLimiting(AuthenticationSetup.VerifyRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordRequest request,
        [FromServices] IValidator<ChangePasswordRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        var result = await authService.ChangePasswordAsync(request, cancellationToken);
        if (result.Status == PasswordUpdateStatus.Refused)
        {
            ModelState.AddModelError(nameof(ChangePasswordRequest.CurrentPassword), WrongCurrentPasswordMessage);
            return ValidationProblem(ModelState);
        }

        return PasswordUpdated(result);
    }

    private IActionResult PasswordUpdated(PasswordUpdateResult result) => result.Status switch
    {
        PasswordUpdateStatus.Succeeded => NoContent(),
        PasswordUpdateStatus.Conflict => Problem(
            title: PasswordConflictTitle, detail: PasswordConflictMessage, statusCode: StatusCodes.Status409Conflict),
        _ => ValidationFailed(result.Errors),
    };

    /// <summary>Completa o tempo que falta para a resposta não sair antes do piso (ver <see cref="ResendTimingOptions"/>).</summary>
    private static async Task WaitForMinimumAsync(long started, int minimumMilliseconds, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var remaining = TimeSpan.FromMilliseconds(minimumMilliseconds) - timeProvider.GetElapsedTime(started);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, timeProvider, cancellationToken);
        }
    }

    private ObjectResult InvalidCredentials() =>
        Problem(title: InvalidCredentialsMessage, detail: InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);

    /// <summary>
    /// 204: sessão atual encerrada e todas as outras revogadas. 500: a sessão atual foi encerrada (cookies apagados
    /// nesta resposta), mas não foi possível revogar as demais.
    /// </summary>
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Logout() =>
        await authService.LogoutAsync() == LogoutResult.AllSessionsRevoked
            ? NoContent()
            : Problem(title: SessionsNotRevokedTitle, detail: SessionsNotRevokedMessage,
                statusCode: StatusCodes.Status500InternalServerError);

    [HttpGet("me")]
    [ProducesResponseType<UserProfile>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Me([FromServices] ICurrentUser currentUser, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId)
        {
            return Unauthorized();
        }

        var profile = await authService.GetProfileAsync(userId, cancellationToken);
        return profile is null ? Unauthorized() : Ok(profile);
    }

    /// <summary>Gera o token antiforgery (e o cookie correspondente) para o usuário atual.</summary>
    [AllowAnonymous]
    [HttpGet("csrf")]
    [ProducesResponseType<CsrfTokenResponse>(StatusCodes.Status200OK)]
    public IActionResult Csrf([FromServices] IAntiforgery antiforgery)
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        return Ok(new CsrfTokenResponse(tokens.RequestToken!));
    }

    private IActionResult ValidationFailed(IReadOnlyDictionary<string, string[]> errors)
    {
        foreach (var (field, messages) in errors)
        {
            foreach (var message in messages)
            {
                ModelState.AddModelError(field, message);
            }
        }

        return ValidationProblem(ModelState);
    }

    private IActionResult ValidationFailed(ValidationResult validation)
    {
        foreach (var error in validation.Errors)
        {
            ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
        }

        return ValidationProblem(ModelState);
    }
}

public sealed record MessageResponse(string Message);

public sealed record CsrfTokenResponse(string Token);

public sealed record LoginCodeResponse(bool RequiresCode, string Message);
