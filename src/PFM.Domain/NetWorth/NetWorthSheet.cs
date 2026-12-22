using PFM.Domain.Accounts;

namespace PFM.Domain.NetWorth;

/// <summary>Um valor do patrimônio: fonte, caixinha, cartão ou compromisso. <c>SourceType</c> só nas fontes e caixinhas.</summary>
public sealed record NetWorthItem(Guid Id, string Name, decimal Amount, FinancialSourceType? SourceType = null);

/// <summary>
/// Patrimônio numa data: separa os valores em ativos e passivos, cada um em um grupo só, todos positivos.
/// <list type="bullet">
/// <item><b>Fonte com saldo positivo</b> é ativo: caixinha, benefício (VR, VA e VT) ou dinheiro de uso geral. Depósito em
/// caixinha é transferência, então o dinheiro já saiu da conta e não conta duas vezes.</item>
/// <item><b>Fonte com saldo negativo</b> é uma dívida (como o cheque especial): entra em outras obrigações.</item>
/// <item><b>Cartão:</b> o que ainda se deve nele, com as parcelas futuras. Crédito a favor do usuário é ativo, num grupo
/// próprio (<see cref="CardCredits"/>): não se mistura com o dinheiro das fontes nem abate a dívida de outro cartão.</item>
/// <item><b>Compromisso:</b> as parcelas em aberto.</item>
/// </list>
/// </summary>
public sealed class NetWorthSheet
{
    /// <param name="sources">Saldo de cada fonte e caixinha.</param>
    /// <param name="cards">Dívida de cada cartão (negativa = crédito).</param>
    /// <param name="plans">Restante de cada compromisso.</param>
    public NetWorthSheet(IEnumerable<NetWorthItem> sources, IEnumerable<NetWorthItem> cards, IEnumerable<NetWorthItem> plans)
    {
        var balances = sources.ToList();
        var debts = cards.ToList();
        var positive = balances.Where(s => s.Amount > 0m).ToLookup(GroupOf);

        GeneralMoney = [.. positive[AssetGroup.GeneralMoney]];
        Benefits = [.. positive[AssetGroup.Benefits]];
        SavingsBoxes = [.. positive[AssetGroup.SavingsBoxes]];
        CreditCards = [.. debts.Where(c => c.Amount > 0m)];
        InstallmentPlans = [.. plans.Where(p => p.Amount > 0m)];
        OtherObligations = Negated(balances);
        CardCredits = Negated(debts);
        Totals = new NetWorthTotals(
            Sum(GeneralMoney), Sum(Benefits), Sum(SavingsBoxes), Sum(CardCredits),
            Sum(CreditCards), Sum(InstallmentPlans), Sum(OtherObligations));
    }

    private enum AssetGroup
    {
        GeneralMoney,
        Benefits,
        SavingsBoxes,
    }

    public IReadOnlyList<NetWorthItem> GeneralMoney { get; }

    public IReadOnlyList<NetWorthItem> Benefits { get; }

    public IReadOnlyList<NetWorthItem> SavingsBoxes { get; }

    public IReadOnlyList<NetWorthItem> CreditCards { get; }

    public IReadOnlyList<NetWorthItem> InstallmentPlans { get; }

    public IReadOnlyList<NetWorthItem> OtherObligations { get; }

    /// <summary>Cartões com crédito a favor do usuário. Um cartão está aqui ou em <see cref="CreditCards"/>, nunca nos dois.</summary>
    public IReadOnlyList<NetWorthItem> CardCredits { get; }

    public NetWorthTotals Totals { get; }

    private static AssetGroup GroupOf(NetWorthItem source) => source.SourceType switch
    {
        FinancialSourceType.SavingsBox => AssetGroup.SavingsBoxes,
        FinancialSourceType type when FinancialSourceTypes.Benefits.Contains(type) => AssetGroup.Benefits,
        _ => AssetGroup.GeneralMoney,
    };

    private static List<NetWorthItem> Negated(IEnumerable<NetWorthItem> items) =>
        items.Where(i => i.Amount < 0m).Select(i => i with { Amount = -i.Amount }).ToList();

    private static decimal Sum(IEnumerable<NetWorthItem> items) => items.Sum(i => i.Amount);
}
