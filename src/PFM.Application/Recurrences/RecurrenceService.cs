using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.SavingsBoxes;
using PFM.Application.Transactions;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Application.Recurrences;

/// <summary>
/// Casos de uso das recorrências e das ocorrências. As regras da recorrência estão no domínio
/// (<see cref="Recurrence"/>); as do lançamento gerado continuam todas no fluxo de lançamentos: cada lançamento é
/// criado, editado ou cancelado pelos métodos <c>Prepare*</c> do <see cref="TransactionService"/> (mesmo validador,
/// mesma carga de fonte e categoria, mesmo domínio), e esta classe só grava, uma vez, junto com a ocorrência e o
/// cursor. Ou tudo grava, ou nada.
/// <para>
/// Isolamento: recorrência, ocorrência, fonte, categoria e lançamento de outro usuário não aparecem pelo filtro
/// global (404). O banco garante o mesmo dono por FKs compostas.
/// </para>
/// </summary>
public sealed class RecurrenceService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TransactionService transactions,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IValidator<CreateRecurrenceRequest> createValidator,
    IValidator<UpdateRecurrenceRequest> updateValidator,
    IValidator<SkipDateRequest> skipDateValidator,
    IValidator<CreateRecurringDepositRequest> depositValidator)
{
    public const string ArchivedSourceReason = "A fonte financeira está arquivada.";
    public const string ArchivedCategoryReason = "A categoria está arquivada (ou a categoria principal dela está).";
    public const string ClosedBoxReason = "A caixinha está encerrada.";
    public const string BlockedStopMessage =
        "Há ocorrências vencidas a gerar e a geração está bloqueada; desarquive e tente de novo antes de pausar ou encerrar.";
    public const string BlockedResumeMessage =
        "A geração está bloqueada; desarquive e tente de novo para reativar a recorrência.";

    // ---------- Recorrências ----------

    public async Task<IReadOnlyList<RecurrenceResponse>> ListAsync(RecurrenceStatus? status, CancellationToken cancellationToken = default)
    {
        var query = db.Recurrences.AsNoTracking();
        if (status is RecurrenceStatus s)
        {
            query = query.Where(r => r.Status == s);
        }

        var list = await query.OrderBy(r => r.StartDate).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(cancellationToken);
        return list.Select(RecurrenceResponse.From).ToList();
    }

    public async Task<RecurrenceResponse> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        RecurrenceResponse.From(await FindAsync(id, cancellationToken, tracking: false));

    /// <summary>Cria e já gera as atrasadas e as próximas (até hoje + 29), tudo num único SaveChanges.</summary>
    public async Task<RecurrenceResponse> CreateAsync(CreateRecurrenceRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var source = await transactions.SourceAsync(request.SourceId!.Value, cancellationToken);
        var (category, parent) = await transactions.CategoryAsync(request.CategoryId!.Value, cancellationToken);

        var recurrence = Recurrence.Create(UserId(), request.Type!.Value, source, category, parent,
            request.Amount!.Value, request.Description, request.Frequency!.Value, request.StartDate!.Value, request.EndDate, today, now);

        db.Recurrences.Add(recurrence);
        await StageGenerationAsync(db, transactions, recurrence, Recurrence.WindowEnd(today), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return RecurrenceResponse.From(recurrence);
    }

    /// <summary>Depósito recorrente numa caixinha: as mesmas regras, geração e ciclo de vida das outras recorrências.</summary>
    public async Task<RecurrenceResponse> CreateDepositAsync(
        Guid boxId, CreateRecurringDepositRequest request, CancellationToken cancellationToken = default)
    {
        await depositValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var box = await SavingsBoxStatements.FindAsync(db, boxId, cancellationToken);
        box.EnsureOpen();
        var source = await transactions.BoxSourceAsync(box, request.SourceId, cancellationToken);
        var recurrence = Recurrence.CreateDeposit(box, source, request.Amount!.Value, request.Description,
            request.Frequency!.Value, request.StartDate!.Value, request.EndDate, today, now);

        db.Recurrences.Add(recurrence);
        await StageGenerationAsync(db, transactions, recurrence, Recurrence.WindowEnd(today), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return RecurrenceResponse.From(recurrence);
    }

    /// <summary>Depósitos recorrentes da caixinha, inclusive os encerrados.</summary>
    public async Task<IReadOnlyList<RecurrenceResponse>> ListDepositsAsync(Guid boxId, CancellationToken cancellationToken = default)
    {
        if (!await db.SavingsBoxes.AnyAsync(b => b.Id == boxId, cancellationToken))
        {
            throw new NotFoundException(SavingsBoxStatements.NotFoundMessage);
        }

        var list = await db.Recurrences.AsNoTracking().Where(r => r.SavingsBoxId == boxId)
            .OrderBy(r => r.StartDate).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(cancellationToken);
        return list.Select(RecurrenceResponse.From).ToList();
    }

    /// <summary>
    /// Muda a configuração (vale para as datas ainda não processadas) e gera o que faltar. As previstas já geradas
    /// só mudam com <c>applyToPending</c>, e só as elegíveis (ver <see cref="EligiblePendingAsync"/>).
    /// </summary>
    public async Task<RecurrenceResponse> UpdateAsync(Guid id, UpdateRecurrenceRequest request, CancellationToken cancellationToken = default)
    {
        await updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var recurrence = await FindAsync(id, cancellationToken);
        var before = Snapshot.Of(recurrence);

        var source = await transactions.SourceAsync(request.SourceId ?? recurrence.SourceId, cancellationToken);
        var box = await BoxAsync(db, recurrence, cancellationToken);
        var (category, parent) = await CategoryAsync(transactions, request.CategoryId ?? recurrence.CategoryId, cancellationToken);
        var endDate = request.RemoveEndDate == true ? null : request.EndDate ?? recurrence.EndDate;

        recurrence.Update(source, category, parent, request.Amount ?? recurrence.Amount,
            request.Description ?? recurrence.Description, request.Frequency ?? recurrence.Frequency,
            request.StartDate ?? recurrence.StartDate, endDate, today, now, box);

        if (request.ApplyToPending == true)
        {
            await ApplyToPendingAsync(recurrence, before, today, cancellationToken);
        }

        await StageGenerationAsync(db, transactions, recurrence, Recurrence.WindowEnd(today), now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return RecurrenceResponse.From(recurrence);
    }

    /// <summary>
    /// Gera as devidas até hoje (nenhuma atrasada anterior à pausa se perde) e para de gerar. As ocorrências futuras
    /// já criadas ficam como estão; com <c>cancelPending</c>, as previstas elegíveis são canceladas. Se houver vencidas
    /// a gerar e a geração estiver bloqueada (fonte ou categoria arquivada), responde 422 e nada muda.
    /// </summary>
    public Task<RecurrenceResponse> PauseAsync(Guid id, RecurrenceStopRequest request, CancellationToken cancellationToken = default) =>
        StopAsync(id, request, (recurrence, now) => recurrence.Pause(now), cancellationToken);

    /// <summary>Como pausar, mas de vez.</summary>
    public Task<RecurrenceResponse> EndAsync(Guid id, RecurrenceStopRequest request, CancellationToken cancellationToken = default) =>
        StopAsync(id, request, (recurrence, now) => recurrence.End(now), cancellationToken);

    /// <summary>
    /// Volta a gerar a partir de hoje (as datas da pausa ficam de fora) e já gera as próximas. Geração bloqueada (fonte
    /// ou categoria arquivada): 422, e a recorrência continua pausada.
    /// </summary>
    public async Task<RecurrenceResponse> ResumeAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (today, now) = Clock();
        var recurrence = await FindAsync(id, cancellationToken);
        recurrence.Resume(today, now);
        var outcome = await StageGenerationAsync(db, transactions, recurrence, Recurrence.WindowEnd(today), now, cancellationToken);
        if (outcome.Blocked is { } blocked)
        {
            // Nada foi gravado: a exceção sai antes do SaveChanges, e o contexto da requisição (com a reativação só
            // em memória) é descartado. No banco, a recorrência continua pausada e com o mesmo cursor.
            throw new DomainException($"{blocked.Reason} {BlockedResumeMessage}");
        }

        await db.SaveChangesAsync(cancellationToken);
        return RecurrenceResponse.From(recurrence);
    }

    // ---------- Geração ----------

    /// <summary>
    /// Mantém a janela de todas as recorrências ativas do usuário: atrasadas desde a data inicial válida e as
    /// próximas até hoje + 29. Cada recorrência é gerada num escopo de DI novo (contexto limpo). Se a gravação
    /// falhar (outra geração ao mesmo tempo), o escopo é descartado com tudo o que estava rastreado e a geração roda
    /// uma única vez mais num escopo novo, que lê o que o concorrente gravou. Se falhar de novo, a exceção sobe (409
    /// controlado): nunca devolve sucesso sem uma gravação confirmada.
    /// </summary>
    public async Task<GenerationResponse> GenerateAsync(CancellationToken cancellationToken = default)
    {
        var through = Recurrence.WindowEnd(BrasiliaTime.Today(timeProvider));
        var ids = await db.Recurrences.AsNoTracking()
            .Where(r => r.Status == RecurrenceStatus.Active)
            .OrderBy(r => r.CreatedAt).Select(r => r.Id)
            .ToListAsync(cancellationToken);

        var generated = 0;
        var blocked = new List<BlockedRecurrence>();
        foreach (var id in ids)
        {
            var outcome = await GenerateInFreshScopeAsync(id, through, cancellationToken);
            generated += outcome.Generated;
            if (outcome.Blocked is { } block)
            {
                blocked.Add(block);
            }
        }

        return new GenerationResponse(generated, blocked);
    }

    private async Task<GenerationOutcome> GenerateInFreshScopeAsync(Guid id, DateOnly through, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var scopedDb = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
            var scopedTransactions = scope.ServiceProvider.GetRequiredService<TransactionService>();

            var recurrence = await scopedDb.Recurrences.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
            if (recurrence is null || recurrence.Status != RecurrenceStatus.Active)
            {
                return GenerationOutcome.None;
            }

            var outcome = await StageGenerationAsync(scopedDb, scopedTransactions, recurrence, through, timeProvider.GetUtcNow(), cancellationToken);
            if (outcome.Blocked is not null)
            {
                return outcome; // nada foi preparado
            }

            try
            {
                await scopedDb.SaveChangesAsync(cancellationToken);
                return outcome;
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Outra geração gravou antes (rowversion da recorrência ou índice único das ocorrências) e esta
                // transação foi desfeita por inteiro. O escopo é descartado no fim desta volta; a próxima lê o banco.
            }
        }
    }

    /// <summary>
    /// Prepara, sem gravar, as ocorrências devidas até <paramref name="through"/>: para cada data ainda sem
    /// ocorrência, o lançamento previsto (pelo mesmo caminho do POST /transactions) e a ocorrência ligada a ele, e
    /// avança o cursor. Fonte ou categoria arquivada: não prepara nada nem avança o cursor (decisão 5).
    /// </summary>
    private static async Task<GenerationOutcome> StageGenerationAsync(
        IAppDbContext context, TransactionService transactionService, Recurrence recurrence, DateOnly through,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (recurrence.Status != RecurrenceStatus.Active)
        {
            return GenerationOutcome.None;
        }

        var dates = recurrence.DueDates(through);
        if (dates.Count > 0)
        {
            var source = await transactionService.SourceAsync(recurrence.SourceId, cancellationToken);
            var box = await BoxAsync(context, recurrence, cancellationToken);
            var (category, parent) = await CategoryAsync(transactionService, recurrence.CategoryId, cancellationToken);
            var reason = !source.IsUsableForNewEntries() ? ArchivedSourceReason
                : category?.IsUsableForNewEntries(parent) == false ? ArchivedCategoryReason
                : box?.IsClosed == true ? ClosedBoxReason
                : null;
            if (reason is not null)
            {
                return new GenerationOutcome(0, new BlockedRecurrence(recurrence.Id, recurrence.Description, reason));
            }

            var first = dates[0];
            var last = dates[^1];
            var taken = (await context.RecurrenceOccurrences
                .Where(o => o.RecurrenceId == recurrence.Id && o.ScheduledDate >= first && o.ScheduledDate <= last)
                .Select(o => o.ScheduledDate)
                .ToListAsync(cancellationToken)).ToHashSet();

            var generated = 0;
            foreach (var date in dates.Where(d => !taken.Contains(d)))
            {
                var transaction = box is not null
                    ? await transactionService.PrepareDepositAsync(box, recurrence.SourceId, recurrence.Amount, date,
                        recurrence.Description, pending: true, cancellationToken)
                    : await transactionService.PrepareCreateAsync(new CreateTransactionRequest(
                        recurrence.Type, recurrence.Amount, date, recurrence.Description, recurrence.SourceId,
                        DestinationSourceId: null, recurrence.CategoryId, Pending: true), cancellationToken);
                context.RecurrenceOccurrences.Add(RecurrenceOccurrence.Generated(recurrence, date, transaction, now));
                generated++;
            }

            recurrence.MarkGeneratedThrough(through);
            return new GenerationOutcome(generated, null);
        }

        recurrence.MarkGeneratedThrough(through);
        return GenerationOutcome.None;
    }

    // ---------- Ocorrências ----------

    /// <summary>Ocorrências da recorrência por data programada, com o lançamento de cada uma.</summary>
    public async Task<IReadOnlyList<OccurrenceResponse>> ListOccurrencesAsync(
        Guid recurrenceId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        await FindAsync(recurrenceId, cancellationToken, tracking: false);

        var query = db.RecurrenceOccurrences.AsNoTracking().Where(o => o.RecurrenceId == recurrenceId);
        if (from is DateOnly f)
        {
            query = query.Where(o => o.ScheduledDate >= f);
        }

        if (to is DateOnly t)
        {
            query = query.Where(o => o.ScheduledDate <= t);
        }

        var occurrences = await query.OrderBy(o => o.ScheduledDate).ToListAsync(cancellationToken);
        var ids = occurrences.Select(o => o.TransactionId).OfType<Guid>().ToList();
        var linked = await db.Transactions.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        return occurrences.Select(o => Response(o, o.TransactionId is Guid id ? linked.GetValueOrDefault(id) : null)).ToList();
    }

    public async Task<OccurrenceResponse> GetOccurrenceAsync(Guid recurrenceId, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        var occurrence = await FindOccurrenceAsync(recurrenceId, occurrenceId, cancellationToken, tracking: false);
        return await ResponseAsync(occurrence, cancellationToken);
    }

    /// <summary>
    /// Edita o lançamento previsto da ocorrência pelo mesmo caminho do PATCH /transactions (antecipar ou adiar =
    /// mudar a data). A data programada não muda, e a regra da recorrência também não.
    /// </summary>
    public async Task<OccurrenceResponse> UpdateOccurrenceAsync(
        Guid recurrenceId, Guid occurrenceId, UpdateOccurrenceRequest request, CancellationToken cancellationToken = default)
    {
        var occurrence = await FindOccurrenceAsync(recurrenceId, occurrenceId, cancellationToken);
        var transactionId = LinkedTransaction(occurrence);
        var transaction = await transactions.PrepareUpdateAsync(transactionId, new UpdateTransactionRequest(
            request.Amount, request.Date, request.Description, request.SourceId, DestinationSourceId: null, request.CategoryId), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Response(occurrence, transaction);
    }

    /// <summary>Ignora: cancela o lançamento previsto (fluxo de cancelamento) e marca a ocorrência, num único SaveChanges.</summary>
    public async Task<OccurrenceResponse> SkipOccurrenceAsync(Guid recurrenceId, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        var occurrence = await FindOccurrenceAsync(recurrenceId, occurrenceId, cancellationToken);
        if (occurrence.IsSkipped)
        {
            throw new DomainException("A ocorrência já foi ignorada.");
        }

        var transaction = occurrence.TransactionId is Guid id ? await transactions.PrepareCancelAsync(id, cancellationToken) : null;
        occurrence.Skip(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return Response(occurrence, transaction);
    }

    /// <summary>Ignora uma data futura da regra antes de ela ser gerada: a ocorrência nasce ignorada, sem lançamento.</summary>
    public async Task<OccurrenceResponse> SkipDateAsync(Guid recurrenceId, SkipDateRequest request, CancellationToken cancellationToken = default)
    {
        await skipDateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var recurrence = await FindAsync(recurrenceId, cancellationToken, tracking: false);
        if (recurrence.Status == RecurrenceStatus.Ended)
        {
            throw new DomainException(Recurrence.EndedIsFinalMessage);
        }

        var date = request.Date!.Value;
        if (await db.RecurrenceOccurrences.AnyAsync(o => o.RecurrenceId == recurrenceId && o.ScheduledDate == date, cancellationToken))
        {
            throw new DomainException("Essa data já tem ocorrência; ignore a ocorrência dela.");
        }

        var occurrence = RecurrenceOccurrence.SkippedInAdvance(recurrence, date, timeProvider.GetUtcNow());
        db.RecurrenceOccurrences.Add(occurrence);
        await db.SaveChangesAsync(cancellationToken);
        return Response(occurrence, null);
    }

    /// <summary>Cancela o lançamento previsto da ocorrência pelo fluxo de cancelamento existente.</summary>
    public async Task<OccurrenceResponse> CancelOccurrenceAsync(Guid recurrenceId, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        var occurrence = await FindOccurrenceAsync(recurrenceId, occurrenceId, cancellationToken, tracking: false);
        var transaction = await transactions.CancelAsync(LinkedTransaction(occurrence), cancellationToken);
        return new OccurrenceResponse(occurrence.Id, occurrence.RecurrenceId, occurrence.ScheduledDate, occurrence.SkippedAt, transaction);
    }

    /// <summary>Confirma o lançamento da ocorrência pelo fluxo de confirmação existente (a data do lançamento não muda).</summary>
    public async Task<OccurrenceResponse> ConfirmOccurrenceAsync(Guid recurrenceId, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        var occurrence = await FindOccurrenceAsync(recurrenceId, occurrenceId, cancellationToken, tracking: false);
        var transaction = await transactions.ConfirmAsync(LinkedTransaction(occurrence), cancellationToken);
        return new OccurrenceResponse(occurrence.Id, occurrence.RecurrenceId, occurrence.ScheduledDate, occurrence.SkippedAt, transaction);
    }

    // ---------- Previstas já geradas ----------

    private async Task<RecurrenceResponse> StopAsync(
        Guid id, RecurrenceStopRequest request, Action<Recurrence, DateTimeOffset> stop, CancellationToken cancellationToken)
    {
        var (today, now) = Clock();
        var recurrence = await FindAsync(id, cancellationToken);
        if (recurrence.Status == RecurrenceStatus.Ended)
        {
            throw new DomainException(Recurrence.EndedIsFinalMessage);
        }

        // Antes de parar, as vencidas até hoje precisam ser geradas. Bloqueada (fonte ou categoria arquivada), a
        // operação para aqui: nada foi preparado, o cursor não andou e a exceção sai antes do SaveChanges.
        var outcome = await StageGenerationAsync(db, transactions, recurrence, today, now, cancellationToken);
        if (outcome.Blocked is { } blocked)
        {
            throw new DomainException($"{blocked.Reason} {BlockedStopMessage}");
        }

        var current = Snapshot.Of(recurrence);
        stop(recurrence, now);

        if (request.CancelPending == true)
        {
            foreach (var (_, transaction) in await EligiblePendingAsync(recurrence.Id, current, today, cancellationToken))
            {
                await transactions.PrepareCancelAsync(transaction.Id, cancellationToken);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return RecurrenceResponse.From(recurrence);
    }

    /// <summary>
    /// <c>applyToPending</c>: as previstas elegíveis recebem a configuração nova pelo PATCH de previsto. As que a
    /// regra nova não cobre mais (depois da nova data final ou, quando a âncora mudou, a partir da nova data inicial
    /// numa data que não é da regra nova) são canceladas.
    /// </summary>
    private async Task ApplyToPendingAsync(Recurrence recurrence, Snapshot before, DateOnly today, CancellationToken cancellationToken)
    {
        var anchorChanged = before.Frequency != recurrence.Frequency || before.StartDate != recurrence.StartDate;
        foreach (var (occurrence, transaction) in await EligiblePendingAsync(recurrence.Id, before, today, cancellationToken))
        {
            // Com âncora nova, a data a partir da nova data inicial só continua se também for data da regra nova
            // (a ocorrência daquela data é reaproveitada: o índice único não deixaria gerar outra).
            var date = occurrence.ScheduledDate;
            var outOfRule = (recurrence.EndDate is DateOnly end && date > end)
                || (anchorChanged && date >= recurrence.StartDate && !recurrence.IsScheduledOn(date));
            if (outOfRule)
            {
                await transactions.PrepareCancelAsync(transaction.Id, cancellationToken);
                continue;
            }

            await transactions.PrepareUpdateAsync(transaction.Id, new UpdateTransactionRequest(
                recurrence.Amount, Date: null, recurrence.Description ?? string.Empty, recurrence.SourceId,
                DestinationSourceId: null, recurrence.CategoryId), cancellationToken);
        }
    }

    /// <summary>
    /// Ocorrências elegíveis para <c>applyToPending</c> e <c>cancelPending</c>: não ignoradas, data programada a
    /// partir de hoje, lançamento ainda previsto e não editado individualmente. "Não editado" é uma comparação: o
    /// lançamento está exatamente como a regra o gerou (data = data programada; valor, fonte, categoria e descrição
    /// iguais à configuração anterior). Funciona também para edições feitas pela rota /transactions.
    /// </summary>
    private async Task<List<(RecurrenceOccurrence Occurrence, Transaction Transaction)>> EligiblePendingAsync(
        Guid recurrenceId, Snapshot rule, DateOnly today, CancellationToken cancellationToken)
    {
        var occurrences = await db.RecurrenceOccurrences
            .Where(o => o.RecurrenceId == recurrenceId && o.SkippedAt == null && o.TransactionId != null && o.ScheduledDate >= today)
            .ToListAsync(cancellationToken);
        var ids = occurrences.Select(o => o.TransactionId!.Value).ToList();
        var pending = await db.Transactions
            .Where(t => ids.Contains(t.Id) && t.Status == TransactionStatus.Pending)
            .ToDictionaryAsync(t => t.Id, cancellationToken);

        return occurrences
            .Where(o => pending.ContainsKey(o.TransactionId!.Value))
            .Select(o => (o, pending[o.TransactionId!.Value]))
            .Where(pair => pair.Item2.Date == pair.o.ScheduledDate
                && pair.Item2.Amount == rule.Amount
                && pair.Item2.SourceId == rule.SourceId
                && pair.Item2.CategoryId == rule.CategoryId
                && pair.Item2.Description == rule.Description)
            .ToList();
    }

    // ---------- Apoio ----------

    /// <summary>A caixinha do depósito recorrente; <c>null</c> em receita e despesa.</summary>
    private static async Task<SavingsBoxStatement?> BoxAsync(IAppDbContext context, Recurrence recurrence, CancellationToken cancellationToken) =>
        recurrence.SavingsBoxId is Guid id ? await SavingsBoxStatements.FindAsync(context, id, cancellationToken) : null;

    private static async Task<(Category? Category, Category? Parent)> CategoryAsync(
        TransactionService transactionService, Guid? id, CancellationToken cancellationToken) =>
        id is Guid categoryId ? await transactionService.CategoryAsync(categoryId, cancellationToken) : (null, null);

    private async Task<Recurrence> FindAsync(Guid id, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.Recurrences : db.Recurrences.AsNoTracking();
        return await query.SingleOrDefaultAsync(r => r.Id == id, cancellationToken) ?? throw new NotFoundException("Recorrência não encontrada.");
    }

    private async Task<RecurrenceOccurrence> FindOccurrenceAsync(Guid recurrenceId, Guid occurrenceId, CancellationToken cancellationToken, bool tracking = true)
    {
        var query = tracking ? db.RecurrenceOccurrences : db.RecurrenceOccurrences.AsNoTracking();
        return await query.SingleOrDefaultAsync(o => o.Id == occurrenceId && o.RecurrenceId == recurrenceId, cancellationToken)
            ?? throw new NotFoundException("Ocorrência não encontrada.");
    }

    private static Guid LinkedTransaction(RecurrenceOccurrence occurrence)
    {
        if (occurrence.IsSkipped || occurrence.TransactionId is not Guid id)
        {
            throw new DomainException("Ocorrência ignorada não pode ser alterada.");
        }

        return id;
    }

    private async Task<OccurrenceResponse> ResponseAsync(RecurrenceOccurrence occurrence, CancellationToken cancellationToken)
    {
        var transaction = occurrence.TransactionId is Guid id
            ? await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, cancellationToken)
            : null;
        return Response(occurrence, transaction);
    }

    private static OccurrenceResponse Response(RecurrenceOccurrence occurrence, Transaction? transaction) =>
        new(occurrence.Id, occurrence.RecurrenceId, occurrence.ScheduledDate, occurrence.SkippedAt,
            transaction is null ? null : TransactionResponse.From(transaction));

    private (DateOnly Today, DateTimeOffset Now) Clock() => (BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());

    private Guid UserId() => currentUser.UserId
        ?? throw new InvalidOperationException("Recorrência sem usuário autenticado.");

    /// <summary>Configuração da recorrência num momento (para achar as previstas "não editadas").</summary>
    private sealed record Snapshot(decimal Amount, Guid SourceId, Guid? CategoryId, string? Description, RecurrenceFrequency Frequency, DateOnly StartDate)
    {
        public static Snapshot Of(Recurrence r) => new(r.Amount, r.SourceId, r.CategoryId, r.Description, r.Frequency, r.StartDate);
    }

    private sealed record GenerationOutcome(int Generated, BlockedRecurrence? Blocked)
    {
        public static readonly GenerationOutcome None = new(0, null);
    }
}
