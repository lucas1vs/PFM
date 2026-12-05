namespace PFM.Application.Common;

/// <summary>
/// Usuário autenticado da requisição atual.
/// </summary>
public interface ICurrentUser
{
    /// <summary>
    /// Id do usuário autenticado, ou <c>null</c> quando não há usuário.
    /// Sem usuário, o filtro global do EF Core não retorna nenhum dado de usuário (falha fechado).
    /// </summary>
    Guid? UserId { get; }
}
