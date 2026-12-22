using FluentValidation;
using PFM.Application.Transactions;
using PFM.Domain.InstallmentPlans;

namespace PFM.Application.InstallmentPlans;

internal sealed class CreateInstallmentPlanRequestValidator : AbstractValidator<CreateInstallmentPlanRequest>
{
    public CreateInstallmentPlanRequestValidator()
    {
        RuleFor(r => r.Description).Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage("Descrição é obrigatória.");
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.TotalAmount).NotNull().WithMessage("Valor total é obrigatório.");
        RuleFor(r => r.TotalAmount!.Value).ValidAmount(allowNegative: _ => false).OverridePropertyName("TotalAmount").When(r => r.TotalAmount is not null);
        RuleFor(r => r.Installments).NotNull().WithMessage("Número de parcelas é obrigatório.")
            .InclusiveBetween(1, InstallmentPlan.MaxInstallments)
            .WithMessage($"O número de parcelas deve ser de 1 a {InstallmentPlan.MaxInstallments}.");
        RuleFor(r => r.FirstDueDate).NotNull().WithMessage("Data do primeiro vencimento é obrigatória.");
        RuleFor(r => r.CategoryId).ValidId("Categoria é obrigatória.");
        RuleFor(r => r.SourceId).ValidId("Fonte é obrigatória.");
        RuleFor(r => r.PaidInstallments).GreaterThanOrEqualTo(0).WithMessage("O número de parcelas já pagas não pode ser negativo.");
        RuleFor(r => r.PaidInstallments).LessThan(r => r.Installments)
            .WithMessage("As parcelas já pagas devem ser menos que o total de parcelas.")
            .When(r => r.PaidInstallments is not null && r.Installments is not null);
        RuleFor(r => r.Notes).ValidNotes();
    }
}

internal sealed class UpdateInstallmentPlanRequestValidator : AbstractValidator<UpdateInstallmentPlanRequest>
{
    public UpdateInstallmentPlanRequestValidator()
    {
        RuleFor(r => r.Description).Must(text => text is null || text.Trim().Length > 0).WithMessage("Descrição é obrigatória.");
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.Notes).ValidNotes();
        RuleFor(r => r.CategoryId).NotEqual(Guid.Empty).WithMessage("Categoria inválida.");
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r).Must(r => r.Description is not null || r.Notes is not null || r.CategoryId is not null || r.SourceId is not null)
            .WithMessage("Informe ao menos um campo para alterar.").OverridePropertyName("body");
    }
}

internal sealed class ChangeInstallmentsRequestValidator : AbstractValidator<ChangeInstallmentsRequest>
{
    public ChangeInstallmentsRequestValidator()
    {
        RuleFor(r => r.Installments).NotEmpty().WithMessage("Informe ao menos uma parcela.")
            .Must(items => items is null || items.Select(i => i?.Number).Distinct().Count() == items.Count)
            .WithMessage("Cada parcela só pode aparecer uma vez.");
        RuleForEach(r => r.Installments).NotNull().WithMessage("Parcela inválida.").ChildRules(item =>
        {
            item.RuleFor(i => i.Number).NotNull().WithMessage("Número da parcela é obrigatório.");
            item.RuleFor(i => i.Amount!.Value).ValidAmount(allowNegative: _ => false).When(i => i.Amount is not null);
            item.RuleFor(i => i.DueDate).NotNull().WithMessage("Informe o novo valor ou o novo vencimento.").When(i => i.Amount is null);
        });
    }
}

internal sealed class PayInstallmentRequestValidator : AbstractValidator<PayInstallmentRequest>
{
    public PayInstallmentRequestValidator()
    {
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.Description).ValidDescription();
    }
}

internal sealed class PayOffPlanRequestValidator : AbstractValidator<PayOffPlanRequest>
{
    public PayOffPlanRequestValidator()
    {
        RuleFor(r => r.Amount!.Value).ValidAmount(allowNegative: _ => false).When(r => r.Amount is not null);
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.Description).ValidDescription();
    }
}

internal static class InstallmentPlanValidationRules
{
    public static IRuleBuilderOptions<T, string?> ValidNotes<T>(this IRuleBuilderInitial<T, string?> rule) => rule
        .Must(text => (text?.Trim().Length ?? 0) <= InstallmentPlan.NotesMaxLength)
        .WithMessage($"Observações devem ter no máximo {InstallmentPlan.NotesMaxLength} caracteres.");
}
