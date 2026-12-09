using FluentValidation;
using PFM.Application.Common;
using PFM.Domain.Categories;

namespace PFM.Application.Categories;

internal sealed class CreateCategoryRequestValidator : AbstractValidator<CreateCategoryRequest>
{
    public CreateCategoryRequestValidator()
    {
        RuleFor(r => r.Name).ValidCategoryName();

        RuleFor(r => r.Kind)
            .NotNull().When(r => r.ParentId is null).WithMessage("Tipo é obrigatório.")
            .IsInEnum().WithMessage("Tipo inválido.");

        RuleFor(r => r.ParentId)
            .NotEqual(Guid.Empty).WithMessage("Categoria principal inválida.");
    }
}

internal sealed class RenameCategoryRequestValidator : AbstractValidator<RenameCategoryRequest>
{
    public RenameCategoryRequestValidator() => RuleFor(r => r.Name).ValidCategoryName();
}

internal static class CategoryValidationRules
{
    public static IRuleBuilderOptions<T, string?> ValidCategoryName<T>(this IRuleBuilderInitial<T, string?> rule) => rule
        .Cascade(CascadeMode.Stop)
        .Must(name => NameRules.Normalize(name).Length > 0).WithMessage("Nome é obrigatório.")
        .Must(name => NameRules.Normalize(name).Length <= Category.NameMaxLength)
        .WithMessage($"Nome deve ter no máximo {Category.NameMaxLength} caracteres.");
}
