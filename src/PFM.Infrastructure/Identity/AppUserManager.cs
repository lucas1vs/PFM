using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Persistence;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// <see cref="UserManager{TUser}"/> do Identity com duas correções de concorrência. Fica no lugar do padrão
/// (<c>AddUserManager</c>), então vale também para as chamadas internas do <see cref="SignInManager{TUser}"/>
/// (senha e código errados no login).
/// <list type="bullet">
/// <item><see cref="AccessFailedAsync"/>: contagem de tentativas erradas e bloqueio num único UPDATE atômico no banco.
/// O padrão lê, soma 1 na memória e grava com controle de concorrência; requisições em paralelo perdiam
/// incrementos (só uma gravava), e o atacante ganhava tentativas além do limite.</item>
/// <item><see cref="UpdateSecurityStampAsync"/>: se o registro mudou no meio do caminho (ex.: tentativa errada
/// em paralelo), recarrega e tenta de novo, para o logout não deixar de revogar as sessões.</item>
/// </list>
/// </summary>
internal class AppUserManager(
    IUserStore<AppUser> store,
    IOptions<IdentityOptions> optionsAccessor,
    IPasswordHasher<AppUser> passwordHasher,
    IEnumerable<IUserValidator<AppUser>> userValidators,
    IEnumerable<IPasswordValidator<AppUser>> passwordValidators,
    ILookupNormalizer keyNormalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<AppUser>> logger,
    AppDbContext dbContext)
    : UserManager<AppUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators,
        keyNormalizer, errors, services, logger)
{
    /// <summary>Tentativas da troca do SecurityStamp quando o registro foi alterado por outra requisição.</summary>
    internal const int SecurityStampAttempts = 5;

    /// <summary>Gravações da confirmação de e-mail: a original e uma nova tentativa após falha por concorrência.</summary>
    internal const int ConfirmEmailAttempts = 2;

    /// <summary>Gravações da troca ou recuperação de senha: a original e as novas tentativas após falha por concorrência.</summary>
    internal const int PasswordUpdateAttempts = 3;

    /// <summary>Código de erro quando a conta está bloqueada (na confirmação do e-mail ou na troca de senha).</summary>
    internal const string LockedOutErrorCode = "UserLockedOut";

    /// <summary>
    /// Registra uma tentativa errada de forma atômica. Ao atingir o limite, bloqueia e zera a contagem no
    /// mesmo comando (mesma regra do Identity). Também troca o ConcurrencyStamp: uma gravação em andamento
    /// com dados antigos (ex.: zerar a contagem após uma senha certa) falha em vez de apagar o bloqueio.
    /// </summary>
    public override async Task<IdentityResult> AccessFailedAsync(AppUser user)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        var maxAttempts = Options.Lockout.MaxFailedAccessAttempts;
        // Mesmo relógio que o Identity usa para conferir o bloqueio.
        DateTimeOffset? lockoutEnd = DateTimeOffset.UtcNow.Add(Options.Lockout.DefaultLockoutTimeSpan);
        var concurrencyStamp = Guid.NewGuid().ToString();

        // No SQL Server, todas as expressões do SET usam os valores de ANTES do UPDATE, e a linha fica travada:
        // requisições simultâneas entram uma depois da outra, sem perder incremento.
        var updated = await dbContext.Users
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.LockoutEnd, u => u.AccessFailedCount + 1 >= maxAttempts ? lockoutEnd : u.LockoutEnd)
                .SetProperty(u => u.AccessFailedCount, u => u.AccessFailedCount + 1 >= maxAttempts ? 0 : u.AccessFailedCount + 1)
                .SetProperty(u => u.ConcurrencyStamp, concurrencyStamp),
                CancellationToken);

        if (updated == 0)
        {
            return IdentityResult.Failed(ErrorDescriber.DefaultError());
        }

        // O objeto em memória passa a refletir o banco (contagem, bloqueio e ConcurrencyStamp).
        if (!await ReloadAsync(user))
        {
            // A tentativa foi gravada; só o objeto em memória ficou desatualizado (quem chamou não o grava depois).
            Logger.LogWarning("Tentativa inválida do usuário {UserId} gravada, mas o usuário não pôde ser recarregado.", user.Id);
        }

        return IdentityResult.Success;
    }

    /// <summary>
    /// Confirma o e-mail com o código e, no MESMO UPDATE, passa a exigir código por e-mail no login (política do
    /// projeto; contas antigas não tinham). Nada é marcado no objeto antes de o código ser validado, e qualquer
    /// falha de gravação recarrega o usuário: o objeto rastreado nunca fica "confirmado" sem estar gravado.
    /// <para>
    /// Falha por concorrência (registro alterado por outra requisição): recarrega e tenta mais uma vez. Erros:
    /// <c>InvalidToken</c> (código errado: o único que conta como tentativa), <c>UserLockedOut</c> (bloqueado
    /// no meio do caminho) ou <c>ConcurrencyFailure</c> (as duas gravações perderam a corrida).
    /// </para>
    /// </summary>
    public virtual async Task<IdentityResult> ConfirmEmailAndRequireCodeAsync(AppUser user, string code)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        if (!await VerifyUserTokenAsync(user, Options.Tokens.EmailConfirmationTokenProvider, ConfirmEmailTokenPurpose, code))
        {
            return IdentityResult.Failed(ErrorDescriber.InvalidToken());
        }

        for (var attempt = 1; ; attempt++)
        {
            user.EmailConfirmed = true;
            user.TwoFactorEnabled = true;
            var result = await UpdateUserAsync(user);
            if (result.Succeeded)
            {
                return result;
            }

            // Desfaz as marcações em memória: o objeto volta a ser o que está no banco.
            if (!await ReloadAsync(user) || attempt == ConfirmEmailAttempts || !IsConcurrencyFailure(result))
            {
                return result;
            }

            if (user.EmailConfirmed)
            {
                // Outra requisição (com o mesmo código) confirmou primeiro: a confirmação já está gravada.
                return IdentityResult.Success;
            }

            if (await IsLockedOutAsync(user))
            {
                return IdentityResult.Failed(new IdentityError { Code = LockedOutErrorCode, Description = "Conta bloqueada." });
            }

            // O código é ligado ao SecurityStamp: confere de novo contra a versão atual do registro.
            if (!await VerifyUserTokenAsync(user, Options.Tokens.EmailConfirmationTokenProvider, ConfirmEmailTokenPurpose, code))
            {
                return IdentityResult.Failed(ErrorDescriber.InvalidToken());
            }
        }
    }

    /// <summary>
    /// Troca a senha com o token do e-mail e, no MESMO UPDATE, desbloqueia a conta e troca o SecurityStamp. O stamp novo
    /// invalida todas as sessões, os dispositivos confiáveis, os códigos já enviados e o próprio token (uso único).
    /// <para>
    /// Se o registro mudou no meio do caminho, recarrega e confere o token de novo: de duas requisições simultâneas com o
    /// mesmo token, só uma troca a senha. Token inválido: erro <c>InvalidToken</c>.
    /// </para>
    /// </summary>
    public virtual Task<IdentityResult> ResetPasswordAndUnlockAsync(AppUser user, string token, string newPassword) =>
        UpdatePasswordAsync(user, async () =>
        {
            user.LockoutEnd = null;
            return await ResetPasswordAsync(user, token, newPassword);
        });

    /// <summary>
    /// Troca a senha de quem está logado, conferindo a atual. No MESMO UPDATE troca o SecurityStamp (invalida sessões e
    /// dispositivos confiáveis) e zera as tentativas erradas. Erros: <c>PasswordMismatch</c> (senha atual errada) ou
    /// <c>UserLockedOut</c> (a conta está bloqueada, e a senha atual nem é conferida).
    /// </summary>
    public virtual Task<IdentityResult> ChangePasswordIfNotLockedOutAsync(AppUser user, string currentPassword, string newPassword) =>
        UpdatePasswordAsync(user, async () => await IsLockedOutAsync(user)
            ? IdentityResult.Failed(new IdentityError { Code = LockedOutErrorCode, Description = "Conta bloqueada." })
            : await ChangePasswordAsync(user, currentPassword, newPassword));

    /// <summary>
    /// Zera as tentativas erradas e roda <paramref name="update"/>, que confere a credencial e grava tudo de uma vez.
    /// Se nada foi gravado, o objeto volta a ser o que está no banco; por concorrência, tenta de novo sobre a versão atual.
    /// </summary>
    private async Task<IdentityResult> UpdatePasswordAsync(AppUser user, Func<Task<IdentityResult>> update)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);

        for (var attempt = 1; ; attempt++)
        {
            user.AccessFailedCount = 0;
            var result = await update();
            if (result.Succeeded || !await ReloadAsync(user) || attempt == PasswordUpdateAttempts || !IsConcurrencyFailure(result))
            {
                return result;
            }
        }
    }

    public override async Task<IdentityResult> UpdateSecurityStampAsync(AppUser user)
    {
        for (var attempt = 1; ; attempt++)
        {
            var result = await base.UpdateSecurityStampAsync(user);
            if (result.Succeeded || attempt == SecurityStampAttempts || !IsConcurrencyFailure(result))
            {
                return result;
            }

            // Descarta os dados antigos e tenta de novo sobre a versão atual do registro.
            if (!await ReloadAsync(user))
            {
                return result;
            }
        }
    }

    internal static bool IsConcurrencyFailure(IdentityResult result) =>
        result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure));

    /// <summary>
    /// Recarrega o usuário do banco. <c>false</c> se ele não existe mais ou não veio deste contexto
    /// (os usuários do Identity sempre vêm: FindBy*/GetUserAsync rastreiam a entidade).
    /// </summary>
    private async Task<bool> ReloadAsync(AppUser user)
    {
        var entry = dbContext.Entry(user);
        if (entry.State == EntityState.Detached)
        {
            return false;
        }

        await entry.ReloadAsync(CancellationToken);
        return entry.State != EntityState.Detached;
    }
}
