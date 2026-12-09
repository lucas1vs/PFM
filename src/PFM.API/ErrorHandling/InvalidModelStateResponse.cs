using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace PFM.API.ErrorHandling;

/// <summary>
/// Resposta 400 automática do [ApiController] (antes da action rodar), em português e em problem+json.
/// Acontece quando o corpo não é JSON válido, um campo tem tipo errado ou um enum não existe; as mensagens
/// padrão do ASP.NET (em inglês, com detalhes do parser) não são devolvidas ao cliente.
/// As regras de negócio dos campos continuam no FluentValidation, com as mensagens próprias.
/// </summary>
internal static class InvalidModelStateResponse
{
    public const string Title = "Dados inválidos.";
    public const string InvalidBodyMessage = "O corpo da requisição está ausente ou não é um JSON válido.";
    public const string InvalidValueMessage = "Valor inválido.";

    /// <summary>Chave usada para erros do corpo inteiro (JSON malformado ou ausente).</summary>
    public const string BodyKey = "body";

    public static IActionResult Create(ActionContext context)
    {
        var bodyParameters = context.ActionDescriptor.Parameters
            .Where(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Body)
            .Select(parameter => parameter.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var translated = new ModelStateDictionary();
        foreach (var (key, entry) in context.ModelState)
        {
            if (entry.Errors.Count == 0)
            {
                continue;
            }

            var (field, message) = Translate(key, bodyParameters);
            if (translated[field]?.Errors.Any(error => error.ErrorMessage == message) != true)
            {
                translated.AddModelError(field, message);
            }
        }

        var problem = context.HttpContext.RequestServices.GetRequiredService<ProblemDetailsFactory>()
            .CreateValidationProblemDetails(context.HttpContext, translated, StatusCodes.Status400BadRequest, Title);

        return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
    }

    /// <summary>
    /// "$" ou "" (corpo inteiro) e o próprio parâmetro do corpo → "body"; "$.type" → "type"; outros (rota, query) → o nome.
    /// </summary>
    private static (string Field, string Message) Translate(string key, HashSet<string> bodyParameters)
    {
        var path = key.StartsWith('$') ? key.TrimStart('$').TrimStart('.') : key;

        return string.IsNullOrEmpty(path) || bodyParameters.Contains(path)
            ? (BodyKey, InvalidBodyMessage)
            : (path, InvalidValueMessage);
    }
}
