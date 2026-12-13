namespace PFM.Domain.Transactions;

/// <summary>Situação do lançamento. Só o confirmado entra no saldo.</summary>
public enum TransactionStatus
{
    /// <summary>Previsto (agendado): ainda não afeta o saldo. Pode ter data futura.</summary>
    Pending = 1,

    /// <summary>Confirmado: entra no saldo. Correção de valor, data ou fonte é feita por estorno.</summary>
    Confirmed = 2,

    /// <summary>Cancelado: era previsto e nunca afetou o saldo. Fica no histórico, sem alteração.</summary>
    Canceled = 3,
}
