using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.CreditCards;
using PFM.Application.SavingsBoxes;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.CreditCards;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Application.Transactions;

/// <summary>
/// Casos de uso dos lançamentos. As regras estão no domínio (<see cref="Transaction"/>); aqui só se carregam as
/// entidades envolvidas e se calcula o "hoje" no horário de Brasília.
/// <para>
/// Isolamento: o lançamento, a fonte e a categoria de outro usuário não são encontrados pelo filtro global
/// e viram 404, em todas as operações. O banco garante o mesmo dono do lançamento e da fonte (FK composta).
/// </para>
/// </summary>
public sealed class TransactionService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IValidator<CreateTransactionRequest> createValidator,
    IValidator<UpdateTransactionRequest> updateValidator,
    IValidator<ReverseTransactionRequest> reverseValidator,
    IValidator<TransactionQuery> queryValidator)
{
    /// <summary>
    /// Lançamentos do período (inclusive), do mais recente para o mais antigo. Filtro por fonte pega origem e
    /// destino; por categoria principal, inclui as subcategorias dela.
    /// </summary>
    public async Task<PagedResponse<TransactionResponse>> ListAsync(TransactionQuery query, CancellationToken cancellationToken = default)
    {
        await queryValidator.ValidateAndThrowAsync(query, cancellationToken);

        var transactions = db.Transactions.AsNoTracking()
            .Where(t => t.Date >= query.From!.Value && t.Date <= query.To!.Value);

        if (query.SourceId is Guid sourceId)
        {
            transactions = transactions.Where(t => t.SourceId == sourceId || t.DestinationSourceId == sourceId);
        }

        if (query.CategoryId is Guid categoryId)
        {
            var categoryIds = db.Categories.Where(c => c.Id == categoryId || c.ParentId == categoryId).Select(c => c.Id);
            transactions = transactions.Where(t => t.CategoryId != null && categoryIds.Contains(t.CategoryId.Value));
        }

        if (query.Type is TransactionType type)
        {
            transactions = transactions.Where(t => t.Type == type);
        }

        if (query.Status is TransactionStatus status)
        {
            transactions = transactions.Where(t => t.Status == status);
        }

        var total = await transactions.CountAsync(cancellationToken);
        var page = await transactions
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        return new PagedResponse<TransactionResponse>(page.Select(TransactionResponse.From).ToList(), query.Page, query.PageSize, total);
    }

    public async Task<TransactionResponse> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        TransactionResponse.From(await FindAsync(id, cancellationToken, tracking: false));

    public async Task<TransactionResponse> CreateAsync(CreateTransactionRequest request, CancellationToken cancellationToken = default)
    {
        var transaction = await PrepareCreateAsync(request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TransactionResponse.From(transaction);
    }

    /// <summary>
    /// Tudo o que o <see cref="CreateAsync"/> faz, menos gravar: valida, carrega fonte e categoria, aplica o
    /// domínio e deixa o lançamento novo no contexto. Para quem precisa gravar junto com outras mudanças
    /// (ex.: geração de recorrências) num único SaveChanges, sem um segundo caminho de regra.
    /// </summary>
    internal async Task<Transaction> PrepareCreateAsync(CreateTransactionRequest request, CancellationToken cancellationToken)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var userId = UserId();
        var source = await SourceAsync(request.SourceId!.Value, cancellationToken);
        var pending = request.Pending ?? false;
        var amount = request.Amount!.Value;
        var date = request.Date!.Value;

        var transaction = request.Type!.Value switch
        {
            TransactionType.Transfer => Transaction.CreateTransfer(userId, source,
                await SourceAsync(request.DestinationSourceId!.Value, cancellationToken),
                amount, date, request.Description, pending, today, now),
            TransactionType.Adjustment => Transaction.CreateAdjustment(userId, source, amount, date, request.Description, pending, today, now),
            var type => await CreateIncomeOrExpenseAsync(userId, type, source, request, today, now, cancellationToken),
        };

        db.Transactions.Add(transaction);
        return transaction;
    }

    /// <summary>
    /// Prepara, sem gravar, o pagamento de uma fatura (ver <see cref="PrepareCreateAsync"/>). Quem chama já validou o
    /// pedido, carregou o cartão no mesmo contexto e grava os dois juntos.
    /// </summary>
    internal async Task<Transaction> PrepareCardPaymentAsync(
        CreditCard card, InvoiceAmounts invoice, PayCardInvoiceRequest request, CancellationToken cancellationToken)
    {
        var (today, now) = Clock();
        var source = await SourceAsync(request.SourceId!.Value, cancellationToken);
        var payment = Transaction.CreateCardPayment(card, invoice.Invoice, source, request.Amount!.Value, invoice.Remaining,
            request.Date ?? today, request.Description, today, now);

        db.Transactions.Add(payment);
        return payment;
    }

    // ---------- Caixinhas (preparam sem gravar, ver PrepareCreateAsync) ----------

    /// <summary>Depósito na caixinha. Sem fonte, usa a vinculada; na independente, a fonte é obrigatória.</summary>
    internal async Task<Transaction> PrepareDepositAsync(
        SavingsBoxStatement box, Guid? sourceId, decimal amount, DateOnly date, string? description, bool pending, CancellationToken cancellationToken)
    {
        var (today, now) = Clock();
        var source = await BoxSourceAsync(box, sourceId, cancellationToken);
        return Add(Transaction.CreateDeposit(box, source, amount, date, description, pending, today, now));
    }

    /// <summary>Retirada para a fonte (mesma regra de fonte do depósito). Sem valor, tudo o que há na data.</summary>
    internal async Task<Transaction> PrepareWithdrawalAsync(
        SavingsBoxStatement box, Guid? sourceId, decimal? amount, DateOnly date, string? description, CancellationToken cancellationToken)
    {
        box.EnsureOpen();
        var (today, now) = Clock();
        var source = await BoxSourceAsync(box, sourceId, cancellationToken);
        return Add(Transaction.CreateWithdrawal(box, source, amount ?? box.AllAvailableOn(date), date, description, today, now));
    }

    internal Transaction PrepareTransferBetweenBoxes(
        SavingsBoxStatement from, SavingsBoxStatement to, decimal? amount, DateOnly date, string? description)
    {
        from.EnsureOpen();
        var (today, now) = Clock();
        return Add(Transaction.CreateTransferBetweenBoxes(from, to, amount ?? from.AllAvailableOn(date), date, description, today, now));
    }

    internal Transaction PrepareBoxOpening(SavingsBoxStatement box, decimal amount, DateOnly date, string? description)
    {
        var (today, now) = Clock();
        return Add(Transaction.CreateBoxOpening(box, amount, date, description, today, now));
    }

    /// <summary>A fonte pedida ou, sem ela, a vinculada à caixinha.</summary>
    internal async Task<FinancialSource> BoxSourceAsync(SavingsBoxStatement box, Guid? sourceId, CancellationToken cancellationToken) =>
        await SourceAsync(sourceId ?? box.Box.LinkedSourceId
            ?? throw new ValidationException([new ValidationFailure("SourceId", "Fonte é obrigatória na caixinha independente.")]), cancellationToken);

    private Transaction Add(Transaction transaction)
    {
        db.Transactions.Add(transaction);
        return transaction;
    }

    /// <summary>As caixinhas que o lançamento movimenta (nenhuma, na maioria deles).</summary>
    private async Task<Dictionary<Guid, SavingsBoxStatement>> BoxesOfAsync(Transaction transaction, CancellationToken cancellationToken) =>
        transaction.Type is TransactionType.Transfer or TransactionType.Adjustment
            ? await SavingsBoxStatements.LoadAsync(db, [transaction.SourceId, transaction.DestinationSourceId ?? transaction.SourceId], cancellationToken)
            : [];

    // ---------- Edição e ciclo de vida ----------

    /// <summary>
    /// Previsto: só a descrição → muda só o texto, sem recarregar fonte e categoria (que podem estar arquivadas:
    /// correção textual de lançamento antigo). Qualquer campo financeiro (valor, data, fontes, categoria) → aplica
    /// os campos enviados sobre os atuais e revalida tudo, inclusive se fontes e categoria estão utilizáveis.
    /// Confirmado: só descrição e categoria (valor, data ou fonte enviados → 422, corrija com estorno).
    /// Cancelado: nada muda.
    /// </summary>
    public async Task<TransactionResponse> UpdateAsync(Guid id, UpdateTransactionRequest request, CancellationToken cancellationToken = default)
    {
        var transaction = await PrepareUpdateAsync(id, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TransactionResponse.From(transaction);
    }

    /// <summary>Tudo o que o <see cref="UpdateAsync"/> faz, menos gravar (ver <see cref="PrepareCreateAsync"/>).</summary>
    internal async Task<Transaction> PrepareUpdateAsync(Guid id, UpdateTransactionRequest request, CancellationToken cancellationToken)
    {
        await updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var transaction = await FindAsync(id, cancellationToken);
        var changesValues = request.Amount is not null || request.Date is not null
            || request.SourceId is not null || request.DestinationSourceId is not null;

        if (transaction.Status == TransactionStatus.Pending && !changesValues && request.CategoryId is null)
        {
            // O validador garante ao menos um campo: aqui é só a descrição.
            transaction.Describe(request.Description);
        }
        else if (transaction.Status == TransactionStatus.Pending
            && (await BoxesOfAsync(transaction, cancellationToken)).Values.SingleOrDefault() is { } box)
        {
            // Depósito previsto: só a caixinha recebe, então o único lado que pode mudar é a fonte.
            if (request.CategoryId is not null)
            {
                throw new DomainException(Transaction.NoCategoryMessage);
            }

            if (request.DestinationSourceId is Guid other && other != box.Box.Id)
            {
                throw new DomainException("A caixinha de um depósito previsto não muda. Cancele e registre em outra.");
            }

            var source = await SourceAsync(request.SourceId ?? transaction.SourceId, cancellationToken);
            transaction.EditPendingDeposit(box, source, request.Amount ?? transaction.Amount,
                request.Date ?? transaction.Date, request.Description ?? transaction.Description);
        }
        else if (transaction.Status == TransactionStatus.Pending)
        {
            var source = await SourceAsync(request.SourceId ?? transaction.SourceId, cancellationToken);
            var destinationId = request.DestinationSourceId ?? transaction.DestinationSourceId;
            var destination = destinationId is Guid d ? await SourceAsync(d, cancellationToken) : null;
            var categoryId = request.CategoryId ?? transaction.CategoryId;
            var (category, parent) = categoryId is Guid c ? await CategoryAsync(c, cancellationToken) : (null, null);

            transaction.EditPending(source, destination, category, parent,
                request.Amount ?? transaction.Amount, request.Date ?? transaction.Date,
                request.Description ?? transaction.Description);
        }
        else if (transaction.Status == TransactionStatus.Canceled)
        {
            throw new DomainException(Transaction.CanceledIsFinalMessage);
        }
        else
        {
            if (changesValues)
            {
                throw new DomainException(Transaction.OnlyPendingValuesMessage);
            }

            if (request.Description is not null)
            {
                transaction.Describe(request.Description);
            }

            if (request.CategoryId is Guid categoryId)
            {
                var (category, parent) = await CategoryAsync(categoryId, cancellationToken);
                transaction.Recategorize(category, parent);
            }
        }

        return transaction;
    }

    public async Task<TransactionResponse> ConfirmAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var transaction = await FindAsync(id, cancellationToken);
        if (transaction.Status != TransactionStatus.Pending)
        {
            throw new DomainException(Transaction.OnlyPendingIsConfirmedMessage);
        }

        // Previsto que envolve caixinha é sempre um depósito nela: a origem é uma fonte comum.
        var (today, now) = Clock();
        var source = await SourceAsync(transaction.SourceId, cancellationToken);
        var box = (await BoxesOfAsync(transaction, cancellationToken)).Values.SingleOrDefault();
        var destination = box is not null ? box.Account
            : transaction.DestinationSourceId is Guid d ? await SourceAsync(d, cancellationToken) : null;

        box?.Receive();
        transaction.Confirm(source, destination, today, now);
        await db.SaveChangesAsync(cancellationToken);
        return TransactionResponse.From(transaction);
    }

    public async Task<TransactionResponse> CancelAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var transaction = await PrepareCancelAsync(id, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return TransactionResponse.From(transaction);
    }

    /// <summary>Tudo o que o <see cref="CancelAsync"/> faz, menos gravar (ver <see cref="PrepareCreateAsync"/>).</summary>
    internal async Task<Transaction> PrepareCancelAsync(Guid id, CancellationToken cancellationToken)
    {
        var transaction = await FindAsync(id, cancellationToken);
        transaction.Cancel(timeProvider.GetUtcNow());
        return transaction;
    }

    /// <summary>
    /// Estorna um confirmado e devolve o estorno (lançamento novo, ligado ao original). O estorno de um pagamento de
    /// fatura volta a ocupar o limite: o cartão é alterado na mesma gravação, como em toda operação dele, e a disputa
    /// com uma compra, um pagamento ou um estorno de compra dá 409 (<see cref="CreditCard.RegisterOperation"/>).
    /// </summary>
    public async Task<TransactionResponse> ReverseAsync(Guid id, ReverseTransactionRequest request, CancellationToken cancellationToken = default)
    {
        await reverseValidator.ValidateAndThrowAsync(request, cancellationToken);

        var transaction = await FindAsync(id, cancellationToken);
        var (today, now) = Clock();
        var reversal = transaction.Reverse(request.Date ?? today, request.Description, today, now);

        if (transaction.CardInvoiceId is Guid invoiceId)
        {
            var card = await db.CreditCards.SingleAsync(
                c => db.CardInvoices.Any(i => i.Id == invoiceId && i.CardId == c.Id), cancellationToken);
            card.RegisterOperation();
        }

        // Caixinha: o estorno também é um movimento dela. Precisa estar aberta (a encerrada é reaberta antes, para o
        // dinheiro nunca ficar numa caixinha que não se movimenta) e ter saldo para o que sai.
        foreach (var (boxId, box) in await BoxesOfAsync(transaction, cancellationToken))
        {
            var effect = reversal.BalanceEffectOn(boxId);
            if (effect < 0m)
            {
                box.TakeOut(-effect, reversal.Date);
            }
            else
            {
                box.Receive();
            }
        }

        // Pagamento de parcelas: o estorno reabre só as que este lançamento quitou, e disputa com as outras operações do
        // compromisso (409), como no cartão.
        var plan = await db.InstallmentPlans.SingleOrDefaultAsync(
            p => db.InstallmentPayments.Any(x => x.TransactionId == id && x.PlanId == p.Id), cancellationToken);
        plan?.RegisterOperation();

        db.Transactions.Add(reversal);
        await db.SaveChangesAsync(cancellationToken);
        return TransactionResponse.From(reversal);
    }

    private async Task<Transaction> CreateIncomeOrExpenseAsync(
        Guid userId, TransactionType type, FinancialSource source, CreateTransactionRequest request,
        DateOnly today, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (category, parent) = await CategoryAsync(request.CategoryId!.Value, cancellationToken);
        return Transaction.CreateIncomeOrExpense(userId, type, source, category, parent,
            request.Amount!.Value, request.Date!.Value, request.Description, request.Pending ?? false, today, now);
    }

    private async Task<Transaction> FindAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.Transactions : db.Transactions.AsNoTracking();
        return await query.SingleOrDefaultAsync(t => t.Id == id, cancellationToken) ?? throw new NotFoundException();
    }

    /// <summary>
    /// Fonte comum do usuário (a de outro usuário não aparece: 404). Caixinha também não: fora das rotas dela, nenhum
    /// módulo pode usá-la como fonte.
    /// </summary>
    internal async Task<FinancialSource> SourceAsync(Guid id, CancellationToken cancellationToken) =>
        await db.FinancialSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && s.Type != FinancialSourceType.SavingsBox, cancellationToken)
        ?? throw new NotFoundException("Fonte financeira não encontrada.");

    /// <summary>Categoria visível (do usuário ou global) e, se for subcategoria, a principal dela.</summary>
    internal async Task<(Category Category, Category? Parent)> CategoryAsync(Guid id, CancellationToken cancellationToken)
    {
        var category = await db.Categories.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new NotFoundException("Categoria não encontrada.");
        var parent = category.ParentId is Guid parentId
            ? await db.Categories.AsNoTracking().SingleAsync(c => c.Id == parentId, cancellationToken)
            : null;
        return (category, parent);
    }

    private (DateOnly Today, DateTimeOffset Now) Clock() => (BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());

    private Guid UserId() => currentUser.UserId
        ?? throw new InvalidOperationException("Lançamento sem usuário autenticado.");
}
