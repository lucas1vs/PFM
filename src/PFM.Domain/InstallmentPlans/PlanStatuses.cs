namespace PFM.Domain.InstallmentPlans;

/// <summary>Situação de uma parcela, calculada na consulta.</summary>
public enum InstallmentStatus
{
    Pending,

    /// <summary>Em aberto com vencimento antes de hoje.</summary>
    Overdue,

    Paid,

    Canceled,
}

/// <summary>Situação de um compromisso, calculada na consulta.</summary>
public enum InstallmentPlanStatus
{
    /// <summary>Tem parcela em aberto.</summary>
    Active,

    /// <summary>Tudo pago.</summary>
    Settled,

    /// <summary>Sem parcela em aberto, com alguma cancelada.</summary>
    Ended,
}
