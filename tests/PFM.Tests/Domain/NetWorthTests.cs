using PFM.Application.Common;
using PFM.Domain.Accounts;
using PFM.Domain.Common;
using PFM.Domain.NetWorth;

namespace PFM.Tests.Domain;

/// <summary>Patrimônio: classificação em ativos e passivos, registro mensal e correções.</summary>
public sealed class NetWorthTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly May = new(2026, 5, 1);
    private static readonly DateOnly Today = new(2026, 6, 15);
    private static readonly DateTimeOffset Now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);
    private static readonly NetWorthTotals Totals = new(100m, 20m, 30m, 7m, 40m, 5m, 1m);

    private static NetWorthItem Source(FinancialSourceType type, decimal balance) => new(Guid.NewGuid(), type.ToString(), balance, type);

    private static NetWorthItem Debt(decimal amount) => new(Guid.NewGuid(), "Dívida", amount);

    [Fact]
    public void ExemploDaEspecificacao_PagarAFatura_NaoMudaOPatrimonio()
    {
        var before = new NetWorthSheet(
            [Source(FinancialSourceType.BankAccount, 5_000m), Source(FinancialSourceType.SavingsBox, 500m)], [Debt(1_000m)], []).Totals;
        var after = new NetWorthSheet(
            [Source(FinancialSourceType.BankAccount, 4_000m), Source(FinancialSourceType.SavingsBox, 500m)], [Debt(0m)], []).Totals;

        Assert.Equal((5_500m, 1_000m, 4_500m), (before.TotalAssets, before.TotalLiabilities, before.NetWorth));
        Assert.Equal((4_500m, 0m, 4_500m), (after.TotalAssets, after.TotalLiabilities, after.NetWorth));
    }

    [Theory]
    [InlineData(FinancialSourceType.BankAccount, "geral")]
    [InlineData(FinancialSourceType.Cash, "geral")]
    [InlineData(FinancialSourceType.Other, "geral")]
    [InlineData(FinancialSourceType.MealVoucher, "benefício")]
    [InlineData(FinancialSourceType.FoodVoucher, "benefício")]
    [InlineData(FinancialSourceType.TransportVoucher, "benefício")]
    [InlineData(FinancialSourceType.SavingsBox, "caixinha")]
    public void CadaTipoDeFonte_EntraEmUmGrupoSo(FinancialSourceType type, string group)
    {
        var totals = new NetWorthSheet([Source(type, 10m)], [], []).Totals;

        Assert.Equal(
            (group == "geral" ? 10m : 0m, group == "benefício" ? 10m : 0m, group == "caixinha" ? 10m : 0m),
            (totals.GeneralMoney, totals.Benefits, totals.SavingsBoxes));
        Assert.Equal((10m, 0m, 10m), (totals.TotalAssets, totals.TotalLiabilities, totals.NetWorth));
    }

    [Fact]
    public void TodoTipoDeFonte_TemTesteDeGrupo() => Assert.Equal(7, Enum.GetValues<FinancialSourceType>().Length);

    [Fact]
    public void SaldoNegativo_EhObrigacao_ENaoAbateOsAtivos()
    {
        var sheet = new NetWorthSheet([Source(FinancialSourceType.BankAccount, -300m), Source(FinancialSourceType.Cash, 100m)], [], [Debt(50m)]);

        Assert.Equal((100m, 300m, 350m, -250m),
            (sheet.Totals.TotalAssets, sheet.Totals.OtherObligations, sheet.Totals.TotalLiabilities, sheet.Totals.NetWorth));
        Assert.Equal(300m, Assert.Single(sheet.OtherObligations).Amount);
    }

    [Fact]
    public void CreditoNoCartao_EhAtivoSeparado_ENaoAbateOutroCartao()
    {
        var sheet = new NetWorthSheet([Source(FinancialSourceType.BankAccount, 1_000m)], [Debt(200m), Debt(-80m)], []);

        Assert.Equal((1_000m, 80m, 1_080m), (sheet.Totals.GeneralMoney, sheet.Totals.CardCredits, sheet.Totals.TotalAssets));
        Assert.Equal((200m, 200m, 880m), (sheet.Totals.CreditCards, sheet.Totals.TotalLiabilities, sheet.Totals.NetWorth));
        Assert.Equal(80m, Assert.Single(sheet.CardCredits).Amount);
        Assert.Equal(200m, Assert.Single(sheet.CreditCards).Amount);
    }

    [Fact]
    public void Vazio_EhTudoZero_ESemItens()
    {
        var sheet = new NetWorthSheet([Source(FinancialSourceType.Cash, 0m)], [Debt(0m)], [Debt(0m)]);

        Assert.Equal(new NetWorthTotals(0m, 0m, 0m, 0m, 0m, 0m, 0m), sheet.Totals);
        Assert.Empty(sheet.GeneralMoney.Concat(sheet.CreditCards).Concat(sheet.InstallmentPlans));
    }

    [Fact]
    public void Registro_GuardaOsTotais_NoDia1DoMes()
    {
        var snapshot = NetWorthSnapshot.Take(UserId, new DateOnly(2026, 5, 20), Totals, Today, Now);

        Assert.Equal((UserId, May, Now, 0), (snapshot.UserId, snapshot.Month, snapshot.CreatedAt, snapshot.CorrectionCount));
        Assert.Equal((157m, 46m, 111m), (snapshot.TotalAssets, snapshot.TotalLiabilities, snapshot.NetWorth));
        Assert.Equal(Totals, snapshot.Totals());
    }

    [Theory]
    [InlineData(2026, 6, 30, false)] // último dia: o mês ainda não terminou
    [InlineData(2026, 7, 1, true)]
    [InlineData(2026, 5, 31, false)]
    public void Registro_SoDeMesTerminado(int year, int month, int day, bool allowed)
    {
        void Take() => NetWorthSnapshot.Take(UserId, new DateOnly(2026, 6, 1), Totals, new DateOnly(year, month, day), Now);

        if (allowed)
        {
            Take();
            return;
        }

        Assert.Equal(NetWorthSnapshot.MonthNotEndedMessage, Assert.Throws<DomainException>(Take).Message);
    }

    [Fact]
    public void FimDoDia_SegueOHorarioDeBrasilia() =>
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 3, 0, 0, TimeSpan.Zero), BrasiliaTime.EndOf(new DateOnly(2026, 5, 31)));

    [Fact]
    public void Registro_SemDados_NaoEhCriado() => Assert.Equal(NetWorthSnapshot.NoDataMessage,
        Assert.Throws<DomainException>(() => NetWorthSnapshot.Take(UserId, May, null, Today, Now)).Message);

    [Fact]
    public void Correcao_ENumerada_EPreservaOOriginal()
    {
        var snapshot = NetWorthSnapshot.Take(UserId, May, Totals, Today, Now);
        var changed = Totals with { GeneralMoney = 90m };

        var first = snapshot.Correct(snapshot.Totals(), changed, " Esqueci o mercado ", Now.AddDays(1));
        Assert.Equal((1, "Esqueci o mercado", snapshot.Id, UserId, changed),
            (first.Number, first.Reason, first.SnapshotId, first.UserId, first.Totals()));
        Assert.Equal(NetWorthSnapshot.NothingToCorrectMessage,
            Assert.Throws<DomainException>(() => snapshot.Correct(first.Totals(), changed, null, Now)).Message);

        // Voltar ao valor original também é uma correção.
        Assert.Equal(2, snapshot.Correct(first.Totals(), Totals, null, Now).Number);
        Assert.Equal((2, Totals), (snapshot.CorrectionCount, snapshot.Totals()));
    }
}
