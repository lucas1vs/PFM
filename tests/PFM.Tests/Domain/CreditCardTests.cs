using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.CreditCards;
using PFM.Domain.Transactions;

namespace PFM.Tests.Domain;

/// <summary>Cartões e faturas no domínio, sem banco: ciclos, parcelas, limite, estorno, pagamento e crédito entre faturas.</summary>
public sealed class CreditCardTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 22);
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private readonly Category _food = Category.CreateGlobal("Alimentação", CategoryKind.Expense, Now);
    private readonly FinancialSource _bank = FinancialSource.Create(UserId, "Banco", FinancialSourceType.BankAccount, Now);

    private static CreditCard Card(decimal limit = 5000m, int closing = 25, int due = 5) =>
        CreditCard.Create(UserId, "Nubank", limit, closing, due, Now);

    private static BillingCalendar Calendar(CreditCard card, params CardInvoice[] invoices) => new(card, invoices, Now);

    private (CardPurchase Purchase, IReadOnlyList<CardInstallment> Installments) Buy(
        CreditCard card, BillingCalendar calendar, decimal total, DateOnly? date = null, int installments = 1, decimal used = 0m) =>
        CardPurchase.Register(card, calendar, _food, null, "Mercado", total, date ?? Today, installments, used, Today, Now);

    private static DateOnly D(string date) => DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);

    private static void AssertRule(Action action, string message) =>
        Assert.Equal(message, Assert.Throws<DomainException>(action).Message);

    // ---------- Cartão ----------

    [Theory]
    [InlineData(0, 25, 5, "O limite deve ser maior que zero.")]
    [InlineData(-1, 25, 5, "O limite deve ser maior que zero.")]
    [InlineData(100, 0, 5, "Dia de fechamento deve ser de 1 a 31.")]
    [InlineData(100, 25, 32, "Dia de vencimento deve ser de 1 a 31.")]
    public void Criar_ComDadosInvalidos_Recusa(int limit, int closing, int due, string message) =>
        AssertRule(() => Card(limit, closing, due), message);

    [Fact]
    public void Limite_ComTresCasasOuAcimaDoMaximo_Recusa()
    {
        Assert.Throws<DomainException>(() => Card(10.001m));
        Assert.Throws<DomainException>(() => Card(decimal.MaxValue));
        Assert.Throws<DomainException>(() => Card().ChangeLimit(0m));
    }

    [Fact]
    public void Arquivar_BloqueiaCompraNova_EReativarLibera()
    {
        var card = Card();
        card.Archive(Now);

        AssertRule(() => Buy(card, Calendar(card), 10m), "O cartão \"Nubank\" está arquivado e não recebe compras novas.");
        AssertRule(() => card.Archive(Now), "O cartão já está arquivado.");
        card.Unarchive();
        Buy(card, Calendar(card), 10m);
        AssertRule(card.Unarchive, "O cartão não está arquivado.");
    }

    // ---------- Ciclos ----------

    [Theory]
    // véspera, dia do fechamento e dia seguinte
    [InlineData("2026-12-24", 25, 5, "2026-12-25", "2027-01-05")]
    [InlineData("2026-12-25", 25, 5, "2027-01-25", "2027-02-05")]
    [InlineData("2026-12-26", 25, 5, "2027-01-25", "2027-02-05")]
    // vencimento no mesmo mês do fechamento
    [InlineData("2026-12-02", 3, 10, "2026-12-03", "2026-12-10")]
    [InlineData("2026-12-03", 3, 10, "2027-01-03", "2027-01-10")]
    // mesmo dia para os dois: vence no mês seguinte
    [InlineData("2026-12-09", 10, 10, "2026-12-10", "2027-01-10")]
    // dias que o mês não tem viram o último
    [InlineData("2026-02-27", 31, 10, "2026-02-28", "2026-03-10")]
    [InlineData("2026-02-28", 31, 10, "2026-03-31", "2026-04-10")]
    [InlineData("2028-02-28", 30, 10, "2028-02-29", "2028-03-10")]
    [InlineData("2026-04-29", 31, 10, "2026-04-30", "2026-05-10")]
    [InlineData("2026-01-15", 20, 31, "2026-01-20", "2026-01-31")]
    [InlineData("2026-02-15", 30, 31, "2026-02-28", "2026-02-28")]
    public void Data_CaiNaFaturaCerta(string date, int closing, int due, string expectedClosing, string expectedDue)
    {
        var invoice = Calendar(Card(closing: closing, due: due)).InvoiceFor(D(date));

        Assert.Equal((D(expectedClosing), D(expectedDue)), (invoice.ClosingDate, invoice.DueDate));
        Assert.InRange(D(date), invoice.StartDate, invoice.ClosingDate.AddDays(-1));
    }

    [Fact]
    public void Ciclos_CobremTodosOsDias_SemBuracoNemSobreposicao_ParaQualquerDiaDeFechamento()
    {
        for (var closing = 1; closing <= 31; closing++)
        {
            var calendar = Calendar(Card(closing: closing));
            CardInvoice? previous = null;
            for (var date = new DateOnly(2027, 1, 1); date < new DateOnly(2028, 4, 1); date = date.AddDays(1))
            {
                var invoice = calendar.InvoiceFor(date);
                Assert.True(invoice.StartDate <= date && date < invoice.ClosingDate, $"{date} fora de {invoice.StartDate}–{invoice.ClosingDate}");
                if (previous is not null && previous != invoice)
                {
                    Assert.Equal(previous.ClosingDate, invoice.StartDate);
                }

                previous = invoice;
            }
        }
    }

    [Theory]
    [InlineData(5, 15)]
    [InlineData(28, 8)]
    [InlineData(31, 10)]
    public void MudarDias_ValeDoProximoCiclo_SemMexerNoAtualNemNosPassados(int newClosing, int newDue)
    {
        var card = Card();
        var calendar = Calendar(card);
        var (_, installments) = Buy(card, calendar, 300m, installments: 3); // ciclos dez, jan, fev
        var current = calendar.InvoiceFor(Today);
        var next = calendar.InvoiceOf(new DateOnly(2027, 1, 1));

        calendar.ChangeDays(newClosing, newDue, Today);

        Assert.Equal((D("2026-11-25"), D("2026-12-25"), D("2027-01-05")), (current.StartDate, current.ClosingDate, current.DueDate));
        Assert.Equal((D("2026-12-25"), new DateOnly(2027, 1, newClosing)), (next.StartDate, next.ClosingDate));
        Assert.Equal(next.ClosingDate, calendar.InvoiceOf(new DateOnly(2027, 2, 1)).StartDate);
        Assert.Equal(3, installments.Select(i => i.InvoiceId).Distinct().Count());
    }

    [Fact]
    public void MudarDias_CompraRetroativa_ContinuaNoCicloAntigo_EmTodoOAnoAnterior()
    {
        var old = Calendar(Card());
        var card = Card();
        var calendar = Calendar(card);

        calendar.ChangeDays(5, 15, Today);

        // As faturas gravadas são recarregadas numa instância nova, como na próxima requisição.
        var reloaded = Calendar(card, [.. calendar.Created]);
        for (var date = CardPurchase.OldestDate(Today); date <= Today; date = date.AddDays(1))
        {
            Assert.Equal(old.InvoiceFor(date).ClosingDate, reloaded.InvoiceFor(date).ClosingDate);
        }
    }

    [Fact]
    public void MudarDiasDuasVezes_NoMesmoCiclo_ValeAUltima()
    {
        var card = Card();
        var calendar = Calendar(card);

        calendar.ChangeDays(5, 15, Today);
        calendar.ChangeDays(20, 28, Today);

        Assert.Equal(D("2026-12-25"), calendar.InvoiceFor(Today).ClosingDate);
        var next = calendar.InvoiceFor(D("2026-12-25"));
        Assert.Equal((D("2027-01-20"), D("2027-01-28")), (next.ClosingDate, next.DueDate));
    }

    // ---------- Compra ----------

    [Theory]
    [InlineData("100", 3, "33.34", "33.33")]
    [InlineData("0.05", 4, "0.02", "0.01")]
    [InlineData("1200", 12, "100", "100")]
    [InlineData("999999999999.99", 48, "20833333333.48", "20833333333.33")]
    public void Parcelas_SomamOTotal_ComOsCentavosNaPrimeira(string total, int count, string first, string others)
    {
        var amount = decimal.Parse(total, System.Globalization.CultureInfo.InvariantCulture);
        var card = Card(Transaction.MaxAmount);

        var (_, installments) = Buy(card, Calendar(card), amount, installments: count);

        Assert.Equal(count, installments.Count);
        Assert.Equal(amount, installments.Sum(i => i.Amount));
        Assert.Equal(decimal.Parse(first, System.Globalization.CultureInfo.InvariantCulture), installments[0].Amount);
        Assert.All(installments.Skip(1), i => Assert.Equal(decimal.Parse(others, System.Globalization.CultureInfo.InvariantCulture), i.Amount));
        Assert.Equal(Enumerable.Range(1, count), installments.Select(i => i.Number));
    }

    [Fact]
    public void Parcelas_VaoParaFaturasSeguidas_APartirDaDaCompra_VirandoOAno()
    {
        var card = Card();
        var calendar = Calendar(card);

        var (_, installments) = Buy(card, calendar, 300m, installments: 3);

        var closings = installments.Select(i => calendar.Created.Single(v => v.Id == i.InvoiceId).ClosingDate);
        Assert.Equal([D("2026-12-25"), D("2027-01-25"), D("2027-02-25")], closings);
    }

    [Fact]
    public void Compra_AcimaDoDisponivel_Recusa_ENoLimiteExatoPassa()
    {
        var card = Card(1000m);

        AssertRule(() => Buy(card, Calendar(card), 400.01m, used: 600m), CreditCard.LimitExceededMessage);
        AssertRule(() => Buy(card, Calendar(card), 1200m, installments: 12), CreditCard.LimitExceededMessage); // o total, não a parcela
        Assert.Equal(0, card.OperationCount);
        Buy(card, Calendar(card), 400m, used: 600m);
        Assert.Equal(1, card.OperationCount);
    }

    [Fact]
    public void Compra_ComDadosInvalidos_Recusa()
    {
        var card = Card();
        var income = Category.CreateGlobal("Salário", CategoryKind.Income, Now);

        AssertRule(() => Buy(card, Calendar(card), 10m, Today.AddDays(1)), "A data da compra não pode ser futura.");
        AssertRule(() => Buy(card, Calendar(card), 10m, Today.AddYears(-1).AddDays(-1)), "A data da compra pode ser no máximo 1 ano antes de hoje.");
        AssertRule(() => Buy(card, Calendar(card), 0m), "O valor deve ser maior que zero.");
        AssertRule(() => Buy(card, Calendar(card), 10m, installments: 49), "O número de parcelas deve ser de 1 a 48.");
        AssertRule(() => Buy(card, Calendar(card), 0.02m, installments: 3), "O valor é baixo demais para esse número de parcelas.");
        AssertRule(() => CardPurchase.Register(card, Calendar(card), income, null, "x", 10m, Today, 1, 0m, Today, Now), "Despesa exige uma categoria de despesa.");
        AssertRule(() => CardPurchase.Register(card, Calendar(card), _food, null, "  ", 10m, Today, 1, 0m, Today, Now), "Descrição é obrigatória.");
    }

    // ---------- Estorno ----------

    [Fact]
    public void Estorno_ParcialETotal_AteOValorDaCompra()
    {
        var card = Card();
        var calendar = Calendar(card);
        var (purchase, _) = Buy(card, calendar, 100m, Today.AddDays(-2));

        AssertRule(() => purchase.Refund(card, calendar, 100.01m, 0m, Today, null, Today, Now), "O estorno não pode passar do valor da compra que ainda não foi estornado.");
        AssertRule(() => purchase.Refund(card, calendar, 60.01m, 40m, Today, null, Today, Now), "O estorno não pode passar do valor da compra que ainda não foi estornado.");
        AssertRule(() => purchase.Refund(card, calendar, 0m, 100m, Today, null, Today, Now), "A compra já foi totalmente estornada.");
        AssertRule(() => purchase.Refund(card, calendar, 10m, 0m, Today.AddDays(-3), null, Today, Now), "A data do estorno não pode ser anterior à da compra.");
        AssertRule(() => purchase.Refund(card, calendar, 10m, 0m, Today.AddDays(1), null, Today, Now), "A data do estorno não pode ser futura.");
        AssertRule(() => purchase.Refund(Card(), calendar, 10m, 0m, Today, null, Today, Now), "A compra não é deste cartão.");

        var refund = purchase.Refund(card, calendar, 60m, 40m, Today, " devolução ", Today, Now);
        Assert.Equal((60m, Today, "devolução", calendar.InvoiceFor(Today).Id), (refund.Amount, refund.Date, refund.Description, refund.InvoiceId));
    }

    // ---------- Pagamento ----------

    private Transaction Pay(CreditCard card, CardInvoice invoice, decimal amount, decimal remaining, DateOnly? date = null, DateOnly? today = null) =>
        Transaction.CreateCardPayment(card, invoice, _bank, amount, remaining, date ?? today ?? Today, null, today ?? Today, Now);

    [Fact]
    public void Pagamento_ReduzOSaldo_NaoTemCategoria_ENasceConfirmado()
    {
        var card = Card();
        var invoice = Calendar(card).InvoiceFor(Today);

        var payment = Pay(card, invoice, 40m, 100m);

        Assert.Equal((TransactionType.CardPayment, TransactionStatus.Confirmed, null, (Guid?)invoice.Id),
            (payment.Type, payment.Status, payment.CategoryId, payment.CardInvoiceId));
        Assert.Equal(-40m, payment.BalanceEffectOn(_bank.Id));
        AssertRule(() => payment.Recategorize(_food, null), Transaction.PaymentHasNoCategoryMessage);
        Assert.Equal(1, card.OperationCount);
    }

    [Fact]
    public void EstornoDoPagamento_DevolveOSaldo_EHerdaAFatura()
    {
        var card = Card();
        var payment = Pay(card, Calendar(card).InvoiceFor(Today), 40m, 100m);

        var reversal = payment.Reverse(Today, null, Today, Now);

        Assert.Equal((payment.CardInvoiceId, 40m), (reversal.CardInvoiceId, reversal.BalanceEffectOn(_bank.Id)));
    }

    [Fact]
    public void Pagamento_Invalido_Recusa()
    {
        var card = Card();
        var calendar = Calendar(card);
        var current = calendar.InvoiceFor(Today); // 25/11 a 24/12
        var next = calendar.InvoiceFor(D("2026-12-25"));

        AssertRule(() => Pay(card, current, 100.01m, 100m), "O pagamento não pode passar do valor que falta pagar na fatura.");
        AssertRule(() => Pay(card, current, 1m, 0m), "A fatura não tem valor a pagar.");
        AssertRule(() => Pay(card, next, 10m, 100m), "Fatura futura ainda não pode ser paga.");
        AssertRule(() => Pay(card, current, 10m, 100m, date: Today.AddDays(1)), "A data do pagamento não pode ser futura.");
        AssertRule(() => Pay(card, current, 10m, 100m, date: D("2026-11-24")), "A data do pagamento não pode ser anterior ao início da fatura.");
        AssertRule(() => Pay(Card(), current, 10m, 100m), "A fatura não é deste cartão.");
        _bank.Archive(Now);
        AssertRule(() => Pay(card, current, 10m, 100m), "A fonte financeira \"Banco\" está arquivada e não recebe lançamentos novos.");
        Assert.Equal(0, card.OperationCount);
    }

    // ---------- Situação e valores ----------

    [Theory]
    [InlineData("2026-11-24", 100, CardInvoiceStatus.Upcoming)]
    [InlineData("2026-11-25", 100, CardInvoiceStatus.Open)]
    [InlineData("2026-12-24", 0, CardInvoiceStatus.Open)]
    [InlineData("2026-12-25", 100, CardInvoiceStatus.Closed)]
    [InlineData("2026-12-25", 0, CardInvoiceStatus.Paid)]
    [InlineData("2027-01-05", 100, CardInvoiceStatus.Closed)]
    [InlineData("2027-01-06", 100, CardInvoiceStatus.Overdue)]
    [InlineData("2027-01-06", 0, CardInvoiceStatus.Paid)]
    public void Situacao_PelaDataEPeloQueFalta(string today, int remaining, CardInvoiceStatus expected) =>
        Assert.Equal(expected, Calendar(Card()).InvoiceFor(Today).StatusOn(D(today), remaining));

    [Fact]
    public void Extrato_CreditoPassaParaAsSeguintes_DividaNao()
    {
        var calendar = Calendar(Card());
        CardInvoice Invoice(int i) => calendar.InvoiceOf(new DateOnly(2026, 9, 1).AddMonths(i));

        // Fora de ordem de propósito: o extrato ordena.
        var statement = new CardStatement(
        [
            new InvoiceEntries(Invoice(3), 100m, 0m, 0m),
            new InvoiceEntries(Invoice(0), 100m, 0m, 30m), // falta 70: fica aqui
            new InvoiceEntries(Invoice(1), 100m, 250m, 0m), // crédito de 150
            new InvoiceEntries(Invoice(2), 100m, 0m, 0m), // abate 100, sobra 50
        ]);

        Assert.Equal([70m, 0m, 0m, 50m], statement.Invoices.Select(i => i.Remaining));
        Assert.Equal([0m, 0m, 150m, 50m], statement.Invoices.Select(i => i.CreditFromPrevious));
        Assert.Equal(120m, statement.UsedLimit);
        Assert.Equal(statement.UsedLimit, statement.Invoices.Sum(i => i.Remaining) - statement.Invoices[^1].CreditToNext);
    }
}
