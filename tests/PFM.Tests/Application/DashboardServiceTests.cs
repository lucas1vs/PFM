using PFM.Application.Dashboard;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Application.SavingsBoxes;
using PFM.Domain.Accounts;

namespace PFM.Tests.Application;

/// <summary>Agrupamentos do dashboard, sem banco. Os valores já chegam calculados pelos outros módulos.</summary>
public sealed class DashboardServiceTests
{
    private static readonly DateOnly Today = new(2026, 6, 15);

    [Fact]
    public void Disponibilidade_SeparaBeneficios_SomaNegativos_ENaoIncluiOReservado()
    {
        var result = DashboardService.Availability(
        [
            Source("Banco", FinancialSourceType.BankAccount, 1_000m),
            Source("Carteira", FinancialSourceType.Cash, -200m),
            Source("Outra", FinancialSourceType.Other, 50m),
            Source("VR", FinancialSourceType.MealVoucher, 300m),
            Source("VA", FinancialSourceType.FoodVoucher, 20m),
            Source("VT", FinancialSourceType.TransportVoucher, 5m),
        ], reserved: 700m);

        Assert.Equal((850m, 325m, 1_175m, 700m), (result.FreeMoney.Total, result.Benefits.Total, result.SourcesTotal, result.Reserved));
        Assert.Equal(["Banco", "Carteira", "Outra"], result.FreeMoney.Sources.Select(s => s.Name));
    }

    [Fact]
    public void Disponibilidade_FonteArquivada_SoApareceSeTemSaldo()
    {
        var result = DashboardService.Availability(
        [
            Source("Antiga", FinancialSourceType.BankAccount, 10m, archived: true),
            Source("Vazia", FinancialSourceType.BankAccount, 0m, archived: true),
            Source("Nova", FinancialSourceType.BankAccount, 0m),
        ], reserved: 0m);

        Assert.Equal([("Antiga", true), ("Nova", false)], result.FreeMoney.Sources.Select(s => (s.Name, s.IsArchived)));
    }

    [Theory]
    [InlineData(79.99, false)]
    [InlineData(80, true)]
    [InlineData(99.99, true)]
    [InlineData(100, false)]
    [InlineData(120, false)]
    public void Caixinha_PertoDaMeta_De80AteAntesDe100(double percent, bool near)
    {
        var goal = new SavingsGoal(100m, (decimal)percent, 0m, IsReached: percent >= 100);

        Assert.Equal(near, Assert.Single(DashboardService.SavingsBoxes([Box(goal)]).Items).IsNearGoal);
        Assert.False(Assert.Single(DashboardService.SavingsBoxes([Box(null)]).Items).IsNearGoal);
    }

    [Fact]
    public void Compromissos_TodosOsVencidosEOsProximos_EmOrdem_ComTotaisDeTodos()
    {
        var overdue = Enumerable.Range(1, 12).Select(i => Item(Today.AddDays(-i)));
        var upcoming = Enumerable.Range(0, 15).Select(i => Item(Today.AddDays(i)));

        var group = DashboardService.Group(upcoming.Concat(overdue));

        Assert.Equal((27m, 27, 12m), (group.Total, group.Count, group.OverdueTotal));
        Assert.Equal(12 + InstallmentPlanService.UpcomingCount, group.Items.Count);
        Assert.Equal(group.Items.OrderBy(i => i.DueDate), group.Items);
        Assert.Equal(Today.AddDays(9), group.Items[^1].DueDate);
    }

    [Fact]
    public void Compromissos_SemNenhum_Zero() => Assert.Equal((0m, 0, 0m, 0),
        DashboardService.Group([]) is var group ? (group.Total, group.Count, group.OverdueTotal, group.Items.Count) : default);

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(2000, 1, null)]
    [InlineData(2099, 12, null)]
    [InlineData(2026, null, "Month")]
    [InlineData(null, 6, "Year")]
    [InlineData(1999, 12, "Year")]
    [InlineData(2100, 1, "Year")]
    [InlineData(2026, 0, "Month")]
    [InlineData(2026, 13, "Month")]
    public void Consulta_AnoEMesJuntosOuNenhum(int? year, int? month, string? invalidField) =>
        Assert.Equal(invalidField, new DashboardOverviewQueryValidator().Validate(new DashboardOverviewQuery(year, month)).Errors.SingleOrDefault()?.PropertyName);

    private static FinancialSourceResponse Source(string name, FinancialSourceType type, decimal balance, bool archived = false) =>
        new(Guid.NewGuid(), name, type, archived, null, default, balance);

    private static SavingsBoxResponse Box(SavingsGoal? goal) =>
        new(Guid.NewGuid(), "Viagem", null, null, 10m, goal, null, false, null, default);

    private static Commitment Item(DateOnly date) =>
        new(CommitmentOrigin.RecurringExpense, Guid.NewGuid(), Guid.NewGuid(), null, null, "Conta", 1m, date, date < Today);
}
