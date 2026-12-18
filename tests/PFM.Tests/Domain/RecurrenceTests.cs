using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Recurrences;
using PFM.Domain.Transactions;

namespace PFM.Tests.Domain;

/// <summary>Recorrências: regras da configuração, cursor, pausa e datas devidas, sem banco.</summary>
public sealed class RecurrenceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 11, 10);
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

    private readonly FinancialSource _bank = FinancialSource.Create(UserId, "Banco", FinancialSourceType.BankAccount, Now);
    private readonly Category _salary = Category.Create(UserId, "Salário", CategoryKind.Income, Now);
    private readonly Category _food = Category.CreateGlobal("Alimentação", CategoryKind.Expense, Now);

    private Recurrence Monthly(string start = "2026-08-15", string? end = null, decimal amount = 100m) =>
        Recurrence.Create(UserId, TransactionType.Expense, _bank, _food, null, amount, "Aluguel",
            RecurrenceFrequency.Monthly, DateOnly.Parse(start), end is null ? null : DateOnly.Parse(end), Today, Now);

    private static List<DateOnly> Parse(params string[] dates) => dates.Select(DateOnly.Parse).ToList();

    private static void AssertRule(Action action, string message) =>
        Assert.Equal(message, Assert.Throws<DomainException>(action).Message);

    [Fact]
    public void Criar_NasceAtiva_SemNadaProcessado()
    {
        var recurrence = Monthly();

        Assert.Equal(RecurrenceStatus.Active, recurrence.Status);
        Assert.Null(recurrence.GeneratedThrough);
        Assert.Equal("Aluguel", recurrence.Description);
        Assert.Equal(_food.Id, recurrence.CategoryId);
    }

    [Fact]
    public void Criar_TransferenciaOuAjuste_EhRecusado()
    {
        AssertRule(() => Recurrence.Create(UserId, TransactionType.Transfer, _bank, _food, null, 10m, null,
            RecurrenceFrequency.Daily, Today, null, Today, Now), Recurrence.OnlyIncomeOrExpenseMessage);
        AssertRule(() => Recurrence.Create(UserId, TransactionType.Adjustment, _bank, _food, null, 10m, null,
            RecurrenceFrequency.Daily, Today, null, Today, Now), Recurrence.OnlyIncomeOrExpenseMessage);
    }

    [Fact]
    public void Criar_MesmasRegrasDoLancamento_CategoriaFonteValor()
    {
        AssertRule(() => Recurrence.Create(UserId, TransactionType.Income, _bank, _food, null, 10m, null,
            RecurrenceFrequency.Daily, Today, null, Today, Now), "Receita exige uma categoria de receita.");
        AssertRule(() => Recurrence.Create(UserId, TransactionType.Expense, _bank, _salary, null, 10m, null,
            RecurrenceFrequency.Daily, Today, null, Today, Now), "Despesa exige uma categoria de despesa.");
        AssertRule(() => Monthly(amount: 0m), "O valor deve ser maior que zero.");
        AssertRule(() => Monthly(amount: 10.001m), "O valor deve ter no máximo 2 casas decimais.");

        var otherSource = FinancialSource.Create(Guid.NewGuid(), "Outro", FinancialSourceType.BankAccount, Now);
        AssertRule(() => Recurrence.Create(UserId, TransactionType.Expense, otherSource, _food, null, 10m, null,
            RecurrenceFrequency.Daily, Today, null, Today, Now), "A fonte financeira não pertence ao usuário.");

        var archived = FinancialSource.Create(UserId, "Velha", FinancialSourceType.BankAccount, Now);
        archived.Archive(Now);
        Assert.Throws<DomainException>(() => Recurrence.Create(UserId, TransactionType.Expense, archived, _food, null, 10m, null,
            RecurrenceFrequency.Daily, Today, null, Today, Now));
    }

    [Fact]
    public void Criar_DataInicialAteUmAnoAtras()
    {
        Assert.NotNull(Monthly(start: "2025-11-10"));
        AssertRule(() => Monthly(start: "2025-11-09"), Recurrence.StartTooOldMessage);
        AssertRule(() => Monthly(start: "2026-12-01", end: "2026-11-30"), Recurrence.EndBeforeStartMessage);
    }

    [Fact]
    public void DatasDevidas_RecuperaAtrasadas_EVaiAteHojeMais29()
    {
        var recurrence = Monthly(start: "2026-08-15");

        Assert.Equal(new DateOnly(2026, 12, 9), Recurrence.WindowEnd(Today));
        Assert.Equal(Parse("2026-08-15", "2026-09-15", "2026-10-15", "2026-11-15"), recurrence.DueDates(Recurrence.WindowEnd(Today)));
    }

    [Fact]
    public void DatasDevidas_DepoisDoCursor_NadaSeRepete()
    {
        var recurrence = Monthly(start: "2026-08-15");
        recurrence.MarkGeneratedThrough(new DateOnly(2026, 12, 9));

        Assert.Empty(recurrence.DueDates(new DateOnly(2026, 12, 9)));
        Assert.Equal(Parse("2026-12-15"), recurrence.DueDates(new DateOnly(2027, 1, 8)));

        recurrence.MarkGeneratedThrough(new DateOnly(2026, 1, 1)); // o cursor nunca volta
        Assert.Equal(new DateOnly(2026, 12, 9), recurrence.GeneratedThrough);
    }

    [Fact]
    public void DatasDevidas_DataFinalCoincidenteComOcorrencia_Entra()
    {
        Assert.Equal(Parse("2026-08-15", "2026-09-15", "2026-10-15"), Monthly(end: "2026-10-15").DueDates(Recurrence.WindowEnd(Today)));
    }

    [Fact]
    public void DatasDevidas_DataFinalEntreOcorrencias_UltimaEhAAnterior()
    {
        Assert.Equal(Parse("2026-08-15", "2026-09-15"), Monthly(end: "2026-10-14").DueDates(Recurrence.WindowEnd(Today)));
    }

    [Fact]
    public void Pausada_NaoGera_EAoReativarPulaAsDatasDaPausa()
    {
        var recurrence = Recurrence.Create(UserId, TransactionType.Expense, _bank, _food, null, 10m, null,
            RecurrenceFrequency.Daily, new DateOnly(2026, 11, 1), null, Today, Now);
        recurrence.MarkGeneratedThrough(new DateOnly(2026, 11, 5));
        recurrence.Pause(Now);

        Assert.Empty(recurrence.DueDates(new DateOnly(2026, 12, 31)));

        recurrence.Resume(Today, Now); // reativada no dia 10: cursor vai para o dia 9

        Assert.Equal(new DateOnly(2026, 11, 9), recurrence.GeneratedThrough);
        Assert.Equal(Parse("2026-11-10", "2026-11-11"), recurrence.DueDates(new DateOnly(2026, 11, 11)));
    }

    [Fact]
    public void Reativar_CursorAFrente_NaoVolta()
    {
        var recurrence = Monthly();
        recurrence.MarkGeneratedThrough(new DateOnly(2026, 12, 9));
        recurrence.Pause(Now);
        recurrence.Resume(Today, Now);

        Assert.Equal(new DateOnly(2026, 12, 9), recurrence.GeneratedThrough);
    }

    [Fact]
    public void Encerrada_EhFinal()
    {
        var recurrence = Monthly();
        recurrence.End(Now);

        Assert.Empty(recurrence.DueDates(new DateOnly(2027, 12, 31)));
        AssertRule(() => recurrence.Pause(Now), Recurrence.EndedIsFinalMessage);
        AssertRule(() => recurrence.Resume(Today, Now), Recurrence.EndedIsFinalMessage);
        AssertRule(() => recurrence.End(Now), Recurrence.EndedIsFinalMessage);
        AssertRule(() => recurrence.Update(_bank, _food, null, 1m, null, RecurrenceFrequency.Monthly, recurrence.StartDate, null, Today, Now),
            Recurrence.EndedIsFinalMessage);
    }

    [Fact]
    public void PausarDuasVezes_OuReativarAtiva_EhRecusado()
    {
        var recurrence = Monthly();
        AssertRule(() => recurrence.Resume(Today, Now), "Só uma recorrência pausada pode ser reativada.");
        recurrence.Pause(Now);
        AssertRule(() => recurrence.Pause(Now), "Só uma recorrência ativa pode ser pausada.");
    }

    [Fact]
    public void Editar_ValorEDescricao_NaoMexeNoCursorNemNaRegra()
    {
        var recurrence = Monthly();
        recurrence.MarkGeneratedThrough(new DateOnly(2026, 12, 9));

        recurrence.Update(_bank, _food, null, 150m, "Aluguel novo", RecurrenceFrequency.Monthly, recurrence.StartDate, null, Today, Now);

        Assert.Equal(150m, recurrence.Amount);
        Assert.Equal(new DateOnly(2026, 12, 9), recurrence.GeneratedThrough);
        Assert.Equal(new DateOnly(2026, 8, 15), recurrence.StartDate);
        Assert.Equal(Now, recurrence.UpdatedAt);
    }

    [Fact]
    public void Editar_TrocarFrequencia_ExigeNovaDataInicialAPartirDeHoje()
    {
        var recurrence = Monthly();
        recurrence.MarkGeneratedThrough(new DateOnly(2026, 12, 9));

        AssertRule(() => recurrence.Update(_bank, _food, null, 100m, null, RecurrenceFrequency.Weekly, recurrence.StartDate, null, Today, Now),
            Recurrence.NewAnchorRequiredMessage);
        Assert.Equal(RecurrenceFrequency.Monthly, recurrence.Frequency); // tudo ou nada

        recurrence.Update(_bank, _food, null, 100m, null, RecurrenceFrequency.Weekly, new DateOnly(2026, 11, 12), null, Today, Now);

        Assert.Equal(RecurrenceFrequency.Weekly, recurrence.Frequency);
        Assert.Equal(new DateOnly(2026, 11, 11), recurrence.GeneratedThrough);
        Assert.Equal(Parse("2026-11-12", "2026-11-19"), recurrence.DueDates(new DateOnly(2026, 11, 19)));
    }

    [Fact]
    public void Editar_FalhaNoMeio_VoltaComoEstava()
    {
        var recurrence = Monthly();
        AssertRule(() => recurrence.Update(_bank, _food, null, 500m, "x", RecurrenceFrequency.Monthly, recurrence.StartDate,
            new DateOnly(2026, 1, 1), Today, Now), Recurrence.EndBeforeStartMessage);

        Assert.Equal(100m, recurrence.Amount);
        Assert.Equal("Aluguel", recurrence.Description);
    }

    [Fact]
    public void Ocorrencia_IgnoradaAntecipadamente_SoEmDataDaRegraAindaNaoProcessada()
    {
        var recurrence = Monthly();
        recurrence.MarkGeneratedThrough(new DateOnly(2026, 12, 9));

        var skipped = RecurrenceOccurrence.SkippedInAdvance(recurrence, new DateOnly(2027, 1, 15), Now);
        Assert.True(skipped.IsSkipped);
        Assert.Null(skipped.TransactionId);
        Assert.Equal(UserId, skipped.UserId);

        AssertRule(() => RecurrenceOccurrence.SkippedInAdvance(recurrence, new DateOnly(2027, 1, 14), Now), "A data não é uma das datas desta recorrência.");
        AssertRule(() => RecurrenceOccurrence.SkippedInAdvance(recurrence, new DateOnly(2026, 11, 15), Now), "Essa data já foi processada; ignore a ocorrência dela.");
        AssertRule(() => skipped.Skip(Now), "A ocorrência já foi ignorada.");
    }

    [Fact]
    public void Ocorrencia_Gerada_LigadaAoLancamentoDoMesmoUsuario()
    {
        var recurrence = Monthly();
        var transaction = Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _bank, _food, null, 100m,
            new DateOnly(2026, 8, 15), null, pending: true, Today, Now);

        var occurrence = RecurrenceOccurrence.Generated(recurrence, new DateOnly(2026, 8, 15), transaction, Now);

        Assert.Equal(transaction.Id, occurrence.TransactionId);
        Assert.Equal(recurrence.Id, occurrence.RecurrenceId);
        Assert.False(occurrence.IsSkipped);
    }
}
