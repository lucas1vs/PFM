using Microsoft.EntityFrameworkCore;
using PFM.Domain.Accounts;
using PFM.Domain.Budgets;
using PFM.Domain.Categories;
using PFM.Domain.CreditCards;
using PFM.Domain.InstallmentPlans;
using PFM.Domain.NetWorth;
using PFM.Domain.Recurrences;
using PFM.Domain.SavingsBoxes;
using PFM.Domain.Transactions;

namespace PFM.Application.Common.Persistence;

/// <summary>
/// Acesso da Application aos dados, sem repositórios: só os DbSets que os casos de uso precisam e o SaveChanges.
/// <para>
/// A implementação é o <c>AppDbContext</c> da Infrastructure, que continua responsável pelo isolamento
/// por usuário (filtro global nas consultas) e pela proteção de dono no <c>SaveChangesAsync</c>.
/// </para>
/// </summary>
public interface IAppDbContext
{
    DbSet<FinancialSource> FinancialSources { get; }

    DbSet<Category> Categories { get; }

    DbSet<Transaction> Transactions { get; }

    DbSet<Recurrence> Recurrences { get; }

    DbSet<RecurrenceOccurrence> RecurrenceOccurrences { get; }

    DbSet<CreditCard> CreditCards { get; }

    DbSet<CardInvoice> CardInvoices { get; }

    DbSet<CardPurchase> CardPurchases { get; }

    DbSet<CardInstallment> CardInstallments { get; }

    DbSet<CardRefund> CardRefunds { get; }

    DbSet<InstallmentPlan> InstallmentPlans { get; }

    DbSet<PlanInstallment> PlanInstallments { get; }

    DbSet<InstallmentPayment> InstallmentPayments { get; }

    DbSet<InstallmentChange> InstallmentChanges { get; }

    DbSet<SavingsBox> SavingsBoxes { get; }

    DbSet<SavingsBoxClosure> SavingsBoxClosures { get; }

    DbSet<Budget> Budgets { get; }

    DbSet<BudgetItem> BudgetItems { get; }

    DbSet<BudgetClosure> BudgetClosures { get; }

    DbSet<BudgetClosureItem> BudgetClosureItems { get; }

    DbSet<NetWorthSnapshot> NetWorthSnapshots { get; }

    DbSet<NetWorthCorrection> NetWorthCorrections { get; }

    /// <summary>
    /// Executa várias consultas como se fossem um instante só: nenhuma gravação de outra requisição aparece pela metade. Só
    /// para leitura (nada de <see cref="SaveChangesAsync"/> dentro), porque pode ser repetida. Bloqueia por um momento quem
    /// grava nos mesmos dados: use só quando o resultado depende de várias consultas concordarem entre si. Uma chamada dentro
    /// de outra faz parte do mesmo instante.
    /// </summary>
    Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken cancellationToken = default);

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
