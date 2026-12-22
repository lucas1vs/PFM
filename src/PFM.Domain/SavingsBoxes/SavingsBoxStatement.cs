using PFM.Domain.Accounts;
using PFM.Domain.Common;

namespace PFM.Domain.SavingsBoxes;

/// <summary>Quanto o saldo mudou num dia, somando os lançamentos confirmados dele.</summary>
public sealed record DailyChange(DateOnly Date, decimal Amount);

/// <summary>
/// A caixinha com a fonte que guarda o dinheiro e as mudanças de saldo dia a dia: confere o que pode entrar e sair.
/// O saldo não pode ficar negativo em dia nenhum, nem com uma retirada de data passada.
/// </summary>
public sealed class SavingsBoxStatement
{
    public const string ClosedMessage = "A caixinha está encerrada. Reabra antes de movimentar, alterar ou estornar.";
    public const string NotClosedMessage = "A caixinha não está encerrada.";
    public const string InsufficientBalanceMessage = "A caixinha não tem saldo suficiente para esse valor.";
    public const string InsufficientOnDateMessage =
        "O valor não cabe no saldo que a caixinha tinha nessa data (ou deixaria negativo um dia depois dela).";
    public const string EmptyMessage = "A caixinha não tem saldo.";
    public const string CloseWithBalanceMessage = "A caixinha ainda tem saldo. Retire ou transfira tudo antes de encerrar.";
    public const string CloseWithDepositsMessage =
        "A caixinha tem depósito recorrente em vigor ou depósito previsto. Encerre a recorrência e cancele os previstos antes.";

    private readonly List<DailyChange> _days;

    public SavingsBoxStatement(SavingsBox box, FinancialSource account, IEnumerable<DailyChange> days)
    {
        if (box.Id != account.Id)
        {
            throw new DomainException("A fonte não é desta caixinha.");
        }

        Box = box;
        Account = account;
        _days = days.OrderBy(d => d.Date).ToList();
    }

    public SavingsBox Box { get; }

    public FinancialSource Account { get; }

    public decimal Balance => _days.Sum(d => d.Amount);

    public bool IsClosed => Account.IsArchived;

    /// <summary>Quanto pode sair na data sem deixar negativo aquele dia nem nenhum dia seguinte.</summary>
    public decimal AvailableOn(DateOnly date)
    {
        var balance = _days.Where(d => d.Date <= date).Sum(d => d.Amount);
        var lowest = balance;
        foreach (var day in _days.Where(d => d.Date > date))
        {
            balance += day.Amount;
            lowest = Math.Min(lowest, balance);
        }

        return lowest;
    }

    /// <summary>Tudo o que pode sair na data (retirada ou transferência sem valor informado).</summary>
    public decimal AllAvailableOn(DateOnly date) =>
        AvailableOn(date) is > 0m and var amount ? amount : throw new DomainException(EmptyMessage);

    public void EnsureOpen()
    {
        if (IsClosed)
        {
            throw new DomainException(ClosedMessage);
        }
    }

    /// <summary>Registra uma entrada de dinheiro.</summary>
    public void Receive()
    {
        EnsureOpen();
        Box.RegisterOperation();
    }

    /// <summary>Registra uma saída, se houver saldo na data e em todos os dias seguintes.</summary>
    public void TakeOut(decimal amount, DateOnly date)
    {
        EnsureOpen();
        if (amount > AvailableOn(date))
        {
            throw new DomainException(amount > Balance ? InsufficientBalanceMessage : InsufficientOnDateMessage);
        }

        Box.RegisterOperation();
    }

    /// <summary>
    /// Encerra: arquiva a fonte (o nome fica livre) e preserva o histórico. Exige saldo zero e nada a caminho. Uma
    /// caixinha encerrada tem sempre saldo zero: por isso o estorno de um movimento dela exige reabrir antes.
    /// </summary>
    public SavingsBoxClosure Close(bool hasUpcomingDeposits, DateTimeOffset now)
    {
        EnsureOpen();
        if (Balance != 0m)
        {
            throw new DomainException(CloseWithBalanceMessage);
        }

        if (hasUpcomingDeposits)
        {
            throw new DomainException(CloseWithDepositsMessage);
        }

        Account.Archive(now);
        Box.RegisterOperation();
        return new SavingsBoxClosure(Box, now);
    }

    /// <summary>
    /// Reabre: só muda a situação. Não cria lançamento, não mexe no saldo, e o encerramento desfeito fica no histórico.
    /// </summary>
    public void Reopen(SavingsBoxClosure closure, DateTimeOffset now)
    {
        if (!IsClosed)
        {
            throw new DomainException(NotClosedMessage);
        }

        closure.Reopen(Box, now);
        Account.Unarchive();
        Box.RegisterOperation();
    }
}
