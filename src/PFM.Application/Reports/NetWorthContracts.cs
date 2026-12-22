using PFM.Domain.NetWorth;

namespace PFM.Application.Reports;

/// <summary>Meses do histórico (<c>AAAA-MM</c>, inclusive), os dois obrigatórios.</summary>
public sealed record NetWorthHistoryQuery(string? From, string? To);

/// <summary>Mês já terminado (<c>AAAA-MM</c>).</summary>
public sealed record CreateNetWorthSnapshotRequest(string? Month);

public sealed record CorrectNetWorthSnapshotRequest(string? Reason);

/// <summary>Patrimônio na data.</summary>
public sealed record NetWorthResponse(DateOnly ReferenceDate, decimal NetWorth, NetWorthAssets Assets, NetWorthLiabilities Liabilities)
{
    internal static NetWorthResponse From(DateOnly date, NetWorthSheet sheet)
    {
        var totals = sheet.Totals;
        return new NetWorthResponse(
            date,
            totals.NetWorth,
            new NetWorthAssets(
                totals.TotalAssets,
                new NetWorthGroup(totals.GeneralMoney, sheet.GeneralMoney),
                new NetWorthGroup(totals.Benefits, sheet.Benefits),
                new NetWorthGroup(totals.SavingsBoxes, sheet.SavingsBoxes),
                new NetWorthGroup(totals.CardCredits, sheet.CardCredits)),
            new NetWorthLiabilities(
                totals.TotalLiabilities,
                new NetWorthGroup(totals.CreditCards, sheet.CreditCards),
                new NetWorthGroup(totals.InstallmentPlans, sheet.InstallmentPlans),
                new NetWorthGroup(totals.OtherObligations, sheet.OtherObligations)));
    }
}

/// <summary><c>CardCredits</c>: crédito a favor do usuário, cartão a cartão.</summary>
public sealed record NetWorthAssets(
    decimal Total, NetWorthGroup GeneralMoney, NetWorthGroup Benefits, NetWorthGroup SavingsBoxes, NetWorthGroup CardCredits);

/// <summary><c>OtherObligations</c>: fontes com saldo negativo.</summary>
public sealed record NetWorthLiabilities(decimal Total, NetWorthGroup CreditCards, NetWorthGroup InstallmentPlans, NetWorthGroup OtherObligations);

/// <summary>Total de um grupo e o que o compõe, em ordem de nome. Item zerado não aparece.</summary>
public sealed record NetWorthGroup(decimal Total, IReadOnlyList<NetWorthItem> Items);

/// <summary>Totais gravados de um mês.</summary>
public sealed record NetWorthValues(
    decimal GeneralMoney, decimal Benefits, decimal SavingsBoxes, decimal CardCredits, decimal TotalAssets,
    decimal CreditCards, decimal InstallmentPlans, decimal OtherObligations, decimal TotalLiabilities,
    decimal NetWorth)
{
    internal static NetWorthValues From(NetWorthRecord record) => new(
        record.GeneralMoney, record.Benefits, record.SavingsBoxes, record.CardCredits, record.TotalAssets,
        record.CreditCards, record.InstallmentPlans, record.OtherObligations, record.TotalLiabilities,
        record.NetWorth);
}

/// <summary>
/// Patrimônio registrado no fim de um mês. <c>Values</c> são os que valem (os da última correção, se houver);
/// <c>Original</c>, os da geração, que nunca mudam.
/// </summary>
public sealed record NetWorthSnapshotResponse(
    Guid Id, string Month, DateOnly ReferenceDate, DateTimeOffset GeneratedAt, bool IsCorrected,
    NetWorthValues Values, NetWorthValues Original, IReadOnlyList<NetWorthCorrectionResponse> Corrections)
{
    /// <param name="snapshot">O registro.</param>
    /// <param name="corrections">As correções dele, em ordem.</param>
    internal static NetWorthSnapshotResponse From(NetWorthSnapshot snapshot, IReadOnlyList<NetWorthCorrection> corrections) => new(
        snapshot.Id,
        ReportMonths.Text(snapshot.Month),
        ReportMonths.LastDay(snapshot.Month),
        snapshot.CreatedAt,
        corrections.Count > 0,
        NetWorthValues.From(corrections.Count > 0 ? corrections[^1] : snapshot),
        NetWorthValues.From(snapshot),
        corrections.Select(c => new NetWorthCorrectionResponse(c.Number, c.CreatedAt, c.Reason, NetWorthValues.From(c))).ToList());
}

public sealed record NetWorthCorrectionResponse(int Number, DateTimeOffset CorrectedAt, string? Reason, NetWorthValues Values);

/// <summary>
/// Do penúltimo para o último mês registrado, que podem não ser seguidos. Com um registro só, não há anterior nem variação.
/// </summary>
public sealed record NetWorthEvolution(
    string Month, decimal NetWorth, string? PreviousMonth, decimal? PreviousNetWorth, ExpenseChange? Change);
