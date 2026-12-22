using FluentValidation;
using PFM.Domain.NetWorth;

namespace PFM.Application.Reports;

internal sealed class NetWorthHistoryQueryValidator : AbstractValidator<NetWorthHistoryQuery>
{
    public NetWorthHistoryQueryValidator()
    {
        RuleFor(q => q.From).NotNull().WithMessage("Informe o período: from e to.").When(q => q.To is null);

        // Pode passar do mês atual (ex.: o ano inteiro): só vem o que foi registrado.
        this.ValidPeriod(q => (q.From, q.To), "From", "To", timeProvider: null);
    }
}

internal sealed class CorrectNetWorthSnapshotRequestValidator : AbstractValidator<CorrectNetWorthSnapshotRequest>
{
    public CorrectNetWorthSnapshotRequestValidator() =>
        RuleFor(r => r.Reason).MaximumLength(NetWorthCorrection.ReasonMaxLength)
            .WithMessage($"O motivo deve ter no máximo {NetWorthCorrection.ReasonMaxLength} caracteres.");
}
