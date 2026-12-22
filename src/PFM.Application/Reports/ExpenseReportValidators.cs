using FluentValidation;
using PFM.Application.Common;

namespace PFM.Application.Reports;

internal sealed class ExpenseHistoryQueryValidator : AbstractValidator<ExpenseHistoryQuery>
{
    public ExpenseHistoryQueryValidator(TimeProvider timeProvider)
    {
        RuleFor(q => q.Months).InclusiveBetween(1, ExpenseHistoryQuery.MaxMonths)
            .WithMessage($"A quantidade de meses deve ser de 1 a {ExpenseHistoryQuery.MaxMonths}.");
        RuleFor(q => q.Months).Null().WithMessage("Informe months ou from e to, não os dois.")
            .When(q => q.From is not null || q.To is not null);
        RuleFor(q => q.Months).NotNull().WithMessage("Informe o período: months, ou from e to.")
            .When(q => q.From is null && q.To is null);
        this.ValidPeriod(q => (q.From, q.To), "From", "To", timeProvider);
        RuleFor(q => q.CategoryId).NotEqual(Guid.Empty).WithMessage("Categoria inválida.");
    }
}

internal sealed class ExpenseComparisonQueryValidator : AbstractValidator<ExpenseComparisonQuery>
{
    public ExpenseComparisonQueryValidator(TimeProvider timeProvider)
    {
        this.ValidPeriod(q => (q.From, q.To), "From", "To", timeProvider);
        this.ValidPeriod(q => (q.BaseFrom, q.BaseTo), "BaseFrom", "BaseTo", timeProvider);
    }
}

internal static class ReportPeriodRules
{
    private static readonly DateOnly MinMonth = new(1900, 1, 1);

    /// <summary>
    /// Os dois meses juntos ou nenhum, no formato AAAA-MM, em ordem, sem passar do mês atual (só há despesa realizada
    /// até hoje; sem <paramref name="timeProvider"/>, pode passar) e com no máximo <see cref="ExpenseHistoryQuery.MaxMonths"/> meses.
    /// </summary>
    public static void ValidPeriod<T>(
        this AbstractValidator<T> validator, Func<T, (string? From, string? To)> period, string fromName, string toName, TimeProvider? timeProvider) =>
        validator.RuleFor(q => q).Custom((query, context) =>
        {
            var (fromText, toText) = period(query);
            if (fromText is null && toText is null)
            {
                return;
            }

            var validFrom = ReportMonths.TryParse(fromText, out var from);
            var validTo = ReportMonths.TryParse(toText, out var to);
            if (!validFrom)
            {
                context.AddFailure(fromName, "Informe o mês inicial no formato AAAA-MM.");
            }

            if (!validTo)
            {
                context.AddFailure(toName, "Informe o mês final no formato AAAA-MM.");
            }

            if (!validFrom || !validTo)
            {
                return;
            }

            if (from < MinMonth)
            {
                context.AddFailure(fromName, $"O período não pode começar antes de {ReportMonths.Text(MinMonth)}.");
            }
            else if (to < from)
            {
                context.AddFailure(toName, "O mês final não pode ser anterior ao inicial.");
            }
            else if (timeProvider is not null && to > ReportMonths.Of(BrasiliaTime.Today(timeProvider)))
            {
                context.AddFailure(toName, "O período não pode passar do mês atual.");
            }
            else if (ReportMonths.Count(from, to) > ExpenseHistoryQuery.MaxMonths)
            {
                context.AddFailure(toName, $"O período deve ter no máximo {ExpenseHistoryQuery.MaxMonths} meses.");
            }
        });
}
