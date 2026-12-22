using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Domain.NetWorth;

/// <summary>Valores de patrimônio gravados numa data de geração (<see cref="Entity.CreatedAt"/>). Nunca mudam.</summary>
public abstract class NetWorthRecord : Entity, IUserOwned
{
    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public decimal GeneralMoney { get; private set; }

    public decimal Benefits { get; private set; }

    public decimal SavingsBoxes { get; private set; }

    public decimal CardCredits { get; private set; }

    public decimal TotalAssets { get; private set; }

    public decimal CreditCards { get; private set; }

    public decimal InstallmentPlans { get; private set; }

    public decimal OtherObligations { get; private set; }

    public decimal TotalLiabilities { get; private set; }

    public decimal NetWorth { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private protected NetWorthRecord()
    {
    }

    private protected NetWorthRecord(Guid userId, NetWorthTotals totals, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = Guard.NotEmpty(userId, "Usuário");
        GeneralMoney = totals.GeneralMoney;
        Benefits = totals.Benefits;
        SavingsBoxes = totals.SavingsBoxes;
        CardCredits = totals.CardCredits;
        TotalAssets = totals.TotalAssets;
        CreditCards = totals.CreditCards;
        InstallmentPlans = totals.InstallmentPlans;
        OtherObligations = totals.OtherObligations;
        TotalLiabilities = totals.TotalLiabilities;
        NetWorth = totals.NetWorth;
    }

    public NetWorthTotals Totals() => new(GeneralMoney, Benefits, SavingsBoxes, CardCredits, CreditCards, InstallmentPlans, OtherObligations);
}

/// <summary>
/// Fotografia do patrimônio no fim de um mês: uma por usuário e mês, gerada só por ação do usuário. É histórico, não saldo:
/// lançamento posterior não a altera. Quando um lançamento retroativo muda o que ela deveria mostrar, o usuário pede uma
/// <see cref="NetWorthCorrection"/>, e os valores originais continuam aqui.
/// </summary>
public sealed class NetWorthSnapshot : NetWorthRecord
{
    public const string MonthNotEndedMessage = "Só um mês que já terminou pode ter o patrimônio registrado.";
    public const string NoDataMessage = "Não há movimentações registradas até o fim desse mês.";
    public const string NothingToCorrectMessage = "Os valores do mês não mudaram: não há o que corrigir.";

    /// <summary>Dia 1º do mês de referência.</summary>
    public DateOnly Month { get; private set; }

    /// <summary>
    /// Quantas correções já houve. Também serve à concorrência: com o <c>rowversion</c>, duas simultâneas não passam.
    /// </summary>
    public int CorrectionCount { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private NetWorthSnapshot()
    {
    }

    private NetWorthSnapshot(Guid userId, DateOnly month, NetWorthTotals totals, DateTimeOffset createdAt)
        : base(userId, totals, createdAt) => Month = new DateOnly(month.Year, month.Month, 1);

    /// <param name="userId">Dono.</param>
    /// <param name="month">Qualquer dia do mês de referência.</param>
    /// <param name="totals">Patrimônio no último dia do mês; <c>null</c> se não havia nada registrado até lá.</param>
    /// <param name="today">Hoje, no fuso do usuário.</param>
    /// <param name="now">Momento da geração.</param>
    public static NetWorthSnapshot Take(Guid userId, DateOnly month, NetWorthTotals? totals, DateOnly today, DateTimeOffset now)
    {
        if (new DateOnly(month.Year, month.Month, 1).AddMonths(1) > today)
        {
            throw new DomainException(MonthNotEndedMessage);
        }

        return new NetWorthSnapshot(userId, month, totals ?? throw new DomainException(NoDataMessage), now);
    }

    /// <summary>Registra os valores recalculados, se forem diferentes dos que estão valendo.</summary>
    /// <param name="inForce">Os da última correção ou, sem nenhuma, os originais.</param>
    /// <param name="recalculated">Os de agora, para o mesmo mês.</param>
    /// <param name="reason">Motivo, opcional.</param>
    /// <param name="now">Momento da correção.</param>
    public NetWorthCorrection Correct(NetWorthTotals inForce, NetWorthTotals recalculated, string? reason, DateTimeOffset now)
    {
        if (inForce == recalculated)
        {
            throw new DomainException(NothingToCorrectMessage);
        }

        var correction = new NetWorthCorrection(this, CorrectionCount + 1, recalculated, EntryRules.Text(reason), now);
        CorrectionCount++;
        return correction;
    }
}

/// <summary>Correção de um <see cref="NetWorthSnapshot"/>: os valores recalculados, que passam a valer. Imutável.</summary>
public sealed class NetWorthCorrection : NetWorthRecord
{
    public const int ReasonMaxLength = Transaction.DescriptionMaxLength;

    public Guid SnapshotId { get; private set; }

    /// <summary>1, 2, 3... A maior é a que vale.</summary>
    public int Number { get; private set; }

    public string? Reason { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private NetWorthCorrection()
    {
    }

    internal NetWorthCorrection(NetWorthSnapshot snapshot, int number, NetWorthTotals totals, string? reason, DateTimeOffset createdAt)
        : base(snapshot.UserId, totals, createdAt)
    {
        SnapshotId = snapshot.Id;
        Number = number;
        Reason = reason;
    }
}
