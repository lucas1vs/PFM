using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Domain.Recurrences;

/// <summary>
/// Configuração de uma receita, despesa ou depósito em caixinha que se repete. Não é um lançamento: as ocorrências viram lançamentos
/// previstos comuns (<see cref="Transaction"/>), criados pelo mesmo caminho do cadastro manual.
/// <list type="bullet">
/// <item>As datas saem da data inicial (âncora) e da frequência (<see cref="RecurrenceSchedule"/>).</item>
/// <item><see cref="GeneratedThrough"/> é o cursor: até que data a regra já foi processada. Data processada nunca
/// volta a ser calculada, mesmo que a regra mude depois.</item>
/// <item>Pausada ou encerrada não gera nada. Ao reativar, as datas da pausa ficam de fora (decisão de 18/12).</item>
/// </list>
/// "Hoje" vem de quem chama, no horário de Brasília: o domínio não lê o relógio.
/// </summary>
public sealed class Recurrence : Entity, IUserOwned
{
    /// <summary>Janela de geração: de hoje até hoje + 29 dias, inclusive (30 dias contando hoje).</summary>
    public const int WindowDays = 30;

    public const string EndedIsFinalMessage = "Recorrência encerrada não pode ser alterada.";

    public const string OnlyIncomeOrExpenseMessage = "Recorrência só pode ser de receita ou despesa.";

    public const string DepositHasNoCategoryMessage = "Depósito em caixinha não tem categoria: não é receita nem despesa.";

    public const string StartTooOldMessage = "A data inicial pode ser no máximo 1 ano antes de hoje.";

    public const string NewAnchorRequiredMessage = "Ao mudar a frequência ou a data inicial, informe uma nova data inicial a partir de hoje.";

    public const string EndBeforeStartMessage = "A data final não pode ser anterior à data inicial.";

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public TransactionType Type { get; private set; }

    public string? Description { get; private set; }

    /// <summary>Valor de cada ocorrência gerada daqui em diante.</summary>
    public decimal Amount { get; private set; }

    public Guid SourceId { get; private set; }

    /// <summary>Categoria da receita ou despesa; <c>null</c> no depósito em caixinha.</summary>
    public Guid? CategoryId { get; private set; }

    /// <summary>Caixinha que recebe o depósito (tipo <see cref="TransactionType.Transfer"/>); <c>null</c> nos outros. Não muda.</summary>
    public Guid? SavingsBoxId { get; private set; }

    public RecurrenceFrequency Frequency { get; private set; }

    /// <summary>Âncora do cálculo das datas.</summary>
    public DateOnly StartDate { get; private set; }

    /// <summary>Última data que pode ter ocorrência (inclusive); <c>null</c> = sem fim.</summary>
    public DateOnly? EndDate { get; private set; }

    public RecurrenceStatus Status { get; private set; }

    /// <summary>Até que data (inclusive) a regra já foi processada; <c>null</c> = nada processado ainda.</summary>
    public DateOnly? GeneratedThrough { get; private set; }

    public DateTimeOffset? UpdatedAt { get; private set; }

    public DateTimeOffset? PausedAt { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    /// <summary>Usado pelo EF Core.</summary>
    private Recurrence()
    {
    }

    private Recurrence(Guid userId, TransactionType type, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = userId;
        Type = type;
        Status = RecurrenceStatus.Active;
    }

    public static Recurrence Create(
        Guid userId, TransactionType type, FinancialSource source, Category category, Category? parent,
        decimal amount, string? description, RecurrenceFrequency frequency, DateOnly startDate, DateOnly? endDate,
        DateOnly today, DateTimeOffset now)
    {
        if (type is not (TransactionType.Income or TransactionType.Expense))
        {
            throw new DomainException(OnlyIncomeOrExpenseMessage);
        }

        var recurrence = new Recurrence(Guard.NotEmpty(userId, "Usuário"), type, now);
        recurrence.SetValues(source, category, parent, box: null, amount, description);
        recurrence.SetInitialSchedule(frequency, startDate, endDate, today);
        return recurrence;
    }

    /// <summary>
    /// Depósito recorrente numa caixinha: cada data vira uma transferência prevista da fonte para ela. Conta como operação
    /// da caixinha, para não ser criado ao mesmo tempo que ela é encerrada.
    /// </summary>
    public static Recurrence CreateDeposit(
        SavingsBoxStatement box, FinancialSource source, decimal amount, string? description,
        RecurrenceFrequency frequency, DateOnly startDate, DateOnly? endDate, DateOnly today, DateTimeOffset now)
    {
        var recurrence = new Recurrence(box.Box.UserId, TransactionType.Transfer, now) { SavingsBoxId = box.Box.Id };
        recurrence.SetValues(source, category: null, parent: null, box, amount, description);
        recurrence.SetInitialSchedule(frequency, startDate, endDate, today);
        box.Box.RegisterOperation();
        return recurrence;
    }

    private void SetInitialSchedule(RecurrenceFrequency frequency, DateOnly startDate, DateOnly? endDate, DateOnly today)
    {
        Frequency = Guard.DefinedEnum(frequency, "Frequência");
        StartDate = startDate < today.AddYears(-1) ? throw new DomainException(StartTooOldMessage) : startDate;
        SetEndDate(endDate);
    }

    // ---------- Configuração ----------

    /// <summary>
    /// Muda a configuração. Vale para as datas ainda não processadas; o que já foi gerado não muda aqui
    /// (quem chama decide, com a opção explícita, o que fazer com as previstas). Mudar a frequência ou a data
    /// inicial exige uma nova data inicial a partir de hoje, e a geração recomeça dela. Receita e despesa precisam da
    /// categoria; o depósito, da caixinha dele (<paramref name="box"/>).
    /// </summary>
    public void Update(
        FinancialSource source, Category? category, Category? parent, decimal amount, string? description,
        RecurrenceFrequency frequency, DateOnly startDate, DateOnly? endDate, DateOnly today, DateTimeOffset now,
        SavingsBoxStatement? box = null)
    {
        EnsureNotEnded();
        Guard.DefinedEnum(frequency, "Frequência");

        var anchorChanges = frequency != Frequency || startDate != StartDate;
        if (anchorChanges && startDate < today)
        {
            throw new DomainException(NewAnchorRequiredMessage);
        }

        var before = (SourceId, CategoryId, Amount, Description, Frequency, StartDate, EndDate, GeneratedThrough);
        try
        {
            SetValues(source, category, parent, box, amount, description);
            if (anchorChanges)
            {
                Frequency = frequency;
                StartDate = startDate;

                // A regra nova começa na nova âncora: o que vem antes dela já foi (ou seria) gerado pela antiga.
                GeneratedThrough = startDate.AddDays(-1);
            }

            SetEndDate(endDate);
        }
        catch (DomainException)
        {
            (SourceId, CategoryId, Amount, Description, Frequency, StartDate, EndDate, GeneratedThrough) = before;
            throw;
        }

        UpdatedAt = now.ToUniversalTime();
    }

    // ---------- Ciclo de vida ----------

    /// <summary>Para de gerar. As ocorrências já criadas continuam como estão.</summary>
    public void Pause(DateTimeOffset now)
    {
        EnsureStatus(RecurrenceStatus.Active, "Só uma recorrência ativa pode ser pausada.");
        Status = RecurrenceStatus.Paused;
        PausedAt = now.ToUniversalTime();
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>
    /// Volta a gerar a partir de hoje: o cursor vai para ontem (se estiver antes), e as datas do período pausado
    /// não são geradas. Datas já criadas continuam protegidas pelo índice único (recorrência, data).
    /// </summary>
    public void Resume(DateOnly today, DateTimeOffset now)
    {
        EnsureStatus(RecurrenceStatus.Paused, "Só uma recorrência pausada pode ser reativada.");
        var yesterday = today.AddDays(-1);
        if (GeneratedThrough is null || GeneratedThrough < yesterday)
        {
            GeneratedThrough = yesterday;
        }

        Status = RecurrenceStatus.Active;
        PausedAt = null;
        UpdatedAt = now.ToUniversalTime();
    }

    /// <summary>Encerra de vez. As ocorrências já criadas continuam como estão.</summary>
    public void End(DateTimeOffset now)
    {
        EnsureNotEnded();
        Status = RecurrenceStatus.Ended;
        PausedAt = null;
        EndedAt = now.ToUniversalTime();
        UpdatedAt = now.ToUniversalTime();
    }

    // ---------- Geração ----------

    /// <summary>
    /// Datas devidas até <paramref name="through"/> (inclusive) que ainda não foram processadas: desde o dia
    /// seguinte ao cursor (ou a data inicial), limitadas pela data final. Pausada ou encerrada: nenhuma.
    /// </summary>
    public IReadOnlyList<DateOnly> DueDates(DateOnly through)
    {
        if (Status != RecurrenceStatus.Active)
        {
            return [];
        }

        var from = GeneratedThrough is DateOnly cursor && cursor >= StartDate ? cursor.AddDays(1) : StartDate;
        var to = EndDate is DateOnly end && end < through ? end : through;
        return RecurrenceSchedule.Dates(StartDate, Frequency, from, to).ToList();
    }

    /// <summary>Fim da janela de geração: hoje + 29 dias.</summary>
    public static DateOnly WindowEnd(DateOnly today) => today.AddDays(WindowDays - 1);

    /// <summary>Registra que tudo até <paramref name="through"/> foi processado. O cursor nunca volta.</summary>
    public void MarkGeneratedThrough(DateOnly through)
    {
        if (GeneratedThrough is null || through > GeneratedThrough)
        {
            GeneratedThrough = through;
        }
    }

    /// <summary>Se a data é uma das datas desta regra, dentro do período (data inicial até a final).</summary>
    public bool IsScheduledOn(DateOnly date) =>
        date >= StartDate && (EndDate is null || date <= EndDate) && RecurrenceSchedule.IsScheduled(StartDate, Frequency, date);

    /// <summary>Se a data já foi processada pelo gerador (tem ou teve sua vez).</summary>
    public bool IsProcessed(DateOnly date) => GeneratedThrough is DateOnly cursor && date <= cursor && date >= StartDate;

    // ---------- Regras internas ----------

    private void SetValues(
        FinancialSource source, Category? category, Category? parent, SavingsBoxStatement? box, decimal amount, string? description)
    {
        if (Type == TransactionType.Transfer)
        {
            if (box is null || box.Box.Id != SavingsBoxId)
            {
                throw new DomainException("Informe a caixinha deste depósito recorrente.");
            }

            if (category is not null)
            {
                throw new DomainException(DepositHasNoCategoryMessage);
            }

            box.EnsureOpen();
            box.Box.EnsureSourceAllowed(source);
        }
        else
        {
            EntryRules.EnsureSourceUsable(UserId, source);
            CategoryId = EntryRules.EnsureCategoryUsable(
                UserId, Type, category ?? throw new DomainException("Categoria é obrigatória."), parent);
        }

        SourceId = source.Id;
        Amount = EntryRules.ValidAmount(Type, amount);
        Description = EntryRules.Text(description);
    }

    private void SetEndDate(DateOnly? endDate)
    {
        if (endDate is DateOnly end && end < StartDate)
        {
            throw new DomainException(EndBeforeStartMessage);
        }

        EndDate = endDate;
    }

    private void EnsureNotEnded()
    {
        if (Status == RecurrenceStatus.Ended)
        {
            throw new DomainException(EndedIsFinalMessage);
        }
    }

    private void EnsureStatus(RecurrenceStatus expected, string message)
    {
        EnsureNotEnded();
        if (Status != expected)
        {
            throw new DomainException(message);
        }
    }
}
