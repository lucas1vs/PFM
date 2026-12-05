namespace PFM.Domain.Common;

/// <summary>
/// Entidade que pertence a um usuário. <c>null</c> indica um registro global do sistema
/// (por exemplo, categorias globais), que não pertence a nenhum usuário.
/// </summary>
public interface IUserOwned
{
    Guid? UserId { get; }
}
