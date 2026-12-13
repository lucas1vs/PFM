using FluentValidation;
using PFM.Application.FinancialSources;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Transactions;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Etapa 4 (movimentações): o saldo somado no SQL Server tem de bater, centavo a centavo, com a regra do domínio
/// (<see cref="Transaction.BalanceEffectOn"/>) aplicada aos mesmos lançamentos, em qualquer data.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SourceBalanceTests(SqlServerFixture database)
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SaldoDoBanco_BateComARegraDoDominio_EmTodasAsDatas(int seed)
    {
        var random = new Random(seed);
        var userId = await database.CreateUserAsync();
        var sources = new[]
        {
            FinancialSource.Create(userId, "Banco", FinancialSourceType.BankAccount, Now),
            FinancialSource.Create(userId, "Carteira", FinancialSourceType.Cash, Now),
            FinancialSource.Create(userId, "Vale-refeição", FinancialSourceType.MealVoucher, Now),
        };
        var salary = Category.Create(userId, "Salário", CategoryKind.Income, Now);
        var food = Category.Create(userId, "Comida", CategoryKind.Expense, Now);
        var transactions = new List<Transaction>();

        for (var i = 0; i < 120; i++)
        {
            var date = Today.AddDays(-random.Next(0, 90));
            var source = sources[random.Next(sources.Length)];
            var amount = random.Next(1, 100_000) / 100m;
            var pending = random.Next(4) == 0;
            var transaction = random.Next(4) switch
            {
                0 => Transaction.CreateIncomeOrExpense(userId, TransactionType.Income, source, salary, null, amount, date, null, pending, Today, Now),
                1 => Transaction.CreateIncomeOrExpense(userId, TransactionType.Expense, source, food, null, amount, date, null, pending, Today, Now),
                2 => Transaction.CreateTransfer(userId, source, sources.First(s => s != source), amount, date, null, pending, Today, Now),
                _ => Transaction.CreateAdjustment(userId, source, random.Next(2) == 0 ? amount : -amount, date, null, pending, Today, Now),
            };
            transactions.Add(transaction);

            if (pending && random.Next(2) == 0)
            {
                transaction.Cancel(Now);
            }
            else if (!pending && random.Next(4) == 0)
            {
                transactions.Add(transaction.Reverse(date.AddDays(random.Next(0, Today.DayNumber - date.DayNumber + 1)), null, Today, Now));
            }
        }

        await database.SaveAsync(userId, sources[0], [.. sources.Skip(1), salary, food, .. transactions]);
        // Lançamentos de outro usuário não podem vazar para o saldo.
        await OtherUserMovementsAsync();

        await using var context = database.CreateContext(userId);
        var service = new FinancialSourceService(context, new FakeCurrentUser(userId), TimeProvider.System,
            new InlineValidator<CreateFinancialSourceRequest>(), new InlineValidator<RenameFinancialSourceRequest>());

        var listed = await service.ListAsync(includeArchived: true);
        foreach (var source in sources)
        {
            Assert.Equal(transactions.Sum(t => t.BalanceEffectOn(source.Id)), listed.Single(s => s.Id == source.Id).Balance);

            foreach (var date in new[] { Today.AddDays(-91), Today.AddDays(-60), Today.AddDays(-30), Today.AddDays(-1), Today })
            {
                var expected = transactions.Where(t => t.Date <= date).Sum(t => t.BalanceEffectOn(source.Id));
                Assert.Equal(expected, (await service.GetBalanceAsync(source.Id, date)).Balance);
            }
        }

        Assert.Contains(transactions, t => t.IsReversal);
        Assert.Contains(transactions, t => t.Status == TransactionStatus.Pending);
        Assert.Contains(transactions, t => t.Status == TransactionStatus.Canceled);
    }

    private async Task OtherUserMovementsAsync()
    {
        var other = await database.CreateUserAsync();
        var bank = FinancialSource.Create(other, "Banco", FinancialSourceType.BankAccount, Now);
        var wallet = FinancialSource.Create(other, "Carteira", FinancialSourceType.Cash, Now);
        await database.SaveAsync(other, bank, wallet,
            Transaction.CreateAdjustment(other, bank, 5_000m, Today, null, false, Today, Now),
            Transaction.CreateTransfer(other, bank, wallet, 700m, Today, null, false, Today, Now));
    }
}
