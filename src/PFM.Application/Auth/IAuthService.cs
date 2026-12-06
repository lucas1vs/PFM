namespace PFM.Application.Auth;

/// <summary>
/// Cadastro, login e sessão do usuário. Implementado no Infrastructure com ASP.NET Core Identity.
/// </summary>
public interface IAuthService
{
    Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);

    /// <summary>Em caso de sucesso, a sessão (cookie) é emitida na resposta atual.</summary>
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);

    Task LogoutAsync();

    Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default);
}
