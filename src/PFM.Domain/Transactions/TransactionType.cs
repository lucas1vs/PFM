namespace PFM.Domain.Transactions;

/// <summary>Tipo do lançamento. Definido na criação, não muda.</summary>
public enum TransactionType
{
    /// <summary>Receita: entra na fonte. Exige categoria de receita.</summary>
    Income = 1,

    /// <summary>Despesa: sai da fonte. Exige categoria de despesa.</summary>
    Expense = 2,

    /// <summary>Transferência entre duas fontes do usuário. Sem categoria; não é receita nem despesa.</summary>
    Transfer = 3,

    /// <summary>
    /// Ajuste de saldo (saldo inicial ou acerto com o extrato): valor positivo ou negativo, sem categoria,
    /// fora dos relatórios de receita e despesa.
    /// </summary>
    Adjustment = 4,

    /// <summary>
    /// Pagamento de fatura de cartão: sai da fonte, sem categoria e fora das despesas (a despesa é a compra). Sempre
    /// confirmado e ligado à fatura.
    /// </summary>
    CardPayment = 5,
}
