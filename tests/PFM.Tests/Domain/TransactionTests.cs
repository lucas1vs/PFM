using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Domain.Transactions;

namespace PFM.Tests.Domain;

/// <summary>Etapa 1 (movimentações): regras do lançamento no domínio, sem banco.</summary>
public sealed class TransactionTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateOnly Today = new(2026, 12, 12);
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 15, 0, 0, TimeSpan.Zero);

    private readonly FinancialSource _nubank = Source("Nubank");
    private readonly FinancialSource _wallet = Source("Carteira", FinancialSourceType.Cash);
    private readonly Category _salary = Category.Create(UserId, "Salário", CategoryKind.Income, Now);
    private readonly Category _food = Category.CreateGlobal("Alimentação", CategoryKind.Expense, Now);

    private static FinancialSource Source(string name, FinancialSourceType type = FinancialSourceType.BankAccount, Guid? userId = null) =>
        FinancialSource.Create(userId ?? UserId, name, type, Now);

    private Transaction Expense(decimal amount = 50m, DateOnly? date = null, bool pending = false, string? description = null) =>
        Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, _food, null, amount, date ?? Today, description, pending, Today, Now);

    private Transaction Income(decimal amount = 3000m, bool pending = false) =>
        Transaction.CreateIncomeOrExpense(UserId, TransactionType.Income, _nubank, _salary, null, amount, Today, null, pending, Today, Now);

    private Transaction Transfer(decimal amount = 200m, bool pending = false) =>
        Transaction.CreateTransfer(UserId, _nubank, _wallet, amount, Today, null, pending, Today, Now);

    private static void AssertRule(Action action, string message) =>
        Assert.Equal(message, Assert.Throws<DomainException>(action).Message);

    // ---------- Criação ----------

    [Fact]
    public void Criar_NasceConfirmado_PorPadrao()
    {
        var expense = Expense(description: "  Mercado  ");

        Assert.Equal(TransactionStatus.Confirmed, expense.Status);
        Assert.Equal(Now, expense.ConfirmedAt);
        Assert.Equal("Mercado", expense.Description);
        Assert.Equal(_nubank.Id, expense.SourceId);
        Assert.Equal(_food.Id, expense.CategoryId);
        Assert.Null(expense.DestinationSourceId);
        Assert.NotEqual(Guid.Empty, expense.Id);
    }

    [Fact]
    public void Criar_Previsto_PodeTerDataFutura_ENaoTemConfirmacao()
    {
        var pending = Expense(date: Today.AddDays(10), pending: true);

        Assert.Equal(TransactionStatus.Pending, pending.Status);
        Assert.Null(pending.ConfirmedAt);
    }

    [Fact]
    public void Criar_ConfirmadoComDataFutura_EhRecusado()
    {
        AssertRule(() => Expense(date: Today.AddDays(1)), "Lançamento com data futura só pode ser criado como previsto.");
    }

    [Fact]
    public void Criar_PrevistoComDataPassada_EhPermitido()
    {
        Assert.Equal(TransactionStatus.Pending, Expense(date: Today.AddDays(-5), pending: true).Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void Valor_ZeroOuNegativo_EhRecusado(decimal amount)
    {
        AssertRule(() => Expense(amount), "O valor deve ser maior que zero.");
    }

    [Fact]
    public void Valor_ComMaisDeDuasCasas_EhRecusado()
    {
        AssertRule(() => Expense(10.005m), "O valor deve ter no máximo 2 casas decimais.");
    }

    [Fact]
    public void Valor_AcimaDoLimite_EhRecusado_EOLimiteEhAceito()
    {
        Assert.Equal(Transaction.MaxAmount, Expense(Transaction.MaxAmount).Amount);
        AssertRule(() => Expense(Transaction.MaxAmount + 0.01m), Transaction.AmountOutOfRangeMessage);
    }

    [Fact]
    public void Descricao_VaziaViraNula_ELongaEhRecusada()
    {
        Assert.Null(Expense(description: "   ").Description);
        AssertRule(() => Expense(description: new string('x', 201)), "Descrição deve ter no máximo 200 caracteres.");
    }

    [Fact]
    public void ReceitaComCategoriaDeDespesa_EDespesaComCategoriaDeReceita_SaoRecusadas()
    {
        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Income, _nubank, _food, null, 10m, Today, null, false, Today, Now),
            "Receita exige uma categoria de receita.");
        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, _salary, null, 10m, Today, null, false, Today, Now),
            "Despesa exige uma categoria de despesa.");
    }

    [Fact]
    public void CreateIncomeOrExpense_ComOutroTipo_EhRecusado()
    {
        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Transfer, _nubank, _food, null, 10m, Today, null, false, Today, Now),
            "Use este método só para receita ou despesa.");
    }

    [Fact]
    public void CategoriaArquivada_OuSubcategoriaDePrincipalArquivada_NaoRecebeLancamento()
    {
        var archived = Category.Create(UserId, "Antiga", CategoryKind.Expense, Now);
        archived.Archive(Now);
        var parent = Category.Create(UserId, "Carro", CategoryKind.Expense, Now);
        var fuel = parent.CreateSubcategory(UserId, "Combustível", Now);
        parent.Archive(Now);

        const string message = "A categoria está arquivada (ou a categoria principal dela está) e não recebe lançamentos novos.";
        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, archived, null, 10m, Today, null, false, Today, Now), message);
        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, fuel, parent, 10m, Today, null, false, Today, Now), message);
    }

    [Fact]
    public void SubcategoriaDeGlobal_EhAceita()
    {
        var market = _food.CreateSubcategory(UserId, "Mercado", Now);

        var expense = Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, market, _food, 10m, Today, null, false, Today, Now);

        Assert.Equal(market.Id, expense.CategoryId);
    }

    [Fact]
    public void FonteOuCategoriaDeOutroUsuario_SaoRecusadas()
    {
        var otherUser = Guid.NewGuid();
        var otherSource = Source("Dele", userId: otherUser);
        var otherCategory = Category.Create(otherUser, "Dele", CategoryKind.Expense, Now);

        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, otherSource, _food, null, 10m, Today, null, false, Today, Now),
            "A fonte financeira não pertence ao usuário.");
        AssertRule(() => Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, otherCategory, null, 10m, Today, null, false, Today, Now),
            "A categoria não pertence ao usuário.");
        AssertRule(() => Transaction.CreateTransfer(UserId, _nubank, otherSource, 10m, Today, null, false, Today, Now),
            "A fonte financeira não pertence ao usuário.");
    }

    [Fact]
    public void FonteArquivada_NaoRecebeLancamentoNovo_NemComoDestino()
    {
        _wallet.Archive(Now);

        const string message = "A fonte financeira \"Carteira\" está arquivada e não recebe lançamentos novos.";
        AssertRule(() => Transaction.CreateAdjustment(UserId, _wallet, 10m, Today, null, false, Today, Now), message);
        AssertRule(() => Transfer(), message);
        AssertRule(() => Transfer(pending: true), message);
    }

    [Fact]
    public void Transferencia_SemCategoria_EEntreFontesDiferentes()
    {
        var transfer = Transfer();

        Assert.Equal(_wallet.Id, transfer.DestinationSourceId);
        Assert.Null(transfer.CategoryId);
        AssertRule(() => Transaction.CreateTransfer(UserId, _nubank, _nubank, 10m, Today, null, false, Today, Now),
            "A fonte de origem e a de destino devem ser diferentes.");
    }

    [Fact]
    public void Ajuste_PodeSerNegativo_MasNaoZero()
    {
        var adjustment = Transaction.CreateAdjustment(UserId, _nubank, -150.50m, Today, "Acerto com o extrato", false, Today, Now);

        Assert.Equal(-150.50m, adjustment.Amount);
        Assert.Null(adjustment.CategoryId);
        AssertRule(() => Transaction.CreateAdjustment(UserId, _nubank, 0m, Today, null, false, Today, Now), "O valor do ajuste não pode ser zero.");
    }

    // ---------- Confirmar ----------

    [Fact]
    public void Confirmar_Previsto_PassaAEntrarNoSaldo()
    {
        var pending = Expense(pending: true);
        Assert.Equal(0m, pending.BalanceEffectOn(_nubank.Id));

        pending.Confirm(_nubank, null, Today, Now.AddHours(1));

        Assert.Equal(TransactionStatus.Confirmed, pending.Status);
        Assert.Equal(Now.AddHours(1), pending.ConfirmedAt);
        Assert.Equal(-50m, pending.BalanceEffectOn(_nubank.Id));
    }

    [Fact]
    public void Confirmar_ComDataFutura_EhRecusado_AteADataChegar()
    {
        var pending = Expense(date: Today.AddDays(3), pending: true);

        AssertRule(() => pending.Confirm(_nubank, null, Today, Now), "Lançamento com data futura não pode ser confirmado. Altere a data antes.");
        pending.Confirm(_nubank, null, Today.AddDays(3), Now);
        Assert.Equal(TransactionStatus.Confirmed, pending.Status);
    }

    [Fact]
    public void Confirmar_ComFonteOuDestinoArquivado_EhRecusado()
    {
        var pendingExpense = Expense(pending: true);
        var pendingTransfer = Transfer(pending: true);
        _wallet.Archive(Now);

        AssertRule(() => pendingTransfer.Confirm(_nubank, _wallet, Today, Now),
            "A fonte financeira \"Carteira\" está arquivada e não recebe lançamentos novos.");
        _nubank.Archive(Now);
        AssertRule(() => pendingExpense.Confirm(_nubank, null, Today, Now),
            "A fonte financeira \"Nubank\" está arquivada e não recebe lançamentos novos.");
        Assert.Equal(TransactionStatus.Pending, pendingExpense.Status);
    }

    [Fact]
    public void Confirmar_ComOutrasFontes_OuJaConfirmado_EhRecusado()
    {
        var pending = Transfer(pending: true);

        AssertRule(() => pending.Confirm(_wallet, _nubank, Today, Now), "Informe as fontes deste lançamento.");
        pending.Confirm(_nubank, _wallet, Today, Now);
        AssertRule(() => pending.Confirm(_nubank, _wallet, Today, Now), "Só um lançamento previsto pode ser confirmado.");
    }

    // ---------- Cancelar ----------

    [Fact]
    public void Cancelar_Previsto_FicaNoHistoricoSemEfeito_MesmoComFonteArquivada()
    {
        var pending = Expense(pending: true);
        _nubank.Archive(Now);

        pending.Cancel(Now);

        Assert.Equal(TransactionStatus.Canceled, pending.Status);
        Assert.Equal(Now, pending.CanceledAt);
        Assert.Equal(0m, pending.BalanceEffectOn(_nubank.Id));
        AssertRule(() => pending.Cancel(Now), "Só um lançamento previsto pode ser cancelado. Lançamento confirmado é estornado.");
    }

    [Fact]
    public void Cancelar_Confirmado_EhRecusado()
    {
        AssertRule(() => Expense().Cancel(Now), "Só um lançamento previsto pode ser cancelado. Lançamento confirmado é estornado.");
    }

    // ---------- Estornar ----------

    [Fact]
    public void Estornar_CriaLancamentoInversoLigado_EOSaldoVolta()
    {
        var expense = Expense(80m, Today.AddDays(-3), description: "Pizza");

        var reversal = expense.Reverse(Today, description: null, Today, Now);

        Assert.True(expense.IsReversed);
        Assert.Equal(Now, expense.ReversedAt);
        Assert.True(reversal.IsReversal);
        Assert.Equal(expense.Id, reversal.ReversalOfId);
        Assert.NotEqual(expense.Id, reversal.Id);
        Assert.Equal((TransactionType.Expense, TransactionStatus.Confirmed, 80m, Today, "Pizza", expense.SourceId, expense.CategoryId),
            (reversal.Type, reversal.Status, reversal.Amount, reversal.Date, reversal.Description, reversal.SourceId, reversal.CategoryId));
        Assert.Equal(-80m, expense.BalanceEffectOn(_nubank.Id));
        Assert.Equal(80m, reversal.BalanceEffectOn(_nubank.Id));
    }

    [Fact]
    public void Estornar_ComDescricaoPropria_ETransferencia_DevolveNasDuasFontes()
    {
        var transfer = Transfer(200m);

        var reversal = transfer.Reverse(Today, "Transferência errada", Today, Now);

        Assert.Equal("Transferência errada", reversal.Description);
        Assert.Equal(0m, transfer.BalanceEffectOn(_nubank.Id) + reversal.BalanceEffectOn(_nubank.Id));
        Assert.Equal(0m, transfer.BalanceEffectOn(_wallet.Id) + reversal.BalanceEffectOn(_wallet.Id));
    }

    [Fact]
    public void Estornar_ValeComFonteECategoriaArquivadas()
    {
        var category = Category.Create(UserId, "Academia", CategoryKind.Expense, Now);
        var expense = Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, category, null, 99.90m, Today, null, false, Today, Now);
        _nubank.Archive(Now);
        category.Archive(Now);

        var reversal = expense.Reverse(Today, null, Today, Now);

        Assert.Equal(category.Id, reversal.CategoryId);
    }

    [Fact]
    public void Estornar_RegrasDeQuemEQuando()
    {
        var expense = Expense(date: Today.AddDays(-2));

        AssertRule(() => Expense(pending: true).Reverse(Today, null, Today, Now),
            "Só um lançamento confirmado pode ser estornado. Lançamento previsto é cancelado.");
        AssertRule(() => expense.Reverse(Today.AddDays(1), null, Today, Now), "A data do estorno não pode ser futura.");
        AssertRule(() => expense.Reverse(Today.AddDays(-3), null, Today, Now), "A data do estorno não pode ser anterior à do lançamento.");

        var reversal = expense.Reverse(Today, null, Today, Now);

        AssertRule(() => expense.Reverse(Today, null, Today, Now), "O lançamento já foi estornado.");
        AssertRule(() => reversal.Reverse(Today, null, Today, Now), "Um estorno não pode ser estornado.");
    }

    // ---------- Editar ----------

    [Fact]
    public void EditarPrevisto_MudaValorDataDescricaoFonteECategoria()
    {
        var pending = Expense(pending: true);
        var market = _food.CreateSubcategory(UserId, "Mercado", Now);

        pending.EditPending(_wallet, null, market, _food, 120.40m, Today.AddDays(7), "Feira do mês");

        Assert.Equal((_wallet.Id, market.Id, 120.40m, Today.AddDays(7), "Feira do mês"),
            (pending.SourceId, pending.CategoryId, pending.Amount, pending.Date, pending.Description));
        Assert.Equal(TransactionType.Expense, pending.Type);
    }

    [Fact]
    public void EditarTransferenciaPrevista_PodeTrocarOrigemEDestino()
    {
        var pending = Transfer(pending: true);

        pending.EditPending(_wallet, _nubank, null, null, 200m, Today, null);

        Assert.Equal((_wallet.Id, (Guid?)_nubank.Id), (pending.SourceId, pending.DestinationSourceId));
    }

    [Fact]
    public void EditarPrevisto_QueFalha_DeixaOLancamentoComoEstava()
    {
        var pending = Expense(50m, pending: true, description: "Original");
        var archived = Source("Velha");
        archived.Archive(Now);

        AssertRule(() => pending.EditPending(_wallet, null, _salary, null, 99m, Today.AddDays(1), "Nova"),
            "Despesa exige uma categoria de despesa.");
        AssertRule(() => pending.EditPending(archived, null, _food, null, 99m, Today, "Nova"),
            "A fonte financeira \"Velha\" está arquivada e não recebe lançamentos novos.");

        Assert.Equal((_nubank.Id, _food.Id, 50m, Today, "Original"),
            (pending.SourceId, pending.CategoryId, pending.Amount, pending.Date, pending.Description));
    }

    [Fact]
    public void EditarPrevisto_ExigeOsCamposDoTipo()
    {
        AssertRule(() => Expense(pending: true).EditPending(_nubank, null, null, null, 10m, Today, null), "Categoria é obrigatória.");
        AssertRule(() => Expense(pending: true).EditPending(_nubank, _wallet, _food, null, 10m, Today, null), "Só transferência tem fonte de destino.");
        AssertRule(() => Transfer(pending: true).EditPending(_nubank, null, null, null, 10m, Today, null), "Informe a fonte de destino da transferência.");
        AssertRule(() => Transfer(pending: true).EditPending(_nubank, _wallet, _food, null, 10m, Today, null), "Transferência e ajuste não têm categoria.");
    }

    [Fact]
    public void EditarValorDataOuFonte_DeConfirmado_EhRecusado()
    {
        AssertRule(() => Expense().EditPending(_nubank, null, _food, null, 10m, Today, null),
            "Só um lançamento previsto pode ter valor, data ou fonte alterados. Corrija um confirmado com estorno.");
    }

    [Fact]
    public void Descricao_MudaEmPrevistoEConfirmado_MasNaoEmCancelado()
    {
        var confirmed = Expense();
        var canceled = Expense(pending: true);
        canceled.Cancel(Now);

        confirmed.Describe("  Almoço ");

        Assert.Equal("Almoço", confirmed.Description);
        AssertRule(() => canceled.Describe("x"), "Lançamento cancelado não pode ser alterado.");
    }

    [Fact]
    public void Recategorizar_Confirmado_MudaSoACategoria_ENaoOSaldo()
    {
        var confirmed = Expense(30m);
        var delivery = Category.Create(UserId, "Delivery", CategoryKind.Expense, Now);

        confirmed.Recategorize(delivery, null);

        Assert.Equal(delivery.Id, confirmed.CategoryId);
        Assert.Equal(-30m, confirmed.BalanceEffectOn(_nubank.Id));
        AssertRule(() => confirmed.Recategorize(_salary, null), "Despesa exige uma categoria de despesa.");
    }

    [Fact]
    public void Recategorizar_PrevistoEstornadoOuEstorno_EhRecusado()
    {
        var expense = Expense();
        var reversal = expense.Reverse(Today, null, Today, Now);

        AssertRule(() => Expense(pending: true).Recategorize(_food, null), "Use a edição do lançamento previsto para mudar a categoria.");
        const string message = "A categoria de um lançamento estornado (ou de um estorno) não pode mudar.";
        AssertRule(() => expense.Recategorize(_food, null), message);
        AssertRule(() => reversal.Recategorize(_food, null), message);
    }

    [Fact]
    public void Recategorizar_TransferenciaOuAjuste_EhRecusado_SemMudarNada()
    {
        var transfer = Transfer();
        var adjustment = Transaction.CreateAdjustment(UserId, _nubank, 100m, Today, null, false, Today, Now);

        AssertRule(() => transfer.Recategorize(_food, null), Transaction.NoCategoryMessage);
        AssertRule(() => adjustment.Recategorize(_food, null), Transaction.NoCategoryMessage);
        Assert.Null(transfer.CategoryId);
        Assert.Null(adjustment.CategoryId);
    }

    // ---------- Saldo ----------

    [Fact]
    public void Saldo_SomaSoOsConfirmados_EPodeFicarNegativo()
    {
        var expense = Expense(500m);
        var transactions = new List<Transaction>
        {
            Transaction.CreateAdjustment(UserId, _nubank, 100m, Today, "Saldo inicial", false, Today, Now),
            Income(1000m),
            expense,
            Transfer(300m),
            Expense(9999m, pending: true),
            Transaction.CreateAdjustment(UserId, _wallet, -20m, Today, null, false, Today, Now),
            expense.Reverse(Today, null, Today, Now),
            Expense(2000m),
        };

        // Nubank: 100 + 1000 - 500 - 300 + 500 (estorno) - 2000 = -1200 (negativo é permitido).
        Assert.Equal(-1200m, transactions.Sum(t => t.BalanceEffectOn(_nubank.Id)));
        // Carteira: +300 da transferência - 20 de ajuste.
        Assert.Equal(280m, transactions.Sum(t => t.BalanceEffectOn(_wallet.Id)));
        Assert.Equal(0m, transactions.Sum(t => t.BalanceEffectOn(Guid.NewGuid())));
    }
    // ---------- Limites do valor (revisão da PR #3) ----------

    private Transaction Adjustment(decimal amount, bool pending = false) =>
        Transaction.CreateAdjustment(UserId, _nubank, amount, Today, null, pending, Today, Now);

    [Fact]
    public void Valor_DecimalMinValue_NaDespesa_EhRecusadoPelaRegraDoSinal()
    {
        AssertRule(() => Expense(decimal.MinValue), "O valor deve ser maior que zero.");
    }

    [Fact]
    public void Valor_DecimalMinValue_NoAjuste_EhRecusadoPeloLimite()
    {
        AssertRule(() => Adjustment(decimal.MinValue), Transaction.AmountOutOfRangeMessage);
    }

    [Fact]
    public void Valor_DecimalMaxValue_EhRecusadoPeloLimite_NaDespesaENoAjuste()
    {
        AssertRule(() => Expense(decimal.MaxValue), Transaction.AmountOutOfRangeMessage);
        AssertRule(() => Adjustment(decimal.MaxValue), Transaction.AmountOutOfRangeMessage);
    }

    [Fact]
    public void Valor_AcimaDoLimitePositivo_EAbaixoDoLimiteNegativo_SaoRecusados()
    {
        AssertRule(() => Expense(Transaction.MaxAmount + 0.01m), Transaction.AmountOutOfRangeMessage);
        AssertRule(() => Adjustment(Transaction.MaxAmount + 0.01m), Transaction.AmountOutOfRangeMessage);
        AssertRule(() => Adjustment(-Transaction.MaxAmount - 0.01m), Transaction.AmountOutOfRangeMessage);
    }

    [Theory]
    [InlineData(TransactionType.Expense, "999999999999.99")]
    [InlineData(TransactionType.Expense, "0.01")]
    [InlineData(TransactionType.Income, "999999999999.99")]
    [InlineData(TransactionType.Adjustment, "999999999999.99")]
    [InlineData(TransactionType.Adjustment, "-999999999999.99")]
    [InlineData(TransactionType.Adjustment, "-0.01")]
    public void Valor_NosLimitesPermitidos_EhAceito(TransactionType type, string text)
    {
        var amount = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        var transaction = type == TransactionType.Adjustment
            ? Adjustment(amount)
            : Transaction.CreateIncomeOrExpense(UserId, type, _nubank, type == TransactionType.Income ? _salary : _food, null,
                amount, Today, null, false, Today, Now);

        Assert.Equal(amount, transaction.Amount);
    }

    [Theory]
    [InlineData("10.005")]
    [InlineData("-10.005")]
    [InlineData("0.001")]
    public void Valor_ComMaisDeDuasCasas_EhRecusado_TambemNoAjuste(string text)
    {
        var amount = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        const string message = "O valor deve ter no máximo 2 casas decimais.";

        AssertRule(() => Adjustment(amount), message);
        if (amount > 0)
        {
            AssertRule(() => Expense(amount), message);
        }
    }

    [Fact]
    public void EditarPrevisto_ComDecimalMinValue_EhRecusado_ENadaMuda()
    {
        var adjustment = Adjustment(-50m, pending: true);

        AssertRule(() => adjustment.EditPending(_nubank, null, null, null, decimal.MinValue, Today, null), Transaction.AmountOutOfRangeMessage);
        Assert.Equal(-50m, adjustment.Amount);
    }

    // ---------- Previsto com fonte ou categoria arquivada (revisão da PR #3) ----------

    [Fact]
    public void PrevistoComFonteECategoriaArquivadas_DescricaoMuda_MasValorEConfirmacaoNao()
    {
        var category = Category.Create(UserId, "Antiga", CategoryKind.Expense, Now);
        var pending = Transaction.CreateIncomeOrExpense(UserId, TransactionType.Expense, _nubank, category, null, 40m, Today, "Ofx", true, Today, Now);
        _nubank.Archive(Now);
        category.Archive(Now);

        pending.Describe("  Conta de luz ");
        Assert.Equal("Conta de luz", pending.Description);

        // Alteração financeira continua revalidando tudo, mesmo mantendo a fonte e a categoria.
        AssertRule(() => pending.EditPending(_nubank, null, category, null, 41m, Today, "Conta de luz"),
            "A fonte financeira \"Nubank\" está arquivada e não recebe lançamentos novos.");
        AssertRule(() => pending.Confirm(_nubank, null, Today, Now),
            "A fonte financeira \"Nubank\" está arquivada e não recebe lançamentos novos.");
        Assert.Equal((40m, TransactionStatus.Pending, _nubank.Id, (Guid?)category.Id), (pending.Amount, pending.Status, pending.SourceId, pending.CategoryId));
    }
}
