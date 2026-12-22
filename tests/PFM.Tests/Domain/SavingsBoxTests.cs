using PFM.Domain.Accounts;
using PFM.Domain.Common;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Tests.Domain;

/// <summary>Caixinhas: cadastro, o que entra e sai, saldo em cada data, encerramento e depósito recorrente, sem banco.</summary>
public sealed class SavingsBoxTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);

    private readonly FinancialSource _bank = FinancialSource.Create(UserId, "Banco", FinancialSourceType.BankAccount, Now);
    private readonly FinancialSource _wallet = FinancialSource.Create(UserId, "Carteira", FinancialSourceType.Cash, Now);

    private static SavingsBoxStatement Box(FinancialSource? linked = null, params (int DaysAgo, decimal Amount)[] days)
    {
        var (box, account) = SavingsBox.Create(UserId, "Viagem", null, null, null, linked, Today, Now);
        return new SavingsBoxStatement(box, account, days.Select(d => new DailyChange(Today.AddDays(-d.DaysAgo), d.Amount)));
    }

    private static void AssertRule(Action action, string message) => Assert.Equal(message, Assert.Throws<DomainException>(action).Message);

    [Fact]
    public void Criar_DivideOIdComAFonteDoTipoCaixinha()
    {
        var (box, account) = SavingsBox.Create(UserId, "  Reserva ", " Emergências ", 1_000m, Today, _bank, Today, Now);

        Assert.Equal((account.Id, UserId, "Emergências", 1_000m, Today, _bank.Id),
            (box.Id, box.UserId, box.Purpose, box.TargetAmount, box.Deadline, box.LinkedSourceId));
        Assert.Equal(("Reserva", FinancialSourceType.SavingsBox, true), (account.Name, account.Type, account.IsSavingsBox));
    }

    [Fact]
    public void Criar_ComDadosInvalidos_Recusa()
    {
        AssertRule(() => SavingsBox.Create(UserId, " ", null, null, null, null, Today, Now), "Nome é obrigatório.");
        AssertRule(() => SavingsBox.Create(UserId, "X", null, 0m, null, null, Today, Now), "O valor deve ser maior que zero.");
        AssertRule(() => SavingsBox.Create(UserId, "X", null, 1.001m, null, null, Today, Now), "O valor deve ter no máximo 2 casas decimais.");
        AssertRule(() => SavingsBox.Create(UserId, "X", null, null, Today.AddDays(-1), null, Today, Now), SavingsBox.DeadlineInPastMessage);
        AssertRule(() => SavingsBox.Create(UserId, "X", new string('a', 201), null, null, null, Today, Now), "Finalidade deve ter no máximo 200 caracteres.");

        var other = FinancialSource.Create(Guid.NewGuid(), "Alheia", FinancialSourceType.Cash, Now);
        AssertRule(() => SavingsBox.Create(UserId, "X", null, null, null, other, Today, Now), "A fonte financeira não pertence ao usuário.");
        Assert.Throws<DomainException>(() => SavingsBox.Create(UserId, "X", null, null, null, Box().Account, Today, Now));
        Assert.Throws<DomainException>(() => FinancialSource.Create(UserId, "X", FinancialSourceType.SavingsBox, Now));
    }

    [Fact]
    public void DepositoERetirada_SaoTransferencias_QueSeCompensam()
    {
        var box = Box();
        var deposit = Transaction.CreateDeposit(box, _bank, 500m, Today, null, pending: false, Today, Now);
        Assert.Equal((TransactionType.Transfer, -500m, 500m), (deposit.Type, deposit.BalanceEffectOn(_bank.Id), deposit.BalanceEffectOn(box.Box.Id)));
        Assert.Equal(1, box.Box.OperationCount);

        var funded = Box(null, (0, 500m));
        var withdrawal = Transaction.CreateWithdrawal(funded, _wallet, 500m, Today, null, Today, Now);
        Assert.Equal((-500m, 500m), (withdrawal.BalanceEffectOn(funded.Box.Id), withdrawal.BalanceEffectOn(_wallet.Id)));
    }

    [Fact]
    public void Retirada_AcimaDoSaldo_Recusa_ENaoContaOperacao()
    {
        var box = Box(null, (0, 100m));
        AssertRule(() => Transaction.CreateWithdrawal(box, _bank, 100.01m, Today, null, Today, Now), SavingsBoxStatement.InsufficientBalanceMessage);
        Assert.Equal(0, box.Box.OperationCount);
    }

    [Fact]
    public void RetiradaComDataPassada_NaoDeixaNenhumDiaNegativo()
    {
        // 10 dias atrás: 100; 5 dias atrás: 20 (saíram 80); hoje: 220.
        var box = Box(null, (10, 100m), (5, -80m), (0, 200m));

        Assert.Equal((0m, 20m, 20m, 220m), (box.AvailableOn(Today.AddDays(-11)), box.AvailableOn(Today.AddDays(-10)),
            box.AvailableOn(Today.AddDays(-3)), box.AvailableOn(Today)));
        AssertRule(() => Transaction.CreateWithdrawal(box, _bank, 21m, Today.AddDays(-8), null, Today, Now), SavingsBoxStatement.InsufficientOnDateMessage);
        Transaction.CreateWithdrawal(box, _bank, 20m, Today.AddDays(-8), null, Today, Now);
        AssertRule(() => box.AllAvailableOn(Today.AddDays(-11)), SavingsBoxStatement.EmptyMessage);
    }

    [Fact]
    public void Integrada_SoMovimentaComAFonteVinculada()
    {
        const string message = "Esta caixinha só movimenta com a fonte vinculada a ela.";
        var box = Box(_bank, (0, 100m));
        var otherBank = FinancialSource.Create(UserId, "Outro banco", FinancialSourceType.BankAccount, Now);

        AssertRule(() => Transaction.CreateDeposit(box, otherBank, 1m, Today, null, false, Today, Now), message);
        AssertRule(() => Transaction.CreateDeposit(box, _wallet, 1m, Today, null, false, Today, Now), message);
        AssertRule(() => Transaction.CreateWithdrawal(box, _wallet, 1m, Today, null, Today, Now), message);
        Transaction.CreateDeposit(box, _bank, 1m, Today, null, false, Today, Now);
        Transaction.CreateTransferBetweenBoxes(box, Box(otherBank), 1m, Today, null, Today, Now);
    }

    [Fact]
    public void EntreCaixinhas_UmLancamento_ComEfeitoNasDuas()
    {
        var (from, to) = (Box(null, (0, 100m)), Box());
        var transfer = Transaction.CreateTransferBetweenBoxes(from, to, 40m, Today, null, Today, Now);

        Assert.Equal((-40m, 40m, 1, 1), (transfer.BalanceEffectOn(from.Box.Id), transfer.BalanceEffectOn(to.Box.Id),
            from.Box.OperationCount, to.Box.OperationCount));
        AssertRule(() => Transaction.CreateTransferBetweenBoxes(from, from, 1m, Today, null, Today, Now),
            "A caixinha de origem e a de destino devem ser diferentes.");
        AssertRule(() => Transaction.CreateTransferBetweenBoxes(from, to, 101m, Today, null, Today, Now), SavingsBoxStatement.InsufficientBalanceMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1.001)]
    public void ValorInvalido_RecusaEmTodasAsOperacoes(double value)
    {
        var amount = (decimal)value;
        var box = Box(null, (0, 100m));
        Assert.Throws<DomainException>(() => Transaction.CreateDeposit(box, _bank, amount, Today, null, false, Today, Now));
        Assert.Throws<DomainException>(() => Transaction.CreateWithdrawal(box, _bank, amount, Today, null, Today, Now));
        Assert.Throws<DomainException>(() => Transaction.CreateTransferBetweenBoxes(box, Box(), amount, Today, null, Today, Now));
        Assert.Throws<DomainException>(() => Transaction.CreateBoxOpening(box, amount, Today, null, Today, Now));
        Assert.Equal(0, box.Box.OperationCount);
    }

    [Fact]
    public void CaixinhaNaoServeComoFonteComum()
    {
        var account = Box(null, (0, 100m)).Account;
        const string message = "Caixinha só é movimentada por depósito, retirada ou transferência entre caixinhas.";

        AssertRule(() => Transaction.CreateTransfer(UserId, account, _bank, 1m, Today, null, false, Today, Now), message);
        AssertRule(() => Transaction.CreateTransfer(UserId, _bank, account, 1m, Today, null, false, Today, Now), message);
        AssertRule(() => Transaction.CreateAdjustment(UserId, account, 1m, Today, null, false, Today, Now), message);
    }

    [Fact]
    public void DepositoPrevisto_NaoMexeNaCaixinha_ESoAFonteEOsValoresMudam()
    {
        var box = Box();
        var deposit = Transaction.CreateDeposit(box, _bank, 50m, Today.AddDays(5), "Reserva", pending: true, Today, Now);
        Assert.Equal((0, 0m), (box.Box.OperationCount, deposit.BalanceEffectOn(box.Box.Id)));

        deposit.EditPendingDeposit(box, _wallet, 60m, Today, "Outra");
        Assert.Equal((_wallet.Id, box.Box.Id, 60m, Today, "Outra"),
            (deposit.SourceId, deposit.DestinationSourceId, deposit.Amount, deposit.Date, deposit.Description));
        AssertRule(() => deposit.EditPendingDeposit(Box(), _bank, 60m, Today, null), "O depósito não é desta caixinha.");
        Assert.Throws<DomainException>(() => deposit.EditPendingDeposit(box, _bank, 0m, Today, null));
        Assert.Equal(_wallet.Id, deposit.SourceId); // recusado: nada mudou
    }

    [Fact]
    public void Encerrar_ExigeSaldoZeroENadaACaminho_EBloqueiaTudoDepois()
    {
        AssertRule(() => Box(null, (0, 0.01m)).Close(false, Now), SavingsBoxStatement.CloseWithBalanceMessage);
        AssertRule(() => Box().Close(hasUpcomingDeposits: true, Now), SavingsBoxStatement.CloseWithDepositsMessage);

        var box = Box(null, (3, 10m), (0, -10m));
        box.Close(false, Now);
        Assert.True(box.IsClosed);
        AssertRule(() => box.Close(false, Now), SavingsBoxStatement.ClosedMessage);
        AssertRule(() => Transaction.CreateDeposit(box, _bank, 1m, Today, null, false, Today, Now), SavingsBoxStatement.ClosedMessage);
        AssertRule(() => Transaction.CreateWithdrawal(box, _bank, 1m, Today, null, Today, Now), SavingsBoxStatement.ClosedMessage);
        AssertRule(() => Transaction.CreateTransferBetweenBoxes(Box(null, (0, 5m)), box, 1m, Today, null, Today, Now), SavingsBoxStatement.ClosedMessage);
        AssertRule(() => Recurrence.CreateDeposit(box, _bank, 1m, null, RecurrenceFrequency.Monthly, Today, null, Today, Now), SavingsBoxStatement.ClosedMessage);
    }

    [Fact]
    public void Reabrir_SoAEncerrada_GuardaAsDatas_ENaoMudaOSaldo()
    {
        var box = Box(null, (3, 10m), (0, -10m));
        var closure = box.Close(false, Now);
        AssertRule(() => box.Reopen(Box().Close(false, Now), Now), "Este não é o encerramento atual da caixinha.");
        Assert.True(box.IsClosed);

        box.Reopen(closure, Now.AddDays(2));
        Assert.Equal((false, 0m, 2), (box.IsClosed, box.Balance, box.Box.OperationCount));
        Assert.Equal((box.Box.Id, Now, Now.AddDays(2)), (closure.SavingsBoxId, closure.CreatedAt, closure.ReopenedAt!.Value));
        AssertRule(() => box.Reopen(closure, Now), SavingsBoxStatement.NotClosedMessage);
        Transaction.CreateDeposit(box, _bank, 1m, Today, null, false, Today, Now);

        box.Close(false, Now.AddDays(3));
        AssertRule(() => box.Reopen(closure, Now), "Este não é o encerramento atual da caixinha."); // já foi desfeito
    }

    [Theory]
    [InlineData(FinancialSourceType.MealVoucher)]
    [InlineData(FinancialSourceType.FoodVoucher)]
    [InlineData(FinancialSourceType.TransportVoucher)]
    [InlineData(FinancialSourceType.Cash)]
    [InlineData(FinancialSourceType.Other)]
    public void Integrada_SoComContaBancaria(FinancialSourceType type)
    {
        var source = FinancialSource.Create(UserId, "Outra fonte", type, Now);
        AssertRule(() => Box(source), SavingsBox.LinkOnlyToBankAccountMessage);
    }

    [Fact]
    public void DepositoRecorrente_NaoTemCategoria_ERespeitaOVinculo()
    {
        var box = Box(_bank);
        var recurrence = Recurrence.CreateDeposit(box, _bank, 200m, "Reserva", RecurrenceFrequency.Monthly, Today, null, Today, Now);

        Assert.Equal((TransactionType.Transfer, box.Box.Id, (Guid?)null, 1),
            (recurrence.Type, recurrence.SavingsBoxId!.Value, recurrence.CategoryId, box.Box.OperationCount));
        void Update(FinancialSource source, SavingsBoxStatement? target) => recurrence.Update(
            source, null, null, 300m, null, RecurrenceFrequency.Monthly, Today, null, Today, Now, target);
        AssertRule(() => Update(_wallet, box), "Esta caixinha só movimenta com a fonte vinculada a ela.");
        AssertRule(() => Update(_bank, null), "Informe a caixinha deste depósito recorrente.");
        Assert.Equal(200m, recurrence.Amount);
        Update(_bank, box);
        Assert.Equal(300m, recurrence.Amount);
    }
}
