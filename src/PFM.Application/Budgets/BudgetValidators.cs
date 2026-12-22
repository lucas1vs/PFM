using FluentValidation;
using PFM.Application.Transactions;

namespace PFM.Application.Budgets;

internal sealed class SetBudgetRequestValidator : AbstractValidator<SetBudgetRequest>
{
    public SetBudgetRequestValidator()
    {
        RuleFor(r => r.Items).NotNull().WithMessage("Informe os limites (items); uma lista vazia tira todos.")
            .Must(items => items is null || items.Select(i => i?.CategoryId).Distinct().Count() == items.Count)
            .WithMessage("Cada categoria só pode ter um limite no mês: percentual ou valor fixo.")
            .Must(items => items is null || items.All(i => i?.Percent is null or (> 0m and <= 100m)) is false
                || items.Sum(i => i?.Percent ?? 0m) <= 100m)
            .WithMessage("A soma dos percentuais não pode passar de 100%.");
        RuleForEach(r => r.Items).NotNull().WithMessage("Limite inválido.").ChildRules(item =>
        {
            item.RuleFor(i => i.CategoryId).ValidId("Categoria é obrigatória.");
            item.RuleFor(i => i).Must(i => i.Percent is null != i.Amount is null)
                .WithMessage("Informe o percentual ou o valor fixo, um dos dois.").OverridePropertyName("Percent");
            item.RuleFor(i => i.Percent).Must(p => p is null || (p > 0m && p <= 100m && decimal.Round(p.Value, 2) == p))
                .WithMessage("O percentual deve ser maior que 0 e até 100, com no máximo 2 casas decimais.");
            item.RuleFor(i => i.Amount!.Value).ValidAmount(allowNegative: _ => false).When(i => i.Amount is not null);
        });
    }
}
