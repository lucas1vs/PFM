namespace PFM.Application.Auth;

/// <summary>
/// Cadastro, confirmação de e-mail, login em duas etapas (senha + código por e-mail) e sessão do usuário.
/// Implementado no Infrastructure com ASP.NET Core Identity.
/// </summary>
public interface IAuthService
{
    /// <summary>Cria a conta e envia o código de confirmação de e-mail. Não faz login.</summary>
    Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);

    /// <summary>Confirma o e-mail. <c>false</c> para qualquer falha (código errado/expirado, e-mail inexistente...).</summary>
    Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default);

    /// <summary>Envia um novo código de confirmação, se fizer sentido. Nunca revela se o e-mail existe.</summary>
    Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Primeira etapa: confere a senha. Com a senha certa, envia o código por e-mail e deixa o login pendente,
    /// a menos que o dispositivo seja confiável (aí a sessão já é criada na resposta atual).
    /// </summary>
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);

    /// <summary>Segunda etapa: confere o código do login pendente e cria a sessão (cookie) na resposta atual.</summary>
    Task<bool> VerifyLoginAsync(VerifyLoginRequest request, CancellationToken cancellationToken = default);

    /// <summary>Reenvia o código do login pendente. <c>false</c> se não houver login pendente.</summary>
    Task<bool> ResendLoginCodeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Encerra a sessão atual (sempre) e tenta revogar todas as sessões e dispositivos confiáveis do usuário.
    /// O resultado diz se a revogação de fato aconteceu.
    /// </summary>
    Task<LogoutResult> LogoutAsync();

    Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default);
}
