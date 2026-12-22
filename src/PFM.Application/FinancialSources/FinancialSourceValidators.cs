using FluentValidation;
using PFM.Application.Common;
using PFM.Domain.Accounts;

namespace PFM.Application.FinancialSources;

internal sealed class CreateFinancialSourceRequestValidator : AbstractValidator<CreateFinancialSourceRequest>
{
    public CreateFinancialSourceRequestValidator()
    {
        RuleFor(r => r.Name).ValidFinancialSourceName();

        RuleFor(r => r.Type)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Tipo é obrigatório.")
            .IsInEnum().WithMessage("Tipo inválido.")
            .NotEqual(FinancialSourceType.SavingsBox).WithMessage("Caixinha é criada na rota própria (/savings-boxes).");
    }
}

internal sealed class RenameFinancialSourceRequestValidator : AbstractValidator<RenameFinancialSourceRequest>
{
    public RenameFinancialSourceRequestValidator() => RuleFor(r => r.Name).ValidFinancialSourceName();
}

internal static class FinancialSourceValidationRules
{
    public static IRuleBuilderOptions<T, string?> ValidFinancialSourceName<T>(this IRuleBuilderInitial<T, string?> rule) => rule
        .Cascade(CascadeMode.Stop)
        .Must(name => NameRules.Normalize(name).Length > 0).WithMessage("Nome é obrigatório.")
        .Must(name => NameRules.Normalize(name).Length <= FinancialSource.NameMaxLength)
        .WithMessage($"Nome deve ter no máximo {FinancialSource.NameMaxLength} caracteres.");
}
