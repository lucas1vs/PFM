using Microsoft.EntityFrameworkCore;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.CreditCards;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Cartões no SQL Server real: isolamento e as garantias do próprio banco. Onde o domínio já impede o erro, o teste
/// força o campo para provar que o banco (ou o SaveChanges) recusa sozinho.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CreditCardPersistenceTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private sealed record Setup(
        Guid UserId, CreditCard Card, Category Food, FinancialSource Bank, CardInvoice Invoice, CardPurchase Purchase, CardInstallment Installment);

    private async Task<Setup> SetupAsync(Guid? existingUser = null, string cardName = "Nubank")
    {
        var userId = existingUser ?? await database.CreateUserAsync();
        var suffix = Guid.NewGuid().ToString("N");
        var food = Category.Create(userId, $"Comida {suffix}", CategoryKind.Expense, Now);
        var bank = FinancialSource.Create(userId, $"Banco {suffix}", FinancialSourceType.BankAccount, Now);
        var card = CreditCard.Create(userId, cardName, 1000m, 25, 5, Now);
        var calendar = new BillingCalendar(card, [], Now);
        var (purchase, installments) = CardPurchase.Register(card, calendar, food, null, "Mercado", 100m, Today, 1, 0m, Today, Now);
        await database.SaveAsync(userId, card, food, bank, calendar.Created.Single(), purchase, installments.Single());
        return new Setup(userId, card, food, bank, calendar.Created.Single(), purchase, installments.Single());
    }

    private static CardRefund Refund(Setup s, decimal amount = 10m) =>
        s.Purchase.Refund(s.Card, new BillingCalendar(s.Card, [s.Invoice], Now), amount, 0m, Today, null, Today, Now);

    private static Transaction Payment(Setup s) =>
        Transaction.CreateCardPayment(s.Card, s.Invoice, s.Bank, 50m, 100m, Today, null, Today, Now);

    [Fact]
    public async Task TudoDoCartao_SoApareceParaODono()
    {
        var s = await SetupAsync();
        await database.SaveAsync(s.UserId, Refund(s));

        await using (var mine = database.CreateContext(s.UserId))
        {
            var card = await mine.CreditCards.AsNoTracking().SingleAsync();
            Assert.Equal(("Nubank", 1000m, 25, 5), (card.Name, card.Limit, card.ClosingDay, card.DueDay));
            var invoice = await mine.CardInvoices.AsNoTracking().SingleAsync();
            Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 11, 25), new DateOnly(2026, 12, 25), new DateOnly(2027, 1, 5)),
                (invoice.CycleMonth, invoice.StartDate, invoice.ClosingDate, invoice.DueDate));
            Assert.Equal(100m, (await mine.CardPurchases.AsNoTracking().SingleAsync()).TotalAmount);
            Assert.Equal(100m, (await mine.CardInstallments.AsNoTracking().SingleAsync()).Amount);
            Assert.Equal(10m, (await mine.CardRefunds.AsNoTracking().SingleAsync()).Amount);
        }

        await using var other = database.CreateContext(await database.CreateUserAsync());
        Assert.False(await other.CreditCards.AnyAsync() || await other.CardInvoices.AnyAsync() || await other.CardPurchases.AnyAsync()
            || await other.CardInstallments.AnyAsync() || await other.CardRefunds.AnyAsync());
    }

    // ---------- FKs compostas ----------

    [Fact]
    public async Task Fatura_EmCartaoDeOutroUsuario_OBancoRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();
        var forged = new BillingCalendar(bob.Card, [], Now).InvoiceOf(new DateOnly(2027, 5, 1));
        Force(forged, nameof(CardInvoice.CardId), alice.Card.Id);

        await AssertRefusedAsync(bob.UserId, "FK_CardInvoices_CreditCards_UserId_CardId", forged);
    }

    [Fact]
    public async Task Compra_EmCartaoDeOutroUsuario_OBancoRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();
        var (purchase, installments) = CardPurchase.Register(bob.Card, new BillingCalendar(bob.Card, [bob.Invoice], Now), bob.Food, null,
            "x", 10m, Today, 1, 0m, Today, Now);
        Force(purchase, nameof(CardPurchase.CardId), alice.Card.Id);
        Force(installments[0], nameof(CardInstallment.CardId), alice.Card.Id);

        await AssertRefusedAsync(bob.UserId, "FK_CardPurchases_CreditCards_UserId_CardId", purchase, installments[0]);
    }

    [Theory]
    [InlineData(true)] // outro cartão do mesmo usuário
    [InlineData(false)] // cartão de outro usuário
    public async Task ParcelaEEstorno_NaFaturaDeOutroCartao_OBancoRecusa(bool sameUser)
    {
        var s = await SetupAsync();
        var other = await SetupAsync(sameUser ? s.UserId : null, "Inter");

        var (purchase, installments) = CardPurchase.Register(s.Card, new BillingCalendar(s.Card, [s.Invoice], Now), s.Food, null,
            "x", 10m, Today, 1, 0m, Today, Now);
        Force(installments[0], nameof(CardInstallment.InvoiceId), other.Invoice.Id);
        await AssertRefusedAsync(s.UserId, "FK_CardInstallments_CardInvoices_UserId_CardId_InvoiceId", purchase, installments[0]);

        var refund = Refund(s);
        Force(refund, nameof(CardRefund.InvoiceId), other.Invoice.Id);
        await AssertRefusedAsync(s.UserId, "FK_CardRefunds_CardInvoices_UserId_CardId_InvoiceId", refund);
    }

    [Fact]
    public async Task Pagamento_DeFaturaDeOutroUsuario_OBancoRecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();
        var forged = Payment(bob);
        Force(forged, nameof(Transaction.CardInvoiceId), (Guid?)alice.Invoice.Id);

        await AssertRefusedAsync(bob.UserId, "FK_Transactions_CardInvoices_UserId_CardInvoiceId", forged);
    }

    // ---------- Formato e índices ----------

    [Fact]
    public async Task PagamentoSemFatura_EDespesaComFatura_OBancoRecusa()
    {
        var s = await SetupAsync();
        var payment = Payment(s);
        Force(payment, nameof(Transaction.CardInvoiceId), (Guid?)null);
        await AssertRefusedAsync(s.UserId, "CK_Transactions_CardInvoice", payment);

        var expense = Transaction.CreateIncomeOrExpense(s.UserId, TransactionType.Expense, s.Bank, s.Food, null, 10m, Today, null, false, Today, Now);
        Force(expense, nameof(Transaction.CardInvoiceId), (Guid?)s.Invoice.Id);
        await AssertRefusedAsync(s.UserId, "CK_Transactions_CardInvoice", expense);
    }

    [Fact]
    public async Task PagamentoComCategoria_OBancoRecusa()
    {
        var s = await SetupAsync();
        var payment = Payment(s);
        Force(payment, nameof(Transaction.CategoryId), (Guid?)s.Food.Id);

        await AssertRefusedAsync(s.UserId, "CK_Transactions_Category", payment);
    }

    [Fact]
    public async Task MesmaFaturaDuasVezes_OBancoRecusa_EOHandlerResponde409()
    {
        var s = await SetupAsync();
        var duplicate = new BillingCalendar(s.Card, [], Now).InvoiceFor(Today);

        var ex = await AssertRefusedAsync(s.UserId, ExpectedExceptionHandler.CardInvoiceIndex, duplicate);

        var problem = ExpectedExceptionHandler.Classify(ex);
        Assert.Equal((409, ExpectedExceptionHandler.ConcurrentCardDetail), (problem?.Status, problem?.Detail));
    }

    [Fact]
    public async Task NomeDoCartao_UnicoSoEntreOsAtivos()
    {
        var s = await SetupAsync();
        var ex = await AssertRefusedAsync(s.UserId, "IX_CreditCards_UserId_Name", CreditCard.Create(s.UserId, "NUBANK", 10m, 1, 10, Now));
        Assert.True(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));

        var archived = CreditCard.Create(s.UserId, "nubank", 10m, 1, 10, Now);
        archived.Archive(Now);
        await database.SaveAsync(s.UserId, archived);
    }

    [Theory]
    [InlineData(nameof(CreditCard.Limit), "CK_CreditCards_Limit")]
    [InlineData(nameof(CreditCard.ClosingDay), "CK_CreditCards_Days")]
    public async Task CartaoComValorInvalido_OBancoRecusa(string property, string constraint)
    {
        var userId = await database.CreateUserAsync();
        var card = CreditCard.Create(userId, "Inter", 10m, 1, 10, Now);
        Force<object>(card, property, property == nameof(CreditCard.Limit) ? 0m : (object)32);

        await AssertRefusedAsync(userId, constraint, card);
    }

    // ---------- Segunda barreira do SaveChanges ----------

    [Fact]
    public async Task CompraComParcelasQueNaoSomamOTotal_OuSemParcelas_ORecusa()
    {
        var s = await SetupAsync();
        (CardPurchase Purchase, IReadOnlyList<CardInstallment> Installments) New() => CardPurchase.Register(
            s.Card, new BillingCalendar(s.Card, [s.Invoice], Now), s.Food, null, "x", 10m, Today, 1, 0m, Today, Now);

        var wrong = New();
        Force(wrong.Installments[0], nameof(CardInstallment.Amount), 9.99m);
        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, wrong.Purchase, wrong.Installments[0]));
        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, New().Purchase));

        // Parcela nova numa compra já gravada.
        var extra = New().Installments[0];
        Force(extra, nameof(CardInstallment.PurchaseId), s.Purchase.Id);
        await Assert.ThrowsAsync<DomainException>(() => database.SaveAsync(s.UserId, extra));
    }

    [Fact]
    public async Task ValoresGravados_NaoMudam_NemPeloChangeTracker()
    {
        var s = await SetupAsync();
        var payment = Payment(s);
        await database.SaveAsync(s.UserId, payment, Refund(s));

        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.CardPurchases.SingleAsync()).Property(p => p.TotalAmount).CurrentValue = 1m);
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.CardPurchases.SingleAsync()).Property(p => p.Date).CurrentValue = Today.AddDays(-1));
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.CardInstallments.SingleAsync()).Property(i => i.Amount).CurrentValue = 1m);
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.CardRefunds.SingleAsync()).Property(r => r.Amount).CurrentValue = 1m);
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.CardRefunds.SingleAsync()));
        await AssertImmutableAsync(s.UserId, async db => db.Remove(await db.CardPurchases.SingleAsync()));
        await AssertImmutableAsync(s.UserId, async db => db.Entry(await db.Transactions.SingleAsync()).Property(t => t.CardInvoiceId).CurrentValue = null);
    }

    [Fact]
    public async Task Compra_ComCategoriaDeOutroUsuario_ORecusa()
    {
        var alice = await SetupAsync();
        var bob = await SetupAsync();
        var (purchase, installments) = CardPurchase.Register(bob.Card, new BillingCalendar(bob.Card, [bob.Invoice], Now), bob.Food, null,
            "x", 10m, Today, 1, 0m, Today, Now);
        Force(purchase, nameof(CardPurchase.CategoryId), alice.Food.Id);

        await Assert.ThrowsAsync<OwnershipViolationException>(() => database.SaveAsync(bob.UserId, purchase, installments[0]));
    }

    [Fact]
    public async Task IndiceDaFatura_BateComOModelo()
    {
        await using var context = database.CreateContext(null);
        Assert.Contains(context.Model.FindEntityType(typeof(CardInvoice))!.GetIndexes(),
            i => i.IsUnique && i.GetDatabaseName() == ExpectedExceptionHandler.CardInvoiceIndex);
    }

    // ---------- Apoio ----------

    private async Task<DbUpdateException> AssertRefusedAsync(Guid userId, string constraint, object entity, params object[] others)
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => database.SaveAsync(userId, entity, others));
        Assert.Contains(constraint, ex.InnerException!.Message, StringComparison.Ordinal);
        return ex;
    }

    private async Task AssertImmutableAsync(Guid userId, Func<AppDbContext, Task> change)
    {
        await using var context = database.CreateContext(userId);
        await change(context);
        await Assert.ThrowsAsync<DomainException>(() => context.SaveChangesAsync());
    }

    private static void Force<T>(object entity, string property, T value) =>
        entity.GetType().GetProperty(property)!.SetValue(entity, value);
}
