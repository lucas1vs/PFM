namespace PFM.Application.Auth;

/// <summary>Cadastro: nome de exibição, e-mail (login) e senha.</summary>
public sealed record RegisterRequest(string Name, string Email, string Password);

/// <summary>Login por e-mail e senha.</summary>
public sealed record LoginRequest(string Email, string Password);

/// <summary>Dados do usuário autenticado. O nome é usado para chamar o usuário; nunca o e-mail.</summary>
public sealed record UserProfile(Guid Id, string Email, string Name);

/// <summary>
/// Resultado do cadastro. E-mail já cadastrado também resulta em <see cref="Accepted"/>,
/// para não revelar quais e-mails existem.
/// </summary>
public sealed record RegisterResult(bool Accepted, IReadOnlyDictionary<string, string[]> Errors)
{
    public static RegisterResult Success { get; } = new(true, new Dictionary<string, string[]>());

    public static RegisterResult Invalid(IReadOnlyDictionary<string, string[]> errors) => new(false, errors);
}

/// <summary>
/// Resultado do login. O motivo real de uma falha (e-mail inexistente, senha errada, conta bloqueada)
/// só vai para o log, nunca para o cliente.
/// </summary>
public enum LoginResult
{
    /// <summary>Sessão criada direto (dispositivo marcado como confiável).</summary>
    Succeeded,

    /// <summary>Senha certa: código enviado por e-mail; a sessão só é criada em /login/verify.</summary>
    RequiresCode,

    /// <summary>Senha certa, mas o e-mail ainda não foi confirmado: um novo código de confirmação foi enviado.</summary>
    EmailNotConfirmed,

    /// <summary>Falha genérica.</summary>
    Failed,
}

/// <summary>Confirmação do e-mail com o código de 6 dígitos recebido no cadastro.</summary>
public sealed record ConfirmEmailRequest(string Email, string Code);

/// <summary>Pedido de novo código de confirmação de e-mail.</summary>
public sealed record ResendConfirmationRequest(string Email);

/// <summary>Segunda etapa do login: código de 6 dígitos e se este dispositivo passa a ser confiável por 30 dias.</summary>
public sealed record VerifyLoginRequest(string Code, bool RememberDevice);

/// <summary>Resultado do logout. A sessão atual é encerrada nos dois casos.</summary>
public enum LogoutResult
{
    /// <summary>SecurityStamp trocado: todas as sessões e dispositivos confiáveis do usuário deixaram de valer.</summary>
    AllSessionsRevoked,

    /// <summary>
    /// Só a sessão atual foi encerrada: a troca do SecurityStamp falhou, e sessões em outros dispositivos
    /// podem continuar ativas.
    /// </summary>
    CurrentSessionOnly,
}
