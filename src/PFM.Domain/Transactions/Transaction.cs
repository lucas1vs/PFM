using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.CreditCards;
using PFM.Domain.SavingsBoxes;

namespace PFM.Domain.Transactions;

/// <summary>
/// Lançamento financeiro do usuário: receita, despesa, transferência, ajuste de saldo ou pagamento de fatura.
/// <list type="bullet">
/// <item>Nunca é apagado. O previsto é cancelado; o confirmado é estornado (um lançamento inverso, ligado
/// ao original, com data própria), e o histórico mostra os dois.</item>
/// <item>O saldo não é armazenado: é a soma de <see cref="BalanceEffectOn"/> dos lançamentos confirmados.</item>
/// <item>Fonte (e destino da transferência) e categoria precisam estar utilizáveis para criar, confirmar ou
/// mudar a classificação. Cancelar e estornar valem mesmo com fonte ou categoria arquivada (decisão de 05/12).</item>
/// </list>
/// "Hoje" (<c>today</c>) vem de quem chama, no fuso do usuário: o domínio não lê o relógio.
/// </summary>
public sealed class Transaction : Entity, IUserOwned
{
    public const int DescriptionMaxLength = 200;

    /// <summary>Maior valor aceito (cabe em decimal(18,2) com folga).</summary>
    public const decimal MaxAmount = 999_999_999_999.99m;

    /// <summary>Valor fora de [-<see cref="MaxAmount"/>, <see cref="MaxAmount"/>] (o negativo só vale no ajuste).</summary>
    public const string AmountOutOfRangeMessage = "Valor fora do limite permitido.";

    public const string OnlyPendingValuesMessage = "Só um lançamento previsto pode ter valor, data ou fonte alterados. Corrija um confirmado com estorno.";

    public const string OnlyPendingIsConfirmedMessage = "Só um lançamento previsto pode ser confirmado.";

    public const string CanceledIsFinalMessage = "Lançamento cancelado não pode ser alterado.";

    public const string NoCategoryMessage = "Transferência e ajuste não têm categoria.";

    public const string PaymentHasNoCategoryMessage = "Pagamento de fatura não tem categoria: a despesa é a compra no cartão.";

    public Guid UserId { get; private set; }

    Guid? IUserOwned.UserId => UserId;

    public TransactionType Type { get; private set; }

    public TransactionStatus Status { get; private set; }

    /// <summary>
    /// Valor em reais, com até 2 casas. Maior que zero, exceto no ajuste, que pode ser negativo (nunca zero).
    /// No estorno, é o mesmo valor do original: o sinal do efeito no saldo é que se inverte.
    /// </summary>
    public decimal Amount { get; private set; }

    /// <summary>Data em que o lançamento aconteceu (ou vai acontecer, se previsto).</summary>
    public DateOnly Date { get; private set; }

    public string? Description { get; private set; }

    /// <summary>Fonte do lançamento; na transferência, a origem.</summary>
    public Guid SourceId { get; private set; }

    /// <summary>Destino da transferência; <c>null</c> nos outros tipos.</summary>
    public Guid? DestinationSourceId { get; private set; }

    /// <summary>Categoria da receita ou despesa (do usuário ou global); <c>null</c> nos outros tipos.</summary>
    public Guid? CategoryId { get; private set; }

    /// <summary>Fatura paga; só no pagamento de fatura (e no estorno dele).</summary>
    public Guid? CardInvoiceId { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }

    public DateTimeOffset? CanceledAt { get; private set; }

    /// <summary>Lançamento que este estorna; <c>null</c> se este não é um estorno.</summary>
    public Guid? ReversalOfId { get; private set; }

    /// <summary>Quando este lançamento foi estornado; <c>null</c> se não foi.</summary>
    public DateTimeOffset? ReversedAt { get; private set; }

    public bool IsReversal => ReversalOfId is not null;

    public bool IsReversed => ReversedAt is not null;

    /// <summary>Usado pelo EF Core.</summary>
    private Transaction()
    {
    }

    private Transaction(Guid userId, TransactionType type, DateTimeOffset createdAt)
        : base(createdAt)
    {
        UserId = userId;
        Type = type;
    }

    // ---------- Criação ----------

    /// <summary>Receita ou despesa. Nasce confirmada; com <paramref name="pending"/>, prevista (pode ter data futura).</summary>
    public static Transaction CreateIncomeOrExpense(
        Guid userId, TransactionType type, FinancialSource source, Category category, Category? parent,
        decimal amount, DateOnly date, string? description, bool pending, DateOnly today, DateTimeOffset now)
    {
        if (type is not (TransactionType.Income or TransactionType.Expense))
        {
            throw new DomainException("Use este método só para receita ou despesa.");
        }

        var transaction = new Transaction(Guard.NotEmpty(userId, "Usuário"), type, now);
        transaction.SetSource(source);
        transaction.SetCategory(category, parent);
        transaction.SetValues(amount, date, description);
        transaction.SetInitialStatus(pending, today, now);
        return transaction;
    }

    /// <summary>Transferência entre duas fontes diferentes do usuário, sem categoria.</summary>
    public static Transaction CreateTransfer(
        Guid userId, FinancialSource source, FinancialSource destination,
        decimal amount, DateOnly date, string? description, bool pending, DateOnly today, DateTimeOffset now)
    {
        var transaction = new Transaction(Guard.NotEmpty(userId, "Usuário"), TransactionType.Transfer, now);
        transaction.SetSource(source);
        transaction.SetDestination(destination);
        transaction.SetValues(amount, date, description);
        transaction.SetInitialStatus(pending, today, now);
        return transaction;
    }

    /// <summary>Ajuste de saldo (ex.: saldo inicial), positivo ou negativo, sem categoria.</summary>
    public static Transaction CreateAdjustment(
        Guid userId, FinancialSource source,
        decimal amount, DateOnly date, string? description, bool pending, DateOnly today, DateTimeOffset now)
    {
        var transaction = new Transaction(Guard.NotEmpty(userId, "Usuário"), TransactionType.Adjustment, now);
        transaction.SetSource(source);
        transaction.SetValues(amount, date, description);
        transaction.SetInitialStatus(pending, today, now);
        return transaction;
    }

    /// <summary>
    /// Pagamento, total ou parcial, de uma fatura do cartão. <paramref name="remaining"/> é o que falta pagar nela.
    /// Nasce confirmado. É desfeito por <see cref="Reverse"/>, e a fatura volta a dever o valor.
    /// </summary>
    public static Transaction CreateCardPayment(
        CreditCard card, CardInvoice invoice, FinancialSource source, decimal amount, decimal remaining,
        DateOnly date, string? description, DateOnly today, DateTimeOffset now)
    {
        if (invoice.CardId != card.Id)
        {
            throw new DomainException("A fatura não é deste cartão.");
        }

        var transaction = new Transaction(card.UserId, TransactionType.CardPayment, now) { CardInvoiceId = invoice.Id };
        transaction.SetSource(source);
        transaction.SetValues(amount, date, description);
        invoice.EnsureCanReceivePayment(amount, remaining, date, today);
        transaction.SetInitialStatus(pending: false, today, now);
        card.RegisterOperation();
        return transaction;
    }

    // ---------- Caixinhas ----------

    /// <summary>
    /// Depósito numa caixinha: transferência da fonte para ela. Com <paramref name="pending"/> (depósito recorrente),
    /// nasce previsto, e a caixinha só muda quando ele for confirmado.
    /// </summary>
    public static Transaction CreateDeposit(
        SavingsBoxStatement box, FinancialSource source, decimal amount, DateOnly date, string? description,
        bool pending, DateOnly today, DateTimeOffset now)
    {
        box.EnsureOpen();
        box.Box.EnsureSourceAllowed(source);
        var transaction = CreateBoxEntry(TransactionType.Transfer, source, box.Account, amount, date, description, pending, today, now);
        if (!pending)
        {
            box.Receive();
        }

        return transaction;
    }

    /// <summary>Retirada: transferência da caixinha para a fonte, até o saldo. Nasce confirmada.</summary>
    public static Transaction CreateWithdrawal(
        SavingsBoxStatement box, FinancialSource destination, decimal amount, DateOnly date, string? description,
        DateOnly today, DateTimeOffset now)
    {
        box.EnsureOpen();
        box.Box.EnsureSourceAllowed(destination);
        var transaction = CreateBoxEntry(TransactionType.Transfer, box.Account, destination, amount, date, description, pending: false, today, now);
        box.TakeOut(amount, date);
        return transaction;
    }

    /// <summary>Transferência entre duas caixinhas do usuário: um lançamento só, que aparece no histórico das duas.</summary>
    public static Transaction CreateTransferBetweenBoxes(
        SavingsBoxStatement from, SavingsBoxStatement to, decimal amount, DateOnly date, string? description,
        DateOnly today, DateTimeOffset now)
    {
        if (from.Box.UserId != to.Box.UserId)
        {
            throw new DomainException("As caixinhas não são do mesmo usuário.");
        }

        if (from.Box.Id == to.Box.Id)
        {
            throw new DomainException("A caixinha de origem e a de destino devem ser diferentes.");
        }

        var transaction = CreateBoxEntry(TransactionType.Transfer, from.Account, to.Account, amount, date, description, pending: false, today, now);
        from.TakeOut(amount, date);
        to.Receive();
        return transaction;
    }

    /// <summary>
    /// Saldo inicial de dinheiro que não está em nenhuma fonte do PFM: um ajuste, fora de receitas e despesas. Se ele já
    /// está numa fonte, a abertura é um <see cref="CreateDeposit"/>, para não contar duas vezes.
    /// </summary>
    public static Transaction CreateBoxOpening(
        SavingsBoxStatement box, decimal amount, DateOnly date, string? description, DateOnly today, DateTimeOffset now)
    {
        if (amount <= 0m)
        {
            throw new DomainException("O valor deve ser maior que zero.");
        }

        var transaction = CreateBoxEntry(TransactionType.Adjustment, box.Account, null, amount, date, description, pending: false, today, now);
        box.Receive();
        return transaction;
    }

    private static Transaction CreateBoxEntry(
        TransactionType type, FinancialSource source, FinancialSource? destination, decimal amount, DateOnly date,
        string? description, bool pending, DateOnly today, DateTimeOffset now)
    {
        var transaction = new Transaction(source.UserId, type, now) { SourceId = source.Id, DestinationSourceId = destination?.Id };
        transaction.SetValues(amount, date, description);
        transaction.SetInitialStatus(pending, today, now);
        return transaction;
    }

    /// <summary>Edita um depósito previsto: valor, data, descrição e fonte de origem. A caixinha não muda.</summary>
    public void EditPendingDeposit(SavingsBoxStatement box, FinancialSource source, decimal amount, DateOnly date, string? description)
    {
        EnsureStatus(TransactionStatus.Pending, OnlyPendingValuesMessage);
        if (DestinationSourceId != box.Box.Id)
        {
            throw new DomainException("O depósito não é desta caixinha.");
        }

        box.EnsureOpen();
        box.Box.EnsureSourceAllowed(source);
        var (validAmount, text) = (EntryRules.ValidAmount(Type, amount), Text(description));
        (SourceId, Amount, Date, Description) = (source.Id, validAmount, date, text);
    }

    // ---------- Ciclo de vida ----------

    /// <summary>
    /// Confirma um previsto: passa a entrar no saldo. A data não pode ser futura (ajuste a data antes) e a fonte,
    /// e o destino da transferência, precisam estar ativas: fonte arquivada não confirma (decisão de 12/12).
    /// </summary>
    public void Confirm(FinancialSource source, FinancialSource? destination, DateOnly today, DateTimeOffset now)
    {
        EnsureStatus(TransactionStatus.Pending, OnlyPendingIsConfirmedMessage);
        EnsureSameSources(source, destination);
        EnsureUsable(source);
        if (destination is not null)
        {
            EnsureUsable(destination);
        }

        if (Date > today)
        {
            throw new DomainException("Lançamento com data futura não pode ser confirmado. Altere a data antes.");
        }

        Status = TransactionStatus.Confirmed;
        ConfirmedAt = now.ToUniversalTime();
    }

    /// <summary>Cancela um previsto (que nunca afetou o saldo). Vale mesmo com fonte ou categoria arquivada.</summary>
    public void Cancel(DateTimeOffset now)
    {
        EnsureStatus(TransactionStatus.Pending, "Só um lançamento previsto pode ser cancelado. Lançamento confirmado é estornado.");
        Status = TransactionStatus.Canceled;
        CanceledAt = now.ToUniversalTime();
    }

    /// <summary>
    /// Estorna um confirmado: devolve um lançamento novo, confirmado, com o mesmo tipo, valor, fontes e categoria,
    /// ligado a este e com efeito inverso no saldo. A data do estorno não pode ser futura nem anterior à do
    /// original. Vale mesmo com fonte ou categoria arquivada. Estorno não se estorna, e cada lançamento só uma vez.
    /// </summary>
    public Transaction Reverse(DateOnly date, string? description, DateOnly today, DateTimeOffset now)
    {
        EnsureStatus(TransactionStatus.Confirmed, "Só um lançamento confirmado pode ser estornado. Lançamento previsto é cancelado.");
        if (IsReversal)
        {
            throw new DomainException("Um estorno não pode ser estornado.");
        }

        if (IsReversed)
        {
            throw new DomainException("O lançamento já foi estornado.");
        }

        if (date > today)
        {
            throw new DomainException("A data do estorno não pode ser futura.");
        }

        if (date < Date)
        {
            throw new DomainException("A data do estorno não pode ser anterior à do lançamento.");
        }

        var reversal = new Transaction(UserId, Type, now)
        {
            Amount = Amount,
            Date = date,
            Description = Text(description) ?? Description,
            SourceId = SourceId,
            DestinationSourceId = DestinationSourceId,
            CategoryId = CategoryId,
            CardInvoiceId = CardInvoiceId,
            Status = TransactionStatus.Confirmed,
            ConfirmedAt = now.ToUniversalTime(),
            ReversalOfId = Id,
        };

        ReversedAt = now.ToUniversalTime();
        return reversal;
    }

    // ---------- Edição ----------

    /// <summary>
    /// Edita um previsto: valor, data, descrição, fonte(s) e, em receita ou despesa, categoria. O tipo não muda.
    /// As regras da criação valem de novo (fonte e categoria utilizáveis, categoria do tipo certo).
    /// </summary>
    public void EditPending(
        FinancialSource source, FinancialSource? destination, Category? category, Category? parent,
        decimal amount, DateOnly date, string? description)
    {
        EnsureStatus(TransactionStatus.Pending, OnlyPendingValuesMessage);

        // Tudo ou nada: se alguma regra falhar, o lançamento volta como estava.
        var before = (SourceId, DestinationSourceId, CategoryId, Amount, Date, Description);
        try
        {
            ApplyPendingEdit(source, destination, category, parent, amount, date, description);
        }
        catch (DomainException)
        {
            (SourceId, DestinationSourceId, CategoryId, Amount, Date, Description) = before;
            throw;
        }
    }

    private void ApplyPendingEdit(
        FinancialSource source, FinancialSource? destination, Category? category, Category? parent,
        decimal amount, DateOnly date, string? description)
    {
        DestinationSourceId = null; // permite trocar origem e destino entre si
        SetSource(source);
        if (Type == TransactionType.Transfer)
        {
            SetDestination(destination ?? throw new DomainException("Informe a fonte de destino da transferência."));
        }
        else if (destination is not null)
        {
            throw new DomainException("Só transferência tem fonte de destino.");
        }

        if (Type is TransactionType.Income or TransactionType.Expense)
        {
            SetCategory(category ?? throw new DomainException("Categoria é obrigatória."), parent);
        }
        else if (category is not null)
        {
            throw new DomainException(NoCategoryMessage);
        }

        SetValues(amount, date, description);
    }

    /// <summary>Muda a descrição de um previsto ou confirmado (não altera o saldo). Cancelado não muda.</summary>
    public void Describe(string? description)
    {
        if (Status == TransactionStatus.Canceled)
        {
            throw new DomainException(CanceledIsFinalMessage);
        }

        Description = Text(description);
    }

    /// <summary>
    /// Muda a categoria de uma receita ou despesa confirmada (correção de classificação, sem mexer no saldo).
    /// Estorno e lançamento estornado ficam com a categoria do par.
    /// </summary>
    public void Recategorize(Category category, Category? parent)
    {
        if (Type is not (TransactionType.Income or TransactionType.Expense))
        {
            throw new DomainException(Type == TransactionType.CardPayment ? PaymentHasNoCategoryMessage : NoCategoryMessage);
        }

        EnsureStatus(TransactionStatus.Confirmed, "Use a edição do lançamento previsto para mudar a categoria.");
        if (IsReversal || IsReversed)
        {
            throw new DomainException("A categoria de um lançamento estornado (ou de um estorno) não pode mudar.");
        }

        SetCategory(category, parent);
    }

    // ---------- Saldo ----------

    /// <summary>
    /// Quanto este lançamento soma (ou subtrai) no saldo da fonte: zero se não estiver confirmado ou não
    /// envolver a fonte. Receita e ajuste somam o valor; despesa e pagamento de fatura subtraem; transferência subtrai da origem e soma
    /// no destino. O estorno tem o efeito inverso do original.
    /// </summary>
    public decimal BalanceEffectOn(Guid sourceId)
    {
        if (Status != TransactionStatus.Confirmed)
        {
            return 0m;
        }

        var effect = Type switch
        {
            TransactionType.Income or TransactionType.Adjustment when sourceId == SourceId => Amount,
            TransactionType.Expense or TransactionType.CardPayment when sourceId == SourceId => -Amount,
            TransactionType.Transfer when sourceId == SourceId => -Amount,
            TransactionType.Transfer when sourceId == DestinationSourceId => Amount,
            _ => 0m,
        };

        return IsReversal ? -effect : effect;
    }

    // ---------- Regras internas ----------

    private void SetSource(FinancialSource source)
    {
        EntryRules.EnsureSourceUsable(UserId, source);
        if (DestinationSourceId == source.Id)
        {
            throw new DomainException("A fonte de origem e a de destino devem ser diferentes.");
        }

        SourceId = source.Id;
    }

    private void SetDestination(FinancialSource destination)
    {
        EntryRules.EnsureSourceUsable(UserId, destination);
        if (destination.Id == SourceId)
        {
            throw new DomainException("A fonte de origem e a de destino devem ser diferentes.");
        }

        DestinationSourceId = destination.Id;
    }

    private void SetCategory(Category category, Category? parent) =>
        CategoryId = EntryRules.EnsureCategoryUsable(UserId, Type, category, parent);

    private void SetValues(decimal amount, DateOnly date, string? description)
    {
        Amount = EntryRules.ValidAmount(Type, amount);
        Date = date;
        Description = Text(description);
    }

    private void SetInitialStatus(bool pending, DateOnly today, DateTimeOffset now)
    {
        if (pending)
        {
            Status = TransactionStatus.Pending;
            return;
        }

        if (Date > today)
        {
            throw new DomainException("Lançamento com data futura só pode ser criado como previsto.");
        }

        Status = TransactionStatus.Confirmed;
        ConfirmedAt = now.ToUniversalTime();
    }

    private static void EnsureUsable(FinancialSource source) => EntryRules.EnsureUsable(source);

    private void EnsureSameSources(FinancialSource source, FinancialSource? destination)
    {
        if (source.Id != SourceId || destination?.Id != DestinationSourceId)
        {
            throw new DomainException("Informe as fontes deste lançamento.");
        }
    }

    private void EnsureStatus(TransactionStatus expected, string message)
    {
        if (Status != expected)
        {
            throw new DomainException(message);
        }
    }

    /// <summary>Descrição opcional: NFC, sem espaços nas pontas, vazia vira <c>null</c>, até 200 caracteres.</summary>
    private static string? Text(string? value) => EntryRules.Text(value);
}
