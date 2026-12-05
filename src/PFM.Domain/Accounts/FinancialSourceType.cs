namespace PFM.Domain.Accounts;

/// <summary>
/// Tipos de fonte financeira definidos no plano do projeto.
/// </summary>
public enum FinancialSourceType
{
    /// <summary>Conta bancária.</summary>
    BankAccount = 1,

    /// <summary>Carteira / dinheiro em espécie.</summary>
    Cash = 2,

    /// <summary>VR – vale-refeição.</summary>
    MealVoucher = 3,

    /// <summary>VA – vale-alimentação.</summary>
    FoodVoucher = 4,

    /// <summary>VT – vale-transporte.</summary>
    TransportVoucher = 5,

    /// <summary>Outras fontes.</summary>
    Other = 6,
}
