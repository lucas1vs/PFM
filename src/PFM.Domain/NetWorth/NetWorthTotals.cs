namespace PFM.Domain.NetWorth;

/// <summary>Totais do patrimônio por grupo. Os consolidados são sempre a soma dos grupos: resumo e detalhe não divergem.</summary>
public sealed record NetWorthTotals(
    decimal GeneralMoney, decimal Benefits, decimal SavingsBoxes, decimal CardCredits,
    decimal CreditCards, decimal InstallmentPlans, decimal OtherObligations)
{
    public decimal TotalAssets => GeneralMoney + Benefits + SavingsBoxes + CardCredits;

    public decimal TotalLiabilities => CreditCards + InstallmentPlans + OtherObligations;

    public decimal NetWorth => TotalAssets - TotalLiabilities;
}
