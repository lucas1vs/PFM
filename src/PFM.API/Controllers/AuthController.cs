using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using PFM.API.Auth;
using PFM.Application.Auth;
using PFM.Application.Common;

namespace PFM.API.Controllers;

/// <summary>
/// Cadastro, login e sessão por cookie. A regra fica no <see cref="IAuthService"/>; aqui só HTTP.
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
        "Cadastro recebido. Se o e-mail informado puder ser usado, você já pode entrar com ele.";

    [AllowAnonymous]
    [HttpPost("register")]
    [EnableRateLimiting(AuthenticationSetup.RegisterRateLimitPolicy)]
    [ProducesResponseType<MessageResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Register(
        RegisterRequest request,
        [FromServices] IValidator<RegisterRequest> validator,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return ValidationFailed(validation);
        }

        var result = await authService.RegisterAsync(request, cancellationToken);
        if (!result.Accepted)
        {
            foreach (var (field, messages) in result.Errors)
            {
                foreach (var message in messages)
                {
                    ModelState.AddModelError(field, message);
                }
            }

            return ValidationProblem(ModelState);
        }

        // Mesma resposta para e-mail novo ou já cadastrado; não faz login automático.
        return Accepted(new MessageResponse(RegisterAcceptedMessage));
    }

    [AllowAnonymous]
    [HttpPost("login")]
    [EnableRateLimiting(AuthenticationSetup.LoginRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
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

        var result = await authService.LoginAsync(request, cancellationToken);
        return result == LoginResult.Succeeded
            ? NoContent()
            : Problem(title: InvalidCredentialsMessage, detail: InvalidCredentialsMessage, statusCode: StatusCodes.Status401Unauthorized);
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await authService.LogoutAsync();
        return NoContent();
    }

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
