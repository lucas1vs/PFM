using FluentValidation;
using PFM.Application.FinancialSources;
using PFM.Application.Transactions;
using PFM.Domain.SavingsBoxes;

namespace PFM.Application.SavingsBoxes;

internal sealed class CreateSavingsBoxRequestValidator : AbstractValidator<CreateSavingsBoxRequest>
{
    public CreateSavingsBoxRequestValidator()
    {
        RuleFor(r => r.Name).ValidFinancialSourceName();
        RuleFor(r => r.Purpose).ValidPurpose();
        RuleFor(r => r.TargetAmount!.Value).ValidAmount(_ => false).OverridePropertyName("TargetAmount").When(r => r.TargetAmount is not null);
        RuleFor(r => r.LinkedSourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");

        // Zero é o mesmo que não informar: a caixinha nasce vazia, sem lançamento.
        RuleFor(r => r.InitialBalance!.Value).ValidAmount(_ => false).OverridePropertyName("InitialBalance")
            .When(r => r.InitialBalance is not null and not 0m);
        RuleFor(r => r.InitialBalanceSourceId)
            .Must((r, source) => source is not null || r.LinkedSourceId is not null || r.InitialBalanceOutsideSources == true)
            .WithMessage("Informe de que fonte sai o saldo inicial, ou initialBalanceOutsideSources se ele não está em nenhuma fonte.")
            .When(r => r.InitialBalance is > 0m);
        RuleFor(r => r.InitialBalanceSourceId)
            .Null().WithMessage("Envie a fonte do saldo inicial ou initialBalanceOutsideSources, não os dois.")
            .When(r => r.InitialBalanceOutsideSources == true);
        RuleFor(r => r.InitialBalanceSourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
    }
}

internal sealed class UpdateSavingsBoxRequestValidator : AbstractValidator<UpdateSavingsBoxRequest>
{
    public UpdateSavingsBoxRequestValidator()
    {
        RuleFor(r => r.Name).ValidFinancialSourceName().When(r => r.Name is not null);
        RuleFor(r => r.Purpose).ValidPurpose();
        RuleFor(r => r.TargetAmount!.Value).ValidAmount(_ => false).OverridePropertyName("TargetAmount").When(r => r.TargetAmount is not null);
        RuleFor(r => r.TargetAmount).Null().WithMessage("Envie a meta ou removeTarget, não os dois.").When(r => r.RemoveTarget == true);
        RuleFor(r => r.Deadline).Null().WithMessage("Envie o prazo ou removeDeadline, não os dois.").When(r => r.RemoveDeadline == true);
        RuleFor(r => r)
            .Must(r => r.Name is not null || r.Purpose is not null || r.TargetAmount is not null || r.RemoveTarget == true
                || r.Deadline is not null || r.RemoveDeadline == true)
            .WithMessage("Informe ao menos um campo para alterar.").OverridePropertyName("body");
    }
}

internal sealed class DepositRequestValidator : AbstractValidator<DepositRequest>
{
    public DepositRequestValidator()
    {
        RuleFor(r => r.Amount).NotNull().WithMessage("Valor é obrigatório.")
            .DependentRules(() => RuleFor(r => r.Amount!.Value).ValidAmount(_ => false));
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.Description).ValidDescription();
    }
}

internal sealed class WithdrawRequestValidator : AbstractValidator<WithdrawRequest>
{
    public WithdrawRequestValidator()
    {
        RuleFor(r => r.Amount!.Value).ValidAmount(_ => false).When(r => r.Amount is not null);
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.Description).ValidDescription();
    }
}

internal sealed class TransferToBoxRequestValidator : AbstractValidator<TransferToBoxRequest>
{
    public TransferToBoxRequestValidator()
    {
        RuleFor(r => r.DestinationBoxId).ValidId("Caixinha de destino é obrigatória.");
        RuleFor(r => r.Amount!.Value).ValidAmount(_ => false).When(r => r.Amount is not null);
        RuleFor(r => r.Description).ValidDescription();
    }
}

internal sealed class CreateRecurringDepositRequestValidator : AbstractValidator<CreateRecurringDepositRequest>
{
    public CreateRecurringDepositRequestValidator()
    {
        RuleFor(r => r.Amount).NotNull().WithMessage("Valor é obrigatório.")
            .DependentRules(() => RuleFor(r => r.Amount!.Value).ValidAmount(_ => false));
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.Description).ValidDescription();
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

internal sealed class SavingsMovementQueryValidator : AbstractValidator<SavingsMovementQuery>
{
    public SavingsMovementQueryValidator()
    {
        RuleFor(q => q.To).Must((q, to) => to >= q.From).WithMessage("O fim do período não pode ser anterior ao início.")
            .When(q => q.From is not null && q.To is not null);
        RuleFor(q => q.Page).GreaterThanOrEqualTo(1).WithMessage("A página começa em 1.");
        RuleFor(q => q.PageSize).InclusiveBetween(1, TransactionQuery.MaxPageSize)
            .WithMessage($"O tamanho da página deve ser de 1 a {TransactionQuery.MaxPageSize}.");
    }
}

internal static class SavingsBoxValidationRules
{
    public static IRuleBuilderOptions<T, string?> ValidPurpose<T>(this IRuleBuilderInitial<T, string?> rule) => rule
        .Must(text => (text?.Trim().Length ?? 0) <= SavingsBox.PurposeMaxLength)
        .WithMessage($"Finalidade deve ter no máximo {SavingsBox.PurposeMaxLength} caracteres.");
}
