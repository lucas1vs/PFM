using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PFM.Application.Auth;
using PFM.Infrastructure.Email.Outbox;
using PFM.Infrastructure.Persistence;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Cadastro, confirmação de e-mail, login em duas etapas e senha (troca e recuperação) com ASP.NET Core Identity.
/// <list type="bullet">
/// <item>Códigos de 6 dígitos gerados pelo provedor de e-mail do Identity (TOTP ligado ao SecurityStamp):
/// não há tabela de códigos. Códigos errados contam para o bloqueio (5 → 15 minutos).</item>
/// <item>Respostas genéricas: o cliente nunca sabe se o e-mail existe, se a senha estava errada
/// ou se a conta está bloqueada. O motivo real vai para o log.</item>
/// <item>E-mails vão para a Outbox (<see cref="EmailOutbox"/>), nunca direto para o SMTP: a requisição não espera o envio, e
/// o cadastro e a troca de senha são gravados junto com a mensagem.</item>
/// <item>Logs nunca contêm senha, código, token nem e-mail em texto puro: só o Id do usuário ou um hash do e-mail.</item>
/// </list>
/// </summary>
internal sealed class IdentityAuthService(
    AppUserManager userManager,
    SignInManager<AppUser> signInManager,
    EmailOutbox outbox,
    AppDbContext dbContext,
    EmailHasher emailHasher,
    CodeResendLimiter resendLimiter,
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
            Id = Guid.NewGuid(), // já definido aqui porque a mensagem da Outbox aponta para o usuário
            UserName = email,
            Email = email,
            DisplayName = AuthRules.NormalizeName(request.Name),
            // Política do projeto: todo usuário entra com código por e-mail.
            TwoFactorEnabled = true,
        };

        var result = await CreateWithConfirmationEmailAsync(user, request.Password);
        if (result.Succeeded)
        {
            logger.LogInformation("Usuário {UserId} cadastrado.", user.Id);
            resendLimiter.RecordSend(user.Id, AuthEmails.ConfirmationPurpose);
            return RegisterResult.Success;
        }

        if (result.Errors.Any(e => DuplicateErrorCodes.Contains(e.Code)))
        {
            // Mesmo resultado do sucesso, para não revelar que o e-mail já existe. Os e-mails ao dono passam pelo
            // limite por usuário (senão o cadastro repetido contornaria o limite do reenvio).
            var existing = await userManager.FindByEmailAsync(email);
            logger.LogInformation("Cadastro com e-mail já existente (hash {EmailHash}).", emailHasher.Hash(email));
            if (existing is not null)
            {
                var purpose = existing.EmailConfirmed ? AuthEmails.RegistrationAttemptPurpose : AuthEmails.ConfirmationPurpose;
                if (!resendLimiter.TryAcquireResend(existing.Id, purpose))
                {
                    logger.LogInformation("E-mail do cadastro repetido limitado para o usuário {UserId} ({Purpose}).", existing.Id, purpose);
                }
                else
                {
                    await outbox.EnqueueAsync(existing, purpose, cancellationToken);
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

    /// <summary>
    /// Cria o usuário e a mensagem de confirmação no MESMO <c>SaveChanges</c> (o do UserStore): não existe conta criada sem
    /// o e-mail registrado, nem e-mail de uma conta que não foi criada.
    /// </summary>
    private async Task<IdentityResult> CreateWithConfirmationEmailAsync(AppUser user, string password)
    {
        var confirmation = outbox.Add(user, AuthEmails.ConfirmationPurpose);
        try
        {
            var result = await userManager.CreateAsync(user, password);
            if (result.Succeeded)
            {
                outbox.NotifyCommitted();
            }
            else
            {
                outbox.Discard(confirmation);
            }

            return result;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            // Dois cadastros simultâneos com o mesmo e-mail: o índice único recusou este. É um cadastro repetido como outro
            // qualquer; sem isto, viraria 500 (revelando o e-mail) e o e-mail iria para o log dentro da exceção.
            dbContext.ChangeTracker.Clear();
            return IdentityResult.Failed(new IdentityErrorDescriber().DuplicateEmail(string.Empty));
        }
    }

    public async Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            logger.LogInformation("Confirmação recusada: e-mail não cadastrado (hash {EmailHash}).", emailHasher.Hash(email));
            return false;
        }

        if (user.EmailConfirmed || await userManager.IsLockedOutAsync(user))
        {
            logger.LogInformation("Confirmação recusada para o usuário {UserId}: já confirmado ou bloqueado.", user.Id);
            return false;
        }

        // Confirma e passa a exigir código no login no mesmo UPDATE (contas antigas não exigiam): não existe o estado
        // "e-mail confirmado, mas sem código no login". Ver AppUserManager.ConfirmEmailAndRequireCodeAsync.
        var result = await userManager.ConfirmEmailAndRequireCodeAsync(user, AuthRules.NormalizeCode(request.Code));
        if (!result.Succeeded)
        {
            if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
            {
                // Código errado conta para o bloqueio, como senha errada (impede tentar os 10^6 códigos).
                await RegisterFailedAttemptAsync(user);
                logger.LogInformation("Confirmação recusada: código inválido para o usuário {UserId}.", user.Id);
                return false;
            }

            // O código estava certo, mas a gravação não aconteceu (concorrência repetida ou bloqueio no meio do
            // caminho): não conta como tentativa errada.
            logger.LogWarning("Confirmação não gravada para o usuário {UserId}: {Errors}.", user.Id, ErrorCodes(result));
            return false;
        }

        var reset = await userManager.ResetAccessFailedCountAsync(user);
        if (!reset.Succeeded)
        {
            // O e-mail já está confirmado. Não zerar a contagem só deixa a conta mais restritiva.
            logger.LogWarning("Contagem de tentativas do usuário {UserId} não foi zerada após a confirmação: {Errors}.",
                user.Id, ErrorCodes(reset));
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
            logger.LogInformation("Reenvio de confirmação ignorado (hash {EmailHash}).", emailHasher.Hash(email));
            return;
        }

        if (!resendLimiter.TryAcquireResend(user.Id, AuthEmails.ConfirmationPurpose))
        {
            // A resposta continua neutra (202); o código enviado antes continua valendo.
            logger.LogInformation("Reenvio de confirmação limitado para o usuário {UserId}.", user.Id);
            return;
        }

        await outbox.EnqueueAsync(user, AuthEmails.ConfirmationPurpose, cancellationToken);
    }

    /// <summary>
    /// Só conta com e-mail confirmado recebe o token; nos outros casos nada sai, e só o log sabe. Conta bloqueada também pode
    /// pedir: recuperar a senha é a saída de quem foi bloqueado por tentativas de outra pessoa.
    /// </summary>
    public async Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);
        if (user is null || !user.EmailConfirmed)
        {
            logger.LogInformation("Recuperação de senha ignorada: sem conta confirmada (hash {EmailHash}).", emailHasher.Hash(email));
            return;
        }

        if (!resendLimiter.TryAcquireResend(user.Id, AuthEmails.PasswordResetPurpose))
        {
            logger.LogInformation("Recuperação de senha limitada para o usuário {UserId}.", user.Id);
            return;
        }

        await outbox.EnqueueAsync(user, AuthEmails.PasswordResetPurpose, cancellationToken);
        logger.LogInformation("Recuperação de senha pedida para o usuário {UserId}.", user.Id);
    }

    public async Task<PasswordUpdateResult> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);
        if (user is null)
        {
            logger.LogInformation("Recuperação de senha recusada: e-mail não cadastrado (hash {EmailHash}).", emailHasher.Hash(email));
            return PasswordUpdateResult.Refused;
        }

        return await UpdatePasswordAsync(user, nameof(ResetPasswordRequest.NewPassword),
            () => userManager.ResetPasswordAndUnlockAsync(user, request.Token.Trim(), request.NewPassword));
    }

    /// <summary>
    /// As outras sessões e todos os dispositivos confiáveis deixam de valer (SecurityStamp novo). A sessão atual continua: o
    /// cookie dela é emitido de novo com o stamp novo, na mesma resposta.
    /// </summary>
    public async Task<PasswordUpdateResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        var user = await userManager.GetUserAsync(signInManager.Context.User);
        if (user is null)
        {
            return PasswordUpdateResult.Refused;
        }

        var result = await UpdatePasswordAsync(user, nameof(ChangePasswordRequest.NewPassword),
            () => userManager.ChangePasswordIfNotLockedOutAsync(user, request.CurrentPassword, request.NewPassword));
        if (result.Status == PasswordUpdateStatus.Succeeded)
        {
            await signInManager.ForgetTwoFactorClientAsync();
            await signInManager.RefreshSignInAsync(user);
        }

        return result;
    }

    /// <summary>Grava a senha nova junto com o aviso ao dono (mesmo <c>SaveChanges</c>) e traduz o resultado do Identity.</summary>
    private async Task<PasswordUpdateResult> UpdatePasswordAsync(AppUser user, string passwordField, Func<Task<IdentityResult>> update)
    {
        var notice = outbox.Add(user, AuthEmails.PasswordChangedPurpose);
        var result = await update();
        if (result.Succeeded)
        {
            outbox.NotifyCommitted();
            logger.LogInformation("Senha do usuário {UserId} alterada; as outras sessões e os dispositivos confiáveis foram revogados.", user.Id);
            return PasswordUpdateResult.Succeeded;
        }

        outbox.Discard(notice);
        logger.LogInformation("Senha do usuário {UserId} não foi alterada: {Errors}.", user.Id, ErrorCodes(result));

        var codes = result.Errors.Select(e => e.Code).ToList();
        if (codes.Contains(nameof(IdentityErrorDescriber.PasswordMismatch)))
        {
            // Sessão roubada: errar a senha atual conta para o bloqueio, como no login.
            await RegisterFailedAttemptAsync(user);
            return PasswordUpdateResult.Refused;
        }

        if (codes.Contains(nameof(IdentityErrorDescriber.InvalidToken)) || codes.Contains(AppUserManager.LockedOutErrorCode))
        {
            return PasswordUpdateResult.Refused;
        }

        return AppUserManager.IsConcurrencyFailure(result)
            ? PasswordUpdateResult.Conflict
            : PasswordUpdateResult.Invalid(passwordField, result.Errors.Select(e => e.Description).ToArray());
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var email = AuthRules.NormalizeEmail(request.Email);
        var user = await userManager.FindByEmailAsync(email);

        if (user is null)
        {
            // Gasta um tempo semelhante ao de verificar uma senha, para não revelar pelo tempo de resposta.
            userManager.PasswordHasher.HashPassword(new AppUser(), request.Password);
            logger.LogInformation("Login recusado: e-mail não cadastrado (hash {EmailHash}).", emailHasher.Hash(email));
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
            await SendCodeAsync(user, AuthEmails.LoginCodePurpose, cancellationToken);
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

        if (!resendLimiter.TryAcquireResend(user.Id, AuthEmails.LoginCodePurpose))
        {
            // Resposta igual à de sucesso: o código enviado antes continua valendo.
            logger.LogInformation("Reenvio de código de acesso limitado para o usuário {UserId}.", user.Id);
            return true;
        }

        await outbox.EnqueueAsync(user, AuthEmails.LoginCodePurpose, cancellationToken);
        return true;
    }

    /// <summary>
    /// Troca o SecurityStamp antes de sair: todos os cookies já emitidos para este usuário
    /// (outras abas, outros dispositivos, um cookie copiado, dispositivos confiáveis) deixam de valer.
    /// A sessão atual é encerrada mesmo se a troca falhar; o resultado diz o que de fato aconteceu.
    /// </summary>
    public async Task<LogoutResult> LogoutAsync()
    {
        var result = await RevokeAllSessionsAsync();

        await signInManager.ForgetTwoFactorClientAsync();
        await signInManager.SignOutAsync();
        return result;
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
            await RegisterFailedAttemptAsync(user);
            logger.LogInformation("Login recusado: senha inválida para o usuário {UserId} (e-mail não confirmado).", user.Id);
            return LoginResult.Failed;
        }

        var reset = await userManager.ResetAccessFailedCountAsync(user);
        if (!reset.Succeeded)
        {
            // Mesma regra do SignInManager: sem zerar a contagem (ex.: bloqueio gravado em paralelo), não segue.
            logger.LogWarning("Login recusado: contagem de tentativas do usuário {UserId} não foi zerada: {Errors}.",
                user.Id, ErrorCodes(reset));
            return LoginResult.Failed;
        }

        await SendCodeAsync(user, AuthEmails.ConfirmationPurpose, cancellationToken);
        logger.LogInformation("Login recusado: e-mail do usuário {UserId} não confirmado; novo código enviado.", user.Id);
        return LoginResult.EmailNotConfirmed;
    }

    private async Task<LogoutResult> RevokeAllSessionsAsync()
    {
        var user = await userManager.GetUserAsync(signInManager.Context.User);
        if (user is null)
        {
            // O cookie é conferido com o banco a cada requisição: sem usuário, nenhuma sessão dele vale.
            logger.LogInformation("Logout sem usuário correspondente no banco; não há sessões a revogar.");
            return LogoutResult.AllSessionsRevoked;
        }

        IdentityResult result;
        try
        {
            result = await userManager.UpdateSecurityStampAsync(user);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Capturada aqui (e não no handler global) para a resposta ainda apagar os cookies desta sessão:
            // o handler global limpa os headers, inclusive os Set-Cookie do logout.
            logger.LogError("Logout do usuário {UserId}: falha ao trocar o SecurityStamp ({ErrorType}); só a sessão atual foi encerrada.",
                user.Id, ex.GetType().Name);
            return LogoutResult.CurrentSessionOnly;
        }

        if (!result.Succeeded)
        {
            logger.LogError("Logout do usuário {UserId}: SecurityStamp não foi trocado ({Errors}); só a sessão atual foi encerrada.",
                user.Id, ErrorCodes(result));
            return LogoutResult.CurrentSessionOnly;
        }

        logger.LogInformation("Usuário {UserId} saiu; todas as sessões foram revogadas.", user.Id);
        return LogoutResult.AllSessionsRevoked;
    }

    /// <summary>
    /// Conta uma tentativa errada (atômica, ver <see cref="AppUserManager.AccessFailedAsync"/>). A resposta ao cliente
    /// já é de falha; se a contagem não for gravada, o problema fica registrado no log.
    /// </summary>
    private async Task RegisterFailedAttemptAsync(AppUser user)
    {
        var result = await userManager.AccessFailedAsync(user);
        if (!result.Succeeded)
        {
            logger.LogError("Tentativa inválida do usuário {UserId} não foi contabilizada: {Errors}.", user.Id, ErrorCodes(result));
        }
    }

    private static string ErrorCodes(IdentityResult result) => string.Join(",", result.Errors.Select(e => e.Code));

    /// <summary>Registra o envio do código. Todo envio conta para o limite de reenvio (<see cref="CodeResendLimiter"/>).</summary>
    private async Task SendCodeAsync(AppUser user, string purpose, CancellationToken cancellationToken)
    {
        resendLimiter.RecordSend(user.Id, purpose);
        await outbox.EnqueueAsync(user, purpose, cancellationToken);
    }
}
