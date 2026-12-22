using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.FinancialSources;
using PFM.Application.Transactions;
using PFM.Domain.Accounts;
using PFM.Domain.Common;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Application.SavingsBoxes;

/// <summary>
/// Casos de uso das caixinhas. Todo movimento é um lançamento comum, preparado pelo <see cref="TransactionService"/> e
/// gravado junto com a caixinha num único SaveChanges; é desfeito pelo estorno de lançamento que já existe. O depósito
/// recorrente é do módulo de recorrências. Caixinha de outro usuário não aparece (404).
/// </summary>
public sealed class SavingsBoxService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TransactionService transactions,
    TimeProvider timeProvider,
    IValidator<CreateSavingsBoxRequest> createValidator,
    IValidator<UpdateSavingsBoxRequest> updateValidator,
    IValidator<DepositRequest> depositValidator,
    IValidator<WithdrawRequest> withdrawValidator,
    IValidator<TransferToBoxRequest> transferValidator,
    IValidator<SavingsMovementQuery> queryValidator)
{
    public const string OpeningDescription = "Saldo inicial";

    public const string ReopenNameTakenMessage =
        "Já existe uma fonte financeira ou caixinha ativa com esse nome. Renomeie a outra antes de reabrir esta caixinha.";

    // ---------- Consultas ----------

    /// <summary>Em ordem de nome; as encerradas só com <paramref name="includeClosed"/>.</summary>
    public async Task<IReadOnlyList<SavingsBoxResponse>> ListAsync(bool includeClosed, CancellationToken cancellationToken = default)
    {
        var boxes = await db.SavingsBoxes.AsNoTracking()
            .Join(db.FinancialSources, b => b.Id, s => s.Id, (box, account) => new { Box = box, Account = account })
            .Where(x => includeClosed || x.Account.ArchivedAt == null)
            .OrderBy(x => x.Account.Name).ThenBy(x => x.Box.CreatedAt)
            .ToListAsync(cancellationToken);
        var balances = await SourceBalances.ComputeAsync(db, sourceId: null, until: null, cancellationToken);
        return boxes.Select(x => SavingsBoxResponse.From(x.Box, x.Account, balances.GetValueOrDefault(x.Box.Id))).ToList();
    }

    public async Task<SavingsBoxResponse> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var found = await db.SavingsBoxes.AsNoTracking()
            .Where(b => b.Id == id)
            .Join(db.FinancialSources, b => b.Id, s => s.Id, (box, account) => new { Box = box, Account = account })
            .SingleOrDefaultAsync(cancellationToken) ?? throw new NotFoundException(SavingsBoxStatements.NotFoundMessage);
        return SavingsBoxResponse.From(found.Box, found.Account, await SourceBalances.OfAsync(db, id, until: null, cancellationToken));
    }

    /// <summary>
    /// Histórico, do mais recente para o mais antigo: tudo o que entrou e saiu, os estornos e os depósitos previstos e
    /// cancelados. Vale também para a encerrada.
    /// </summary>
    public async Task<PagedResponse<SavingsMovementResponse>> MovementsAsync(
        Guid id, SavingsMovementQuery query, CancellationToken cancellationToken = default)
    {
        await queryValidator.ValidateAndThrowAsync(query, cancellationToken);
        var opening = await db.SavingsBoxes.AsNoTracking().Where(b => b.Id == id)
            .Select(b => new { b.OpeningTransactionId }).SingleOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException(SavingsBoxStatements.NotFoundMessage);

        var entries = db.Transactions.AsNoTracking().Where(t => t.SourceId == id || t.DestinationSourceId == id);
        if (query.From is DateOnly from)
        {
            entries = entries.Where(t => t.Date >= from);
        }

        if (query.To is DateOnly to)
        {
            entries = entries.Where(t => t.Date <= to);
        }

        var total = await entries.CountAsync(cancellationToken);
        var page = await entries
            .OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var otherIds = page.Select(t => OtherSide(t, id)).OfType<Guid>().Distinct().ToList();
        var others = await db.FinancialSources.AsNoTracking()
            .Where(s => otherIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, cancellationToken);
        var items = page.Select(t => Movement(t, id, opening.OpeningTransactionId, others)).ToList();
        return new PagedResponse<SavingsMovementResponse>(items, query.Page, query.PageSize, total);
    }

    /// <summary>Encerramentos, do mais recente para o mais antigo, com a data de reabertura de cada um.</summary>
    public async Task<IReadOnlyList<SavingsBoxClosureResponse>> ClosuresAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!await db.SavingsBoxes.AnyAsync(b => b.Id == id, cancellationToken))
        {
            throw new NotFoundException(SavingsBoxStatements.NotFoundMessage);
        }

        return await db.SavingsBoxClosures.AsNoTracking().Where(c => c.SavingsBoxId == id)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new SavingsBoxClosureResponse(c.CreatedAt, c.ReopenedAt))
            .ToListAsync(cancellationToken);
    }

    // ---------- Cadastro ----------

    /// <summary>Cria a caixinha, a fonte que guarda o dinheiro e, se houver, o lançamento do saldo inicial: tudo ou nada.</summary>
    public async Task<SavingsBoxResponse> CreateAsync(CreateSavingsBoxRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var userId = currentUser.UserId ?? throw new InvalidOperationException("Caixinha sem usuário autenticado.");
        var linked = request.LinkedSourceId is Guid linkedId ? await transactions.SourceAsync(linkedId, cancellationToken) : null;
        var (box, account) = SavingsBox.Create(
            userId, request.Name!, request.Purpose, request.TargetAmount, request.Deadline, linked, today, now);
        await FinancialSourceService.EnsureNameIsFreeAsync(
            db, account.Name, exceptId: null, FinancialSourceService.DuplicateNameMessage, cancellationToken);

        db.FinancialSources.Add(account);
        db.SavingsBoxes.Add(box);
        var balance = request.InitialBalance ?? 0m;
        if (balance > 0m)
        {
            var statement = new SavingsBoxStatement(box, account, []);
            var date = request.InitialBalanceDate ?? today;
            var opening = request.InitialBalanceOutsideSources == true
                ? transactions.PrepareBoxOpening(statement, balance, date, OpeningDescription)
                : await transactions.PrepareDepositAsync(statement, request.InitialBalanceSourceId, balance, date,
                    OpeningDescription, pending: false, cancellationToken);
            box.RegisterOpening(opening);
        }

        await db.SaveChangesAsync(cancellationToken);
        return SavingsBoxResponse.From(box, account, balance);
    }

    public async Task<SavingsBoxResponse> UpdateAsync(Guid id, UpdateSavingsBoxRequest request, CancellationToken cancellationToken = default)
    {
        await updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var statement = await SavingsBoxStatements.FindAsync(db, id, cancellationToken);
        statement.EnsureOpen();
        var (box, account) = (statement.Box, statement.Account);
        if (request.Name is not null)
        {
            account.Rename(request.Name);
            await FinancialSourceService.EnsureNameIsFreeAsync(
                db, account.Name, exceptId: id, FinancialSourceService.DuplicateNameMessage, cancellationToken);
        }

        if (request.Purpose is not null)
        {
            box.DescribePurpose(request.Purpose);
        }

        if (request.TargetAmount is not null || request.RemoveTarget == true)
        {
            box.SetTarget(request.TargetAmount);
        }

        if (request.Deadline is not null || request.RemoveDeadline == true)
        {
            box.SetDeadline(request.Deadline, Clock().Today);
        }

        await db.SaveChangesAsync(cancellationToken);
        return SavingsBoxResponse.From(box, account, statement.Balance);
    }

    /// <summary>Encerra. Exige saldo zero, nenhum depósito previsto e nenhuma recorrência em vigor.</summary>
    public async Task<SavingsBoxResponse> CloseAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var statement = await SavingsBoxStatements.FindAsync(db, id, cancellationToken);
        var upcoming = await db.Recurrences.AnyAsync(r => r.SavingsBoxId == id && r.Status != RecurrenceStatus.Ended, cancellationToken)
            || await db.Transactions.AnyAsync(t => t.DestinationSourceId == id && t.Status == TransactionStatus.Pending, cancellationToken);
        db.SavingsBoxClosures.Add(statement.Close(upcoming, timeProvider.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        return SavingsBoxResponse.From(statement.Box, statement.Account, statement.Balance);
    }

    /// <summary>
    /// Reabre: volta a aceitar movimentos, edição e estornos. Não cria lançamento, e o encerramento desfeito fica no
    /// histórico. O nome precisa continuar livre, como ao reativar uma fonte.
    /// </summary>
    public async Task<SavingsBoxResponse> ReopenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var statement = await SavingsBoxStatements.FindAsync(db, id, cancellationToken);
        var closure = await db.SavingsBoxClosures.SingleOrDefaultAsync(c => c.SavingsBoxId == id && c.ReopenedAt == null, cancellationToken)
            ?? throw new DomainException(SavingsBoxStatement.NotClosedMessage);
        statement.Reopen(closure, timeProvider.GetUtcNow());
        await FinancialSourceService.EnsureNameIsFreeAsync(
            db, statement.Account.Name, exceptId: id, ReopenNameTakenMessage, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return SavingsBoxResponse.From(statement.Box, statement.Account, statement.Balance);
    }

    // ---------- Movimentações ----------

    public async Task<SavingsOperationResponse> DepositAsync(Guid id, DepositRequest request, CancellationToken cancellationToken = default)
    {
        await depositValidator.ValidateAndThrowAsync(request, cancellationToken);
        var statement = await SavingsBoxStatements.FindAsync(db, id, cancellationToken);
        var deposit = await transactions.PrepareDepositAsync(statement, request.SourceId, request.Amount!.Value,
            request.Date ?? Clock().Today, request.Description, pending: false, cancellationToken);
        return await SaveAsync(deposit, id, destinationBoxId: null, cancellationToken);
    }

    public async Task<SavingsOperationResponse> WithdrawAsync(Guid id, WithdrawRequest request, CancellationToken cancellationToken = default)
    {
        await withdrawValidator.ValidateAndThrowAsync(request, cancellationToken);
        var statement = await SavingsBoxStatements.FindAsync(db, id, cancellationToken);
        var withdrawal = await transactions.PrepareWithdrawalAsync(statement, request.SourceId, request.Amount,
            request.Date ?? Clock().Today, request.Description, cancellationToken);
        return await SaveAsync(withdrawal, id, destinationBoxId: null, cancellationToken);
    }

    public async Task<SavingsOperationResponse> TransferAsync(Guid id, TransferToBoxRequest request, CancellationToken cancellationToken = default)
    {
        await transferValidator.ValidateAndThrowAsync(request, cancellationToken);
        var destinationId = request.DestinationBoxId!.Value;
        var statements = await SavingsBoxStatements.LoadAsync(db, [id, destinationId], cancellationToken);
        var from = statements.GetValueOrDefault(id) ?? throw new NotFoundException(SavingsBoxStatements.NotFoundMessage);
        var to = statements.GetValueOrDefault(destinationId) ?? throw new NotFoundException("Caixinha de destino não encontrada.");
        var transfer = transactions.PrepareTransferBetweenBoxes(from, to, request.Amount, request.Date ?? Clock().Today, request.Description);
        return await SaveAsync(transfer, id, destinationId, cancellationToken);
    }

    // ---------- Apoio ----------

    private async Task<SavingsOperationResponse> SaveAsync(Transaction entry, Guid boxId, Guid? destinationBoxId, CancellationToken cancellationToken)
    {
        await db.SaveChangesAsync(cancellationToken);
        return new SavingsOperationResponse(entry.Id, await GetAsync(boxId, cancellationToken),
            destinationBoxId is Guid other ? await GetAsync(other, cancellationToken) : null);
    }

    private static Guid? OtherSide(Transaction entry, Guid boxId) => entry.DestinationSourceId == boxId ? entry.SourceId : entry.DestinationSourceId;

    private static SavingsMovementResponse Movement(
        Transaction entry, Guid boxId, Guid? openingId, Dictionary<Guid, FinancialSource> others)
    {
        var enters = entry.DestinationSourceId == boxId || entry.Type == TransactionType.Adjustment;
        var other = OtherSide(entry, boxId) is Guid otherId ? others[otherId] : null;
        var kind = openingId is not null && (entry.Id == openingId || entry.ReversalOfId == openingId) ? SavingsMovementKind.Opening
            : other?.IsSavingsBox == true ? (enters ? SavingsMovementKind.TransferIn : SavingsMovementKind.TransferOut)
            : enters ? SavingsMovementKind.Deposit : SavingsMovementKind.Withdrawal;
        return new SavingsMovementResponse(entry.Id, kind, entry.Status, enters != entry.IsReversal ? entry.Amount : -entry.Amount,
            entry.Date, entry.Description, other is null ? null : new SavingsCounterpart(other.Id, other.Name, other.IsSavingsBox),
            entry.ReversalOfId, entry.ReversedAt, entry.CreatedAt);
    }

    private (DateOnly Today, DateTimeOffset Now) Clock() => (BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());
}
