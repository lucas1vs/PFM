namespace PFM.Application.Common.Errors;

/// <summary>
/// O registro não existe ou não é visível ao usuário (de outro usuário). Vira 404, sem revelar qual dos dois.
/// </summary>
public sealed class NotFoundException(string message = NotFoundException.DefaultMessage) : Exception(message)
{
    public const string DefaultMessage = "Registro não encontrado.";
}

/// <summary>Operação que o usuário não pode fazer sobre um registro visível (ex.: alterar uma categoria global). Vira 403.</summary>
public sealed class ForbiddenOperationException(string message) : Exception(message);

/// <summary>Já existe outro registro visível com o mesmo nome (checagem prévia dos casos de uso). Vira 409.</summary>
public sealed class DuplicateNameException(string message) : Exception(message);
