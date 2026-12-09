using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace PFM.API.ModelBinding;

/// <summary>
/// Enums na query string e na rota só pelo nome (<c>?kind=Expense</c>, sem diferenciar maiúsculas), como no JSON.
/// O binder padrão do ASP.NET aceita número (<c>?kind=2</c>) e combinações (<c>?kind=1,2</c>); aqui viram erro
/// de modelo, e a resposta é o 400 padrão da API (<see cref="ErrorHandling.InvalidModelStateResponse"/>).
/// O corpo JSON não passa por aqui: lá vale o JsonStringEnumConverter.
/// </summary>
internal sealed class TextEnumModelBinder(Type enumType) : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        var value = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (value == ValueProviderResult.None)
        {
            return Task.CompletedTask;
        }

        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, value);
        var text = value.FirstValue?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return Task.CompletedTask;
        }

        if (IsName(text) && Enum.TryParse(enumType, text, ignoreCase: true, out var parsed) && Enum.IsDefined(enumType, parsed))
        {
            bindingContext.Result = ModelBindingResult.Success(parsed);
        }
        else
        {
            bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, ErrorHandling.InvalidModelStateResponse.InvalidValueMessage);
            bindingContext.Result = ModelBindingResult.Failed();
        }

        return Task.CompletedTask;
    }

    /// <summary>Só letras, dígitos e "_", começando por letra: recusa "2", "-1" e "Income,Expense".</summary>
    private static bool IsName(string text) =>
        char.IsLetter(text[0]) && text.All(c => char.IsLetterOrDigit(c) || c == '_');
}

/// <summary>Usa o <see cref="TextEnumModelBinder"/> para todo enum (ou enum anulável) que não venha do corpo.</summary>
internal sealed class TextEnumModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        var type = context.Metadata.UnderlyingOrModelType;
        return type.IsEnum && context.BindingInfo.BindingSource != BindingSource.Body ? new TextEnumModelBinder(type) : null;
    }
}
