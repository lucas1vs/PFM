using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Logins do banco criados pelo script do repositório. Que a API funciona inteira com o <c>pfm_app</c> é provado por todos os testes
/// de API: eles usam essa conexão (<see cref="SqlServerFixture.ConnectionString"/>).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class LeastPrivilegeTests(SqlServerFixture database)
{
    [Fact]
    public async Task TestesDaApi_RodamComOPfmApp_SoComLeituraEGravacao()
    {
        await using var context = database.CreateContext(null);

        Assert.Equal("pfm_app", await context.Database.SqlQuery<string>($"SELECT SUSER_SNAME() AS Value").SingleAsync());
        var roles = await context.Database.SqlQuery<string>($"""
            SELECT r.name AS Value FROM sys.database_role_members m
            JOIN sys.database_principals r ON r.principal_id = m.role_principal_id
            WHERE m.member_principal_id = USER_ID()
            """).ToListAsync();
        Assert.Equal(["db_datareader", "db_datawriter"], roles.Order(StringComparer.Ordinal));
        Assert.Equal(0, await context.Database.SqlQuery<int>($"SELECT IS_SRVROLEMEMBER('sysadmin') AS Value").SingleAsync());
    }

    [Theory]
    [InlineData("CREATE TABLE Nova (Id int)")]
    [InlineData("ALTER TABLE EmailOutbox ADD Extra int")]
    [InlineData("DROP TABLE EmailOutbox")]
    [InlineData("TRUNCATE TABLE EmailOutbox")]
    [InlineData("ALTER ROLE db_owner ADD MEMBER pfm_app")]
    [InlineData("CREATE LOGIN outro WITH PASSWORD = 'Outra-Senha-123!'")]
    public async Task PfmApp_NaoMudaOEsquemaNemAsPermissoes(string sql)
    {
        await using var connection = new SqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task PfmMigrator_AplicouTodasAsMigrations_SemSerAdministradorDoServidor()
    {
        await using var context = SqlServerFixture.CreateContext(database.MigratorConnectionString, currentUserId: null);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.Equal("pfm_migrator", await context.Database.SqlQuery<string>($"SELECT SUSER_SNAME() AS Value").SingleAsync());
        Assert.Equal(1, await context.Database.SqlQuery<int>($"SELECT IS_ROLEMEMBER('db_owner') AS Value").SingleAsync());
        Assert.Equal(0, await context.Database.SqlQuery<int>($"SELECT IS_SRVROLEMEMBER('sysadmin') AS Value").SingleAsync());
    }

    [Fact]
    public void Migrations_CobremTodoOModelo()
    {
        using var context = database.CreateContext(null);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
