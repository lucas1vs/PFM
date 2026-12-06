using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using PFM.Application.Auth;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Cadastro e login com ASP.NET Core Identity.
/// <list type="bullet">
/// <item>Respostas genéricas: o cliente nunca sabe se o e-mail existe, se a senha estava errada
/// ou se a conta está bloqueada. O motivo real vai para o log.</item>
/// <item>Logs nunca contêm senha nem e-mail em texto puro: só o Id do usuário ou um hash do e-mail.</item>
/// </list>
/// </summary>
internal sealed class IdentityAuthService(
    UserManager<AppUser> userManager,
    SignInManager<AppUser> signInManager,
    ILogger<IdentityAuthService> logger) : IAuthService
{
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
        };

        var result = await userManager.CreateAsync(user, request.Password);
        if (result.Succeeded)
        {
            logger.LogInformation("Usuário {UserId} cadastrado.", user.Id);
            return RegisterResult.Success;
        }

        if (result.Errors.Any(e => DuplicateErrorCodes.Contains(e.Code)))
        {
            // Mesmo resultado do sucesso, para não revelar que o e-mail já existe.
            logger.LogInformation("Cadastro com e-mail já existente (hash {EmailHash}).", HashEmail(email));
            return RegisterResult.Success;
        }

        var errors = result.Errors
            .GroupBy(e => e.Code.Contains("Password", StringComparison.Ordinal) ? nameof(RegisterRequest.Password)
                : e.Code.Contains("Email", StringComparison.Ordinal) || e.Code.Contains("UserName", StringComparison.Ordinal) ? nameof(RegisterRequest.Email)
                : string.Empty)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());

        return RegisterResult.Invalid(errors);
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
            logger.LogInformation("Usuário {UserId} entrou.", user.Id);
            return LoginResult.Succeeded;
        }

        if (result.IsLockedOut)
        {
            logger.LogWarning("Login recusado: usuário {UserId} bloqueado por tentativas inválidas.", user.Id);
        }
        else if (result.IsNotAllowed)
        {
            logger.LogWarning("Login recusado: usuário {UserId} não tem permissão para entrar.", user.Id);
        }
        else
        {
            logger.LogInformation("Login recusado: senha inválida para o usuário {UserId}.", user.Id);
        }

        return LoginResult.Failed;
    }

    /// <summary>
    /// Troca o SecurityStamp antes de sair: todos os cookies já emitidos para este usuário
    /// (outras abas, outros dispositivos, um cookie copiado) deixam de valer na próxima validação.
    /// </summary>
    public async Task LogoutAsync()
    {
        var user = await userManager.GetUserAsync(signInManager.Context.User);
        if (user is not null)
        {
            await userManager.UpdateSecurityStampAsync(user);
            logger.LogInformation("Usuário {UserId} saiu; todas as sessões foram revogadas.", user.Id);
        }

        await signInManager.SignOutAsync();
    }

    public async Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await userManager.FindByIdAsync(userId.ToString());
        return user is null ? null : new UserProfile(user.Id, user.Email ?? string.Empty, user.DisplayName);
    }

    /// <summary>Hash curto do e-mail normalizado, só para correlacionar eventos no log.</summary>
    private static string HashEmail(string email)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(email.ToUpperInvariant()));
        return Convert.ToHexString(bytes, 0, 8);
    }
}
