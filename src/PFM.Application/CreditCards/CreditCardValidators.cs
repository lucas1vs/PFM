using FluentValidation;
using PFM.Application.Common;
using PFM.Application.Transactions;
using PFM.Domain.CreditCards;

namespace PFM.Application.CreditCards;

internal sealed class CreateCreditCardRequestValidator : AbstractValidator<CreateCreditCardRequest>
{
    public CreateCreditCardRequestValidator()
    {
        RuleFor(r => r.Name).ValidCardName();
        RuleFor(r => r.Limit).NotNull().WithMessage("Limite é obrigatório.");
        RuleFor(r => r.Limit!.Value).ValidAmount(allowNegative: _ => false).OverridePropertyName("Limit").When(r => r.Limit is not null);
        RuleFor(r => r.ClosingDay).NotNull().WithMessage("Dia de fechamento é obrigatório.").ValidDay();
        RuleFor(r => r.DueDay).NotNull().WithMessage("Dia de vencimento é obrigatório.").ValidDay();
    }
}

internal sealed class UpdateCreditCardRequestValidator : AbstractValidator<UpdateCreditCardRequest>
{
    public UpdateCreditCardRequestValidator()
    {
        RuleFor(r => r.Name).ValidCardName().When(r => r.Name is not null);
        RuleFor(r => r.Limit!.Value).ValidAmount(allowNegative: _ => false).OverridePropertyName("Limit").When(r => r.Limit is not null);
        RuleFor(r => r.ClosingDay).ValidDay();
        RuleFor(r => r.DueDay).ValidDay();
        RuleFor(r => r)
            .Must(r => r.Name is not null || r.Limit is not null || r.ClosingDay is not null || r.DueDay is not null)
            .WithMessage("Informe ao menos um campo para alterar.").OverridePropertyName("body");
    }
}

internal sealed class CreateCardPurchaseRequestValidator : AbstractValidator<CreateCardPurchaseRequest>
{
    public CreateCardPurchaseRequestValidator()
    {
        RuleFor(r => r.Description).Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage("Descrição é obrigatória.");
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.TotalAmount).NotNull().WithMessage("Valor é obrigatório.");
        RuleFor(r => r.TotalAmount!.Value).ValidAmount(allowNegative: _ => false).OverridePropertyName("TotalAmount").When(r => r.TotalAmount is not null);
        RuleFor(r => r.Date).NotNull().WithMessage("Data é obrigatória.");
        RuleFor(r => r.CategoryId).ValidId("Categoria é obrigatória.");
        RuleFor(r => r.Installments).InclusiveBetween(1, CardPurchase.MaxInstallments)
            .WithMessage($"O número de parcelas deve ser de 1 a {CardPurchase.MaxInstallments}.");
    }
}

internal sealed class UpdateCardPurchaseRequestValidator : AbstractValidator<UpdateCardPurchaseRequest>
{
    public UpdateCardPurchaseRequestValidator()
    {
        RuleFor(r => r.Description).Must(text => text is null || text.Trim().Length > 0).WithMessage("Descrição é obrigatória.");
        RuleFor(r => r.Description).ValidDescription();
        RuleFor(r => r.CategoryId).NotEqual(Guid.Empty).WithMessage("Categoria inválida.");
        RuleFor(r => r).Must(r => r.Description is not null || r.CategoryId is not null)
            .WithMessage("Informe ao menos um campo para alterar.").OverridePropertyName("body");
    }
}

internal sealed class RefundCardPurchaseRequestValidator : AbstractValidator<RefundCardPurchaseRequest>
{
    public RefundCardPurchaseRequestValidator()
    {
        RuleFor(r => r.Amount!.Value).ValidAmount(allowNegative: _ => false).When(r => r.Amount is not null);
        RuleFor(r => r.Description).ValidDescription();
    }
}

internal sealed class PayCardInvoiceRequestValidator : AbstractValidator<PayCardInvoiceRequest>
{
    public PayCardInvoiceRequestValidator()
    {
        RuleFor(r => r.SourceId).ValidId("Fonte é obrigatória.");
        RuleFor(r => r.Amount).NotNull().WithMessage("Valor é obrigatório.");
        RuleFor(r => r.Amount!.Value).ValidAmount(allowNegative: _ => false).When(r => r.Amount is not null);
        RuleFor(r => r.Description).ValidDescription();
    }
}

/// <summary>As mesmas regras de período e página da listagem de lançamentos.</summary>
internal sealed class CardPurchaseQueryValidator : AbstractValidator<CardPurchaseQuery>
{
    public CardPurchaseQueryValidator(IValidator<TransactionQuery> transactionQueryValidator) =>
        RuleFor(q => q).Custom((query, context) =>
        {
            var result = transactionQueryValidator.Validate(new TransactionQuery(
                query.From, query.To, SourceId: null, CategoryId: null, Type: null, Status: null, query.Page, query.PageSize));
            foreach (var error in result.Errors)
            {
                context.AddFailure(error);
            }
        });
}

internal static class CreditCardValidationRules
{
    public static IRuleBuilderOptions<T, string?> ValidCardName<T>(this IRuleBuilderInitial<T, string?> rule) => rule
        .Cascade(CascadeMode.Stop)
        .Must(name => NameRules.Normalize(name).Length > 0).WithMessage("Nome é obrigatório.")
        .Must(name => NameRules.Normalize(name).Length <= CreditCard.NameMaxLength)
        .WithMessage($"Nome deve ter no máximo {CreditCard.NameMaxLength} caracteres.");

    public static IRuleBuilderOptions<T, int?> ValidDay<T>(this IRuleBuilder<T, int?> rule) => rule
        .InclusiveBetween(1, 31).WithMessage("O dia deve ser de 1 a 31.");
}
