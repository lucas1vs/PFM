using FluentValidation;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common;
using PFM.Application.Common.Errors;
using PFM.Application.Common.Persistence;
using PFM.Application.Reports;
using PFM.Application.Transactions;
using PFM.Domain.InstallmentPlans;
using PFM.Domain.Transactions;

namespace PFM.Application.InstallmentPlans;

/// <summary>
/// Casos de uso dos parcelamentos manuais. O pagamento é uma despesa confirmada criada pelo
/// <see cref="TransactionService"/>, gravada junto com o vínculo da parcela; é desfeito pelo estorno de lançamento que já
/// existe. Compromisso de outro usuário não aparece (404).
/// </summary>
public sealed class InstallmentPlanService(
    IAppDbContext db,
    ICurrentUser currentUser,
    TransactionService transactions,
    TimeProvider timeProvider,
    IValidator<CreateInstallmentPlanRequest> createValidator,
    IValidator<UpdateInstallmentPlanRequest> updateValidator,
    IValidator<ChangeInstallmentsRequest> changeValidator,
    IValidator<PayInstallmentRequest> payValidator,
    IValidator<PayOffPlanRequest> payOffValidator)
{
    public const int UpcomingCount = 10;

    // ---------- Consultas ----------

    /// <summary>Do cadastro mais antigo para o mais novo. A situação é calculada, e o filtro por ela vem depois.</summary>
    public async Task<IReadOnlyList<InstallmentPlanResponse>> ListAsync(InstallmentPlanStatus? status, CancellationToken cancellationToken = default)
    {
        var today = BrasiliaTime.Today(timeProvider);
        return (await PlanStatements.LoadAsync(db, planId: null, tracking: false, cancellationToken))
            .Where(s => status is null || s.Status == status)
            .Select(s => InstallmentPlanResponse.From(s, today))
            .ToList();
    }

    public async Task<InstallmentPlanDetailResponse> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        await DetailAsync(await FindAsync(id, tracking: false, cancellationToken), cancellationToken);

    /// <summary>Visão de todos os compromissos e do mês pedido (sem mês, o atual).</summary>
    public async Task<InstallmentSummaryResponse> SummaryAsync(string? month, CancellationToken cancellationToken = default)
    {
        var today = BrasiliaTime.Today(timeProvider);
        var first = month is null ? ReportMonths.Of(today) : ReportMonths.ParseOrThrow(month);
        var last = ReportMonths.LastDay(first);
        var statements = await PlanStatements.LoadAsync(db, planId: null, tracking: false, cancellationToken);

        // Soma de lançamentos distintos: uma quitação paga várias parcelas com um lançamento só.
        var paid = await db.Transactions.AsNoTracking()
            .Where(t => t.Date >= first && t.Date <= last
                && db.InstallmentPayments.Any(p => p.TransactionId == t.Id || p.TransactionId == t.ReversalOfId))
            .SumAsync(t => t.ReversalOfId == null ? t.Amount : -t.Amount, cancellationToken);

        var due = statements.SelectMany(s => s.Installments)
            .Where(i => !i.IsCanceled && !i.PaidBeforeTracking && i.DueDate >= first && i.DueDate <= last)
            .Sum(i => i.Amount);
        var open = statements
            .SelectMany(s => s.Open.Select(i => new DueInstallment(
                s.Plan.Id, s.Plan.Description, i.Number, s.Plan.InstallmentCount, i.Amount, i.DueDate)))
            .OrderBy(i => i.DueDate).ThenBy(i => i.Description, StringComparer.CurrentCulture)
            .ToList();
        var overdue = open.Where(i => i.DueDate < today).ToList();

        return new InstallmentSummaryResponse(
            statements.Count(s => s.Status == InstallmentPlanStatus.Active),
            statements.Count(s => s.Status != InstallmentPlanStatus.Active),
            statements.Sum(s => s.Total),
            statements.Sum(s => s.Settled),
            statements.Sum(s => s.Discount),
            statements.Sum(s => s.PaidBeforeTracking),
            statements.Sum(s => s.Remaining),
            open.Count,
            new InstallmentMonth(ReportMonths.Text(first), due, open.Where(i => i.DueDate >= first && i.DueDate <= last).Sum(i => i.Amount), paid),
            overdue.Sum(i => i.Amount),
            overdue,
            open.Where(i => i.DueDate >= today).Take(UpcomingCount).ToList());
    }

    // ---------- Compromisso ----------

    public async Task<InstallmentPlanDetailResponse> CreateAsync(CreateInstallmentPlanRequest request, CancellationToken cancellationToken = default)
    {
        await createValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var userId = currentUser.UserId ?? throw new InvalidOperationException("Parcelamento sem usuário autenticado.");
        var source = await transactions.SourceAsync(request.SourceId!.Value, cancellationToken);
        var (category, parent) = await transactions.CategoryAsync(request.CategoryId!.Value, cancellationToken);
        var (plan, installments) = InstallmentPlan.Create(userId, source, category, parent, request.Description!, request.Notes,
            request.TotalAmount!.Value, request.Installments!.Value, request.FirstDueDate!.Value, request.PaidInstallments ?? 0, today, now);

        db.InstallmentPlans.Add(plan);
        db.PlanInstallments.AddRange(installments);
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(plan.Id, cancellationToken);
    }

    public async Task<InstallmentPlanDetailResponse> UpdateAsync(Guid id, UpdateInstallmentPlanRequest request, CancellationToken cancellationToken = default)
    {
        await updateValidator.ValidateAndThrowAsync(request, cancellationToken);

        var plan = (await FindAsync(id, tracking: true, cancellationToken)).Plan;
        if (request.Description is not null)
        {
            plan.Describe(request.Description);
        }

        if (request.Notes is not null)
        {
            plan.Annotate(request.Notes);
        }

        if (request.SourceId is Guid sourceId)
        {
            plan.UseSource(await transactions.SourceAsync(sourceId, cancellationToken));
        }

        if (request.CategoryId is Guid categoryId)
        {
            var (category, parent) = await transactions.CategoryAsync(categoryId, cancellationToken);
            plan.Categorize(category, parent);
        }

        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<PlanOperationResponse> EndAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var statement = await FindAsync(id, tracking: true, cancellationToken);
        var canceled = statement.End(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return await ResultAsync(id, canceled.Select(i => i.Number), transactionId: null, cancellationToken);
    }

    // ---------- Parcelas ----------

    public async Task<PlanOperationResponse> PayAsync(Guid id, int number, PayInstallmentRequest request, CancellationToken cancellationToken = default)
    {
        await payValidator.ValidateAndThrowAsync(request, cancellationToken);

        var statement = await FindAsync(id, tracking: true, cancellationToken);
        EnsureExists(statement, number);
        var installment = statement.OpenInstallment(number);
        var expense = await PrepareExpenseAsync(statement.Plan, installment.Amount, request.SourceId, request.Date,
            request.Description, $" ({number}/{statement.Plan.InstallmentCount})", cancellationToken);

        db.InstallmentPayments.Add(statement.Pay(installment, expense, timeProvider.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        return await ResultAsync(id, [number], expense.Id, cancellationToken);
    }

    /// <summary>Quita tudo o que está em aberto com uma despesa só, do valor pago; a diferença é o desconto.</summary>
    public async Task<PlanOperationResponse> PayOffAsync(Guid id, PayOffPlanRequest request, CancellationToken cancellationToken = default)
    {
        await payOffValidator.ValidateAndThrowAsync(request, cancellationToken);

        var statement = await FindAsync(id, tracking: true, cancellationToken);
        var amount = request.Amount ?? statement.Remaining;
        statement.EnsureCanPayOff(amount);
        var settled = statement.Open.Select(i => i.Number).ToList();
        var expense = await PrepareExpenseAsync(statement.Plan, amount, request.SourceId, request.Date,
            request.Description, " (quitação)", cancellationToken);

        db.InstallmentPayments.AddRange(statement.PayOff(expense, timeProvider.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        return await ResultAsync(id, settled, expense.Id, cancellationToken);
    }

    public async Task<PlanOperationResponse> ChangeAsync(Guid id, ChangeInstallmentsRequest request, CancellationToken cancellationToken = default)
    {
        await changeValidator.ValidateAndThrowAsync(request, cancellationToken);

        var (today, now) = Clock();
        var statement = await FindAsync(id, tracking: true, cancellationToken);
        var changes = request.Installments!.Select(i => (Number: i.Number!.Value, i.Amount, i.DueDate)).ToList();
        changes.ForEach(c => EnsureExists(statement, c.Number));

        db.InstallmentChanges.AddRange(statement.Change(changes, today, now));
        await db.SaveChangesAsync(cancellationToken);
        return await ResultAsync(id, changes.Select(c => c.Number).Order(), transactionId: null, cancellationToken);
    }

    public async Task<PlanOperationResponse> CancelAsync(Guid id, int number, CancellationToken cancellationToken = default)
    {
        var statement = await FindAsync(id, tracking: true, cancellationToken);
        EnsureExists(statement, number);
        statement.Cancel(number, timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return await ResultAsync(id, [number], transactionId: null, cancellationToken);
    }

    // ---------- Apoio ----------

    private Task<Transaction> PrepareExpenseAsync(
        InstallmentPlan plan, decimal amount, Guid? sourceId, DateOnly? date, string? description, string suffix, CancellationToken cancellationToken)
    {
        var text = string.IsNullOrWhiteSpace(description)
            ? plan.Description[..Math.Min(plan.Description.Length, Transaction.DescriptionMaxLength - suffix.Length)] + suffix
            : description;
        return transactions.PrepareCreateAsync(new CreateTransactionRequest(
            TransactionType.Expense, amount, date ?? BrasiliaTime.Today(timeProvider), text, sourceId ?? plan.SourceId,
            DestinationSourceId: null, plan.CategoryId, Pending: false), cancellationToken);
    }

    private async Task<PlanStatement> FindAsync(Guid id, bool tracking, CancellationToken cancellationToken) =>
        (await PlanStatements.LoadAsync(db, id, tracking, cancellationToken)).SingleOrDefault()
        ?? throw new NotFoundException("Parcelamento não encontrado.");

    private static void EnsureExists(PlanStatement statement, int number)
    {
        if (statement.Installments.All(i => i.Number != number))
        {
            throw new NotFoundException(PlanStatement.MissingInstallmentMessage);
        }
    }

    private async Task<PlanOperationResponse> ResultAsync(Guid id, IEnumerable<int> affected, Guid? transactionId, CancellationToken cancellationToken) =>
        new(affected.ToList(), transactionId, await GetAsync(id, cancellationToken));

    private async Task<InstallmentPlanDetailResponse> DetailAsync(PlanStatement statement, CancellationToken cancellationToken)
    {
        var today = BrasiliaTime.Today(timeProvider);
        var planId = statement.Plan.Id;
        var numbers = statement.Installments.ToDictionary(i => i.Id, i => i.Number);

        var payments = (await db.InstallmentPayments.AsNoTracking()
            .Where(p => p.PlanId == planId)
            .Join(db.Transactions, p => p.TransactionId, t => t.Id, (p, t) => new { Item = p, t.Amount, t.Date, t.ReversedAt, t.CreatedAt })
            .ToListAsync(cancellationToken))
            .GroupBy(x => x.Item.TransactionId)
            .OrderBy(g => g.First().CreatedAt).ThenBy(g => g.Key)
            .Select(g => new PlanPaymentResponse(
                g.Key, g.First().Date, g.First().Amount, g.Sum(x => x.Item.SettledAmount) - g.First().Amount, g.First().Item.IsPayoff,
                g.Select(x => numbers[x.Item.InstallmentId]).Order().ToList(), g.First().ReversedAt))
            .ToList();
        var changes = await db.InstallmentChanges.AsNoTracking()
            .Where(c => c.PlanId == planId)
            .OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        return new InstallmentPlanDetailResponse(
            InstallmentPlanResponse.From(statement, today),
            statement.Installments.Select(i => PlanInstallmentResponse.From(statement, i, today)).ToList(),
            payments,
            changes.Select(c => new InstallmentChangeResponse(
                numbers[c.InstallmentId], c.PreviousAmount, c.NewAmount, c.PreviousDueDate, c.NewDueDate, c.CreatedAt)).ToList());
    }

    private (DateOnly Today, DateTimeOffset Now) Clock() => (BrasiliaTime.Today(timeProvider), timeProvider.GetUtcNow());
}
