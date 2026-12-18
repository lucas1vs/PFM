namespace PFM.Domain.Recurrences;

public enum RecurrenceStatus
{
    /// <summary>Gera ocorrências.</summary>
    Active,

    /// <summary>Não gera ocorrências até ser reativada; as datas da pausa não são geradas depois.</summary>
    Paused,

    /// <summary>Encerrada de vez: não gera mais nada e não volta a ficar ativa.</summary>
    Ended,
}
