using FluentValidation;
using PFM.Application.Transactions;
using PFM.Domain.Transactions;

namespace PFM.Application.Recurrences;

internal sealed class CreateRecurrenceRequestValidator : AbstractValidator<CreateRecurrenceRequest>
{
    public CreateRecurrenceRequestValidator()
    {
        RuleFor(r => r.Type)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Tipo é obrigatório.")
            .Must(type => type is TransactionType.Income or TransactionType.Expense).WithMessage("Recorrência só pode ser de receita ou despesa.");

        RuleFor(r => r.Amount)
            .NotNull().WithMessage("Valor é obrigatório.")
            .DependentRules(() => RuleFor(r => r.Amount!.Value).ValidAmount(_ => false));

        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.SourceId).ValidId("Fonte é obrigatória.");
        RuleFor(r => r.CategoryId).ValidId("Categoria é obrigatória.");
        RuleFor(r => r.Frequency)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Frequência é obrigatória.")
            .IsInEnum().WithMessage("Frequência inválida.");
        RuleFor(r => r.StartDate).NotNull().WithMessage("Data inicial é obrigatória.");
        RuleFor(r => r.EndDate)
            .Must((r, end) => end >= r.StartDate).WithMessage("A data final não pode ser anterior à data inicial.")
            .When(r => r.StartDate is not null && r.EndDate is not null);
    }
}

internal sealed class UpdateRecurrenceRequestValidator : AbstractValidator<UpdateRecurrenceRequest>
{
    public UpdateRecurrenceRequestValidator()
    {
        RuleFor(r => r.Amount!.Value).ValidAmount(_ => false).When(r => r.Amount is not null);
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.CategoryId).NotEqual(Guid.Empty).WithMessage("Categoria inválida.");
        RuleFor(r => r.Frequency).IsInEnum().WithMessage("Frequência inválida.");
        RuleFor(r => r.EndDate)
            .Null().WithMessage("Envie a data final ou removeEndDate, não os dois.")
            .When(r => r.RemoveEndDate == true);
        RuleFor(r => r)
            .Must(r => r.Amount is not null || r.Description is not null || r.SourceId is not null || r.CategoryId is not null
                || r.Frequency is not null || r.StartDate is not null || r.EndDate is not null || r.RemoveEndDate == true)
            .WithMessage("Informe ao menos um campo para alterar.").OverridePropertyName("body");
    }
}

internal sealed class SkipDateRequestValidator : AbstractValidator<SkipDateRequest>
{
    public SkipDateRequestValidator() => RuleFor(r => r.Date).NotNull().WithMessage("Data é obrigatória.");
}
