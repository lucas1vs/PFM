using FluentValidation;

namespace PFM.Application.Dashboard;

internal sealed class DashboardOverviewQueryValidator : AbstractValidator<DashboardOverviewQuery>
{
    public DashboardOverviewQueryValidator()
    {
        RuleFor(q => q.Year)
            .NotNull().WithMessage("Informe o ano (year) junto com o mês, ou nenhum dos dois.").When(q => q.Month is not null, ApplyConditionTo.CurrentValidator)
            .InclusiveBetween(DashboardOverviewQuery.MinYear, DashboardOverviewQuery.MaxYear)
            .WithMessage($"O ano deve estar entre {DashboardOverviewQuery.MinYear} e {DashboardOverviewQuery.MaxYear}.");
        RuleFor(q => q.Month)
            .NotNull().WithMessage("Informe o mês (month) junto com o ano, ou nenhum dos dois.").When(q => q.Year is not null, ApplyConditionTo.CurrentValidator)
            .InclusiveBetween(1, 12).WithMessage("O mês deve estar entre 1 e 12.");
    }
}
