using Microsoft.EntityFrameworkCore;
using PFM.API.ErrorHandling;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.CreditCards;
using PFM.Infrastructure.Identity;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Etapa 1: só a violação dos índices únicos de nome de FinancialSources e Categories vira 409 (SQL Server real).
/// Índice único de outras tabelas (ex.: AspNetUsers) continua 500, para o /register não revelar e-mails.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class UniqueViolationDetectionTests(SqlServerFixture database)
{
    [Fact]
    public async Task CategoriaComMesmoNome_EhNomeDuplicado_EVira409()
    {
        var name = $"Global {Guid.NewGuid():N}";
        await database.CreateGlobalCategoryAsync(name, CategoryKind.Expense);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
            database.CreateGlobalCategoryAsync(name.ToUpperInvariant(), CategoryKind.Expense));

        Assert.True(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));
        Assert.Equal(409, ExpectedExceptionHandler.Classify(ex)?.Status);
    }

    [Fact]
    public async Task FonteComMesmoNomeDoMesmoUsuario_EhNomeDuplicado()
    {
        var userId = await database.CreateUserAsync();
        await database.SaveAsync(userId, FinancialSource.Create(userId, "Nubank", FinancialSourceType.BankAccount, DateTimeOffset.UtcNow));

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
            database.SaveAsync(userId, FinancialSource.Create(userId, "nubank", FinancialSourceType.Cash, DateTimeOffset.UtcNow)));

        Assert.True(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));
    }

    [Fact]
    public async Task FonteArquivada_NaoOcupaONome_NoIndiceFiltrado()
    {
        // Etapa 0 (12/12): o índice único só vale entre as fontes ativas.
        var userId = await database.CreateUserAsync();
        var archived = FinancialSource.Create(userId, "Inter", FinancialSourceType.BankAccount, DateTimeOffset.UtcNow);
        archived.Archive(DateTimeOffset.UtcNow);
        var archivedToo = FinancialSource.Create(userId, "INTER", FinancialSourceType.BankAccount, DateTimeOffset.UtcNow);
        archivedToo.Archive(DateTimeOffset.UtcNow);
        await database.SaveAsync(userId, archived);
        await database.SaveAsync(userId, archivedToo);

        // Uma ativa com o mesmo nome entra; uma segunda ativa, não.
        await database.SaveAsync(userId, FinancialSource.Create(userId, "inter", FinancialSourceType.BankAccount, DateTimeOffset.UtcNow));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
            database.SaveAsync(userId, FinancialSource.Create(userId, "Inter", FinancialSourceType.Cash, DateTimeOffset.UtcNow)));

        Assert.True(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));
    }

    [Fact]
    public async Task ReativarFonteComNomeDeOutraAtiva_OBancoRecusa_MesmoSemOServico()
    {
        var userId = await database.CreateUserAsync();
        var archived = FinancialSource.Create(userId, "Caixa", FinancialSourceType.BankAccount, DateTimeOffset.UtcNow);
        archived.Archive(DateTimeOffset.UtcNow);
        await database.SaveAsync(userId, archived);
        await database.SaveAsync(userId, FinancialSource.Create(userId, "caixa", FinancialSourceType.BankAccount, DateTimeOffset.UtcNow));

        await using var context = database.CreateContext(userId);
        var tracked = await context.FinancialSources.SingleAsync(s => s.Id == archived.Id);
        tracked.Unarchive();

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.True(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));
    }

    [Fact]
    public async Task IndiceUnicoDoAspNetUsers_NaoVira409_EVaiParaO500()
    {
        // Cadastro simultâneo do mesmo e-mail: o índice único do Identity (UserNameIndex) recusa o segundo.
        var normalized = $"USER-{Guid.NewGuid():N}@EXAMPLE.COM";
        await AddUserAsync(normalized);

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => AddUserAsync(normalized));

        Assert.Contains("UserNameIndex", ex.InnerException!.Message, StringComparison.Ordinal); // é mesmo um 2601
        Assert.False(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));
        Assert.Null(ExpectedExceptionHandler.Classify(ex));
    }

    [Fact]
    public async Task OutroErroDeBanco_NaoEhNomeDuplicado_EVaiParaO500()
    {
        // Usuário que não existe em AspNetUsers: violação de FK (547), não de índice único.
        var missingUser = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
            database.SaveAsync(missingUser, FinancialSource.Create(missingUser, "Carteira", FinancialSourceType.Cash, DateTimeOffset.UtcNow)));

        Assert.False(ExpectedExceptionHandler.IsDuplicateNameViolation(ex));
        Assert.Null(ExpectedExceptionHandler.Classify(ex));
    }

    [Fact]
    public async Task IndicesDoHandler_BatemComOsIndicesUnicosDoModelo()
    {
        // Se um índice for renomeado (ou um novo for criado), o 409 não pode deixar de funcionar em silêncio.
        await using var context = database.CreateContext(currentUserId: null);
        var modelIndexes = new[] { typeof(FinancialSource), typeof(Category), typeof(CreditCard) }
            .SelectMany(type => context.Model.FindEntityType(type)!.GetIndexes())
            .Where(index => index.IsUnique)
            .Select(index => index.GetDatabaseName()!)
            .ToHashSet();

        Assert.Equal(modelIndexes.Order(), ExpectedExceptionHandler.DuplicateNameIndexes.Order());
    }

    private async Task AddUserAsync(string normalizedUserName)
    {
        await using var context = database.CreateContext(currentUserId: null);
        context.Users.Add(new AppUser
        {
            Id = Guid.NewGuid(),
            UserName = normalizedUserName.ToLowerInvariant(),
            NormalizedUserName = normalizedUserName,
        });
        await context.SaveChangesAsync();
    }
}
