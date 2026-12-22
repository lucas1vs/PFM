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

    /// <summary>Dinheiro de uma caixinha (<see cref="SavingsBoxes.SavingsBox"/>). Só é criada e movimentada pelas rotas da caixinha.</summary>
    SavingsBox = 7,
}

public static class FinancialSourceTypes
{
    /// <summary>
    /// Benefícios de uso restrito (VR, VA e VT): não são dinheiro livre, e por isso não entram na renda do orçamento
    /// (decisão 3 de 22/12).
    /// </summary>
    public static readonly IReadOnlyList<FinancialSourceType> Benefits =
        [FinancialSourceType.MealVoucher, FinancialSourceType.FoodVoucher, FinancialSourceType.TransportVoucher];
}
