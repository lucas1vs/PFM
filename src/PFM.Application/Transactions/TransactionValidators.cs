using FluentValidation;
using PFM.Domain.Transactions;

namespace PFM.Application.Transactions;

internal sealed class CreateTransactionRequestValidator : AbstractValidator<CreateTransactionRequest>
{
    public CreateTransactionRequestValidator()
    {
        RuleFor(r => r.Type)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Tipo é obrigatório.")
            .IsInEnum().WithMessage("Tipo inválido.")
            .NotEqual(TransactionType.CardPayment).WithMessage("Pagamento de fatura é registrado na própria fatura do cartão.");

        RuleFor(r => r.Amount)
            .NotNull().WithMessage("Valor é obrigatório.")
            .DependentRules(() => RuleFor(r => r.Amount!.Value).ValidAmount(r => r.Type == TransactionType.Adjustment));

        RuleFor(r => r.Date).NotNull().WithMessage("Data é obrigatória.");
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.SourceId).ValidId("Fonte é obrigatória.");

        RuleFor(r => r.DestinationSourceId)
            .ValidId("Fonte de destino é obrigatória na transferência.").When(r => r.Type == TransactionType.Transfer);
        RuleFor(r => r.DestinationSourceId)
            .Null().WithMessage("Só transferência tem fonte de destino.").When(r => r.Type is not null and not TransactionType.Transfer);
        RuleFor(r => r.DestinationSourceId)
            .NotEqual(r => r.SourceId).WithMessage("A fonte de origem e a de destino devem ser diferentes.").When(r => r.DestinationSourceId is not null);

        RuleFor(r => r.CategoryId)
            .ValidId("Categoria é obrigatória.").When(r => r.Type is TransactionType.Income or TransactionType.Expense);
        RuleFor(r => r.CategoryId)
            .Null().WithMessage("Transferência e ajuste não têm categoria.").When(r => r.Type is TransactionType.Transfer or TransactionType.Adjustment);
    }
}

internal sealed class UpdateTransactionRequestValidator : AbstractValidator<UpdateTransactionRequest>
{
    public UpdateTransactionRequestValidator()
    {
        // O sinal do valor depende do tipo (ajuste pode ser negativo): conferido pelo domínio.
        RuleFor(r => r.Amount!.Value).ValidAmount(allowNegative: _ => true).When(r => r.Amount is not null);
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.SourceId).NotEqual(Guid.Empty).WithMessage("Fonte inválida.");
        RuleFor(r => r.DestinationSourceId).NotEqual(Guid.Empty).WithMessage("Fonte de destino inválida.");
        RuleFor(r => r.CategoryId).NotEqual(Guid.Empty).WithMessage("Categoria inválida.");
        RuleFor(r => r)
            .Must(r => r.Amount is not null || r.Date is not null || r.Description is not null
                || r.SourceId is not null || r.DestinationSourceId is not null || r.CategoryId is not null)
            .WithMessage("Informe ao menos um campo para alterar.").OverridePropertyName("body");
    }
}

internal sealed class ReverseTransactionRequestValidator : AbstractValidator<ReverseTransactionRequest>
{
    public ReverseTransactionRequestValidator() => RuleFor(r => r.Description).ValidDescription();
}

internal sealed class TransactionQueryValidator : AbstractValidator<TransactionQuery>
{
    public TransactionQueryValidator()
    {
        RuleFor(q => q.From).NotNull().WithMessage("Informe o início do período (from).");
        RuleFor(q => q.To).NotNull().WithMessage("Informe o fim do período (to).");
        RuleFor(q => q.To)
            .Must((q, to) => to >= q.From).WithMessage("O fim do período não pode ser anterior ao início.")
            .Must((q, to) => to!.Value.DayNumber - q.From!.Value.DayNumber < TransactionQuery.MaxPeriodDays)
            .WithMessage($"O período deve ter no máximo {TransactionQuery.MaxPeriodDays} dias.")
            .When(q => q.From is not null && q.To is not null);
        RuleFor(q => q.Page).GreaterThanOrEqualTo(1).WithMessage("A página começa em 1.");
        RuleFor(q => q.PageSize).InclusiveBetween(1, TransactionQuery.MaxPageSize)
            .WithMessage($"O tamanho da página deve ser de 1 a {TransactionQuery.MaxPageSize}.");
        RuleFor(q => q.Type).IsInEnum().WithMessage("Tipo inválido.");
        RuleFor(q => q.Status).IsInEnum().WithMessage("Situação inválida.");
    }
}

internal static class TransactionValidationRules
{
    /// <summary>Valor diferente de zero (positivo, salvo no ajuste), até o limite e com no máximo 2 casas.</summary>
    public static IRuleBuilderOptions<T, decimal> ValidAmount<T>(this IRuleBuilderInitial<T, decimal> rule, Func<T, bool> allowNegative) => rule
        .Cascade(CascadeMode.Stop)
        .Must((request, amount) => allowNegative(request) ? amount != 0m : amount > 0m)
        .WithMessage((request, _) => allowNegative(request) ? "O valor não pode ser zero." : "O valor deve ser maior que zero.")
        .Must(amount => amount <= Transaction.MaxAmount && amount >= -Transaction.MaxAmount).WithMessage(Transaction.AmountOutOfRangeMessage)
        .Must(amount => decimal.Round(amount, 2) == amount).WithMessage("O valor deve ter no máximo 2 casas decimais.")
        .OverridePropertyName("Amount");

    public static IRuleBuilderOptions<T, string?> ValidDescription<T>(this IRuleBuilderInitial<T, string?> rule) => rule
        .Must(text => (text?.Trim().Length ?? 0) <= Transaction.DescriptionMaxLength)
        .WithMessage($"Descrição deve ter no máximo {Transaction.DescriptionMaxLength} caracteres.");

    public static IRuleBuilderOptions<T, Guid?> ValidId<T>(this IRuleBuilderInitial<T, Guid?> rule, string requiredMessage) => rule
        .Must(id => id is Guid value && value != Guid.Empty).WithMessage(requiredMessage);
}
