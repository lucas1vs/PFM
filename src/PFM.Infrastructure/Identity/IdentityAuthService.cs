using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PFM.Application.Auth;
using PFM.Application.Common.Email;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Cadastro, confirmação de e-mail e login em duas etapas com ASP.NET Core Identity.
/// <list type="bullet">
/// <item>Códigos de 6 dígitos gerados pelo provedor de e-mail do Identity (TOTP ligado ao SecurityStamp):
/// não há tabela de códigos. Códigos errados contam para o bloqueio (5 → 15 minutos).</item>
/// <item>Respostas genéricas: o cliente nunca sabe se o e-mail existe, se a senha estava errada
/// ou se a conta está bloqueada. O motivo real vai para o log.</item>
/// <item>Logs nunca contêm senha, código nem e-mail em texto puro: só o Id do usuário ou um hash do e-mail.</item>
/// </list>
/// </summary>
internal sealed class IdentityAuthService(
    UserManager<AppUser> userManager,
    SignInManager<AppUser> signInManager,
    IEmailSender emailSender,
    ILogger<IdentityAuthService> logger) : IAuthService
{
    private static readonly string CodeProvider = TokenOptions.DefaultEmailProvider;

    private static readonly HashSet<string> DuplicateErrorCodes =
    [
        nameof(IdentityErrorDescriber.DuplicateEmail),
        nameof(IdentityErrorDescriber.DuplicateUserName),
    ];

    public async Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = AuthRules.NormalizeName(request.Name),
            // Política do projeto: todo usuário entra com código por e-mail.
            TwoFactorEnabled = true,
        };

        var result = await userManager.CreateAsync(user, request.Password);
        if (result.Succeeded)
        {
            logger.LogInformation("Usuário {UserId} cadastrado.", user.Id);
            await SendConfirmationCodeAsync(user, cancellationToken);
            return RegisterResult.Success;
        }

        if (result.Errors.Any(e => DuplicateErrorCodes.Contains(e.Code)))
        {
            // Mesmo resultado do sucesso, para não revelar que o e-mail já existe. Também manda um e-mail
            // (como no cadastro novo), para o tempo de resposta não denunciar a diferença.
            var existing = await userManager.FindByEmailAsync(email);
            logger.LogInformation("Cadastro com e-mail já existente (hash {EmailHash}).", HashEmail(email));
            if (existing is not null)
            {
                if (existing.EmailConfirmed)
                {
                    await TrySendAsync(AuthEmails.RegistrationAttempt(existing.Email!, existing.DisplayName), existing.Id, cancellationToken);
                }
                else
                {
                    await SendConfirmationCodeAsync(existing, cancellationToken);
                }
            }

            return RegisterResult.Success;
        }

        var errors = result.Errors
            .GroupBy(e => e.Code.Contains("Password", StringComparison.Ordinal) ? nameof(RegisterRequest.Password)
                : e.Code.Contains("Email", StringComparison.Ordinal) || e.Code.Contains("UserName", StringComparison.Ordinal) ? nameof(RegisterRequest.Email)
                : string.Empty)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());

        return RegisterResult.Invalid(errors);
    }

    public async Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            logger.LogInformation("Confirmação recusada: e-mail não cadastrado (hash {EmailHash}).", HashEmail(email));
            return false;
        }

        if (user.EmailConfirmed || await userManager.IsLockedOutAsync(user))
        {
            logger.LogInformation("Confirmação recusada para o usuário {UserId}: já confirmado ou bloqueado.", user.Id);
            return false;
        }

        var result = await userManager.ConfirmEmailAsync(user, AuthRules.NormalizeCode(request.Code));
        if (!result.Succeeded)
        {
            // Código errado conta para o bloqueio, como senha errada (impede tentar os 10^6 códigos).
            await userManager.AccessFailedAsync(user);
            logger.LogInformation("Confirmação recusada: código inválido para o usuário {UserId}.", user.Id);
            return false;
        }

        await userManager.ResetAccessFailedCountAsync(user);
        if (!user.TwoFactorEnabled)
        {
            // Contas criadas antes do código por e-mail passam a exigi-lo a partir daqui.
            await userManager.SetTwoFactorEnabledAsync(user, true);
        }

        logger.LogInformation("E-mail do usuário {UserId} confirmado.", user.Id);
        return true;
    }

    public async Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);
        if (user is null || user.EmailConfirmed || await userManager.IsLockedOutAsync(user))
        {
            logger.LogInformation("Reenvio de confirmação ignorado (hash {EmailHash}).", HashEmail(email));
            return;
        }

        await SendConfirmationCodeAsync(user, cancellationToken);
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);

        if (user is null)
        {
            // Gasta um tempo semelhante ao de verificar uma senha, para não revelar pelo tempo de resposta.
            userManager.PasswordHasher.HashPassword(new AppUser(), request.Password);
            logger.LogInformation("Login recusado: e-mail não cadastrado (hash {EmailHash}).", HashEmail(email));
            return LoginResult.Failed;
        }

        var result = await signInManager.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);

        if (result.Succeeded)
        {
            // Só acontece com dispositivo confiável (cookie de "confiar neste dispositivo" válido).
            logger.LogInformation("Usuário {UserId} entrou (dispositivo confiável).", user.Id);
            return LoginResult.Succeeded;
        }

        if (result.RequiresTwoFactor)
        {
            await SendLoginCodeAsync(user, cancellationToken);
            logger.LogInformation("Senha correta para o usuário {UserId}; código de acesso enviado.", user.Id);
            return LoginResult.RequiresCode;
        }

        if (result.IsLockedOut)
        {
            logger.LogWarning("Login recusado: usuário {UserId} bloqueado por tentativas inválidas.", user.Id);
            return LoginResult.Failed;
        }

        if (result.IsNotAllowed)
        {
            return await HandleNotAllowedAsync(user, request.Password, cancellationToken);
        }

        logger.LogInformation("Login recusado: senha inválida para o usuário {UserId}.", user.Id);
        return LoginResult.Failed;
    }

    public async Task<bool> VerifyLoginAsync(VerifyLoginRequest request, CancellationToken cancellationToken = default)
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null)
        {
            logger.LogInformation("Verificação de código recusada: não há login pendente.");
            return false;
        }

        var result = await signInManager.TwoFactorSignInAsync(
            CodeProvider, AuthRules.NormalizeCode(request.Code), isPersistent: false, rememberClient: request.RememberDevice);

        if (result.Succeeded)
        {
            logger.LogInformation("Usuário {UserId} entrou com código por e-mail (dispositivo confiável: {RememberDevice}).",
                user.Id, request.RememberDevice);
            return true;
        }

        if (result.IsLockedOut)
        {
            logger.LogWarning("Verificação de código recusada: usuário {UserId} bloqueado por tentativas inválidas.", user.Id);
        }
        else
        {
            logger.LogInformation("Verificação de código recusada: código inválido para o usuário {UserId}.", user.Id);
        }

        return false;
    }

    public async Task<bool> ResendLoginCodeAsync(CancellationToken cancellationToken = default)
    {
        var user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null || await userManager.IsLockedOutAsync(user))
        {
            logger.LogInformation("Reenvio de código de acesso recusado: sem login pendente ou conta bloqueada.");
            return false;
        }

        await SendLoginCodeAsync(user, cancellationToken);
        return true;
    }

    /// <summary>
    /// Troca o SecurityStamp antes de sair: todos os cookies já emitidos para este usuário
    /// (outras abas, outros dispositivos, um cookie copiado, dispositivos confiáveis) deixam de valer.
    /// </summary>
    public async Task LogoutAsync()
    {
        var user = await userManager.GetUserAsync(signInManager.Context.User);
        if (user is not null)
        {
            await userManager.UpdateSecurityStampAsync(user);
            logger.LogInformation("Usuário {UserId} saiu; todas as sessões foram revogadas.", user.Id);
        }

        await signInManager.ForgetTwoFactorClientAsync();
        await signInManager.SignOutAsync();
    }

    public async Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        return user is null ? null : new UserProfile(user.Id, user.Email ?? string.Empty, user.DisplayName);
    }

    /// <summary>
    /// O Identity recusa ANTES de conferir a senha quando o e-mail não está confirmado. Aqui a senha é conferida:
    /// só com a senha certa a resposta diz "confirme seu e-mail" (e um novo código é enviado); senão, falha genérica.
    /// </summary>
    private async Task<LoginResult> HandleNotAllowedAsync(AppUser user, string password, CancellationToken cancellationToken)
    {
        if (user.EmailConfirmed || await userManager.IsLockedOutAsync(user))
        {
            logger.LogWarning("Login recusado: usuário {UserId} não tem permissão para entrar ou está bloqueado.", user.Id);
            return LoginResult.Failed;
        }

        if (!await userManager.CheckPasswordAsync(user, password))
        {
            await userManager.AccessFailedAsync(user);
            logger.LogInformation("Login recusado: senha inválida para o usuário {UserId} (e-mail não confirmado).", user.Id);
            return LoginResult.Failed;
        }

        await userManager.ResetAccessFailedCountAsync(user);
        await SendConfirmationCodeAsync(user, cancellationToken);
        logger.LogInformation("Login recusado: e-mail do usuário {UserId} não confirmado; novo código enviado.", user.Id);
        return LoginResult.EmailNotConfirmed;
    }

    private async Task SendConfirmationCodeAsync(AppUser user, CancellationToken cancellationToken)
    {
        var code = await userManager.GenerateEmailConfirmationTokenAsync(user);
        await TrySendAsync(AuthEmails.Confirmation(user.Email!, user.DisplayName, code), user.Id, cancellationToken);
    }

    private async Task SendLoginCodeAsync(AppUser user, CancellationToken cancellationToken)
    {
        var code = await userManager.GenerateTwoFactorTokenAsync(user, CodeProvider);
        await TrySendAsync(AuthEmails.LoginCode(user.Email!, user.DisplayName, code), user.Id, cancellationToken);
    }

    /// <summary>
    /// Uma falha no envio não derruba a requisição nem muda a resposta (o usuário pode pedir reenvio);
    /// o erro vai para o log sem destinatário nem conteúdo.
    /// </summary>
    private async Task TrySendAsync(EmailMessage message, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            await emailSender.SendAsync(message, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("Falha ao enviar o e-mail '{Purpose}' ao usuário {UserId}: {ErrorType}.",
                message.Purpose, userId, ex.GetType().Name);
        }
    }

    /// <summary>Hash curto do e-mail normalizado, só para correlacionar eventos no log.</summary>
    private static string HashEmail(string email)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(email.ToUpperInvariant()));
        return Convert.ToHexString(bytes, 0, 8);
    }
}
