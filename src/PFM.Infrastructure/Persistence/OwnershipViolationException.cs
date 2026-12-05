namespace PFM.Infrastructure.Persistence;

/// <summary>
/// Tentativa de gravar (criar, alterar ou remover) um registro que não pertence ao usuário autenticado.
/// Nada é enviado ao banco quando esta exceção é lançada.
/// </summary>
public sealed class OwnershipViolationException(string message) : InvalidOperationException(message);
