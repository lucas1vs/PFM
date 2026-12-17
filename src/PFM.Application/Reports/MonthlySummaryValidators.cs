using FluentValidation;

namespace PFM.Application.Reports;

internal sealed class MonthlySummaryQueryValidator : AbstractValidator<MonthlySummaryQuery>
{
    public MonthlySummaryQueryValidator()
    {
        RuleFor(q => q.Year)
            .NotNull().WithMessage("Informe o ano (year).")
            .InclusiveBetween(MonthlySummaryService.MinYear, MonthlySummaryService.MaxYear)
            .WithMessage($"O ano deve estar entre {MonthlySummaryService.MinYear} e {MonthlySummaryService.MaxYear}.");
        RuleFor(q => q.Month)
            .NotNull().WithMessage("Informe o mês (month).")
            .InclusiveBetween(1, 12).WithMessage("O mês deve estar entre 1 e 12.");
    }
}
