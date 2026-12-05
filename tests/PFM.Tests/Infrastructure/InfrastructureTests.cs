using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PFM.Infrastructure;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

public sealed class InfrastructureTests
{
    private const string FakeConnectionString =
        "Server=localhost,1;Database=PFM_Tests_Fake;User Id=fake;Password=fake;TrustServerCertificate=True";

    [Fact]
    public void ModeloDoAppDbContext_ContemAppUserComChaveGuid()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(FakeConnectionString)
            .Options;
        using var context = new AppDbContext(options, new FakeCurrentUser());

        var userEntity = context.Model.FindEntityType(typeof(AppUser));

        Assert.NotNull(userEntity);
        var key = userEntity.FindPrimaryKey();
        Assert.NotNull(key);
        var keyProperty = Assert.Single(key.Properties);
        Assert.Equal(typeof(Guid), keyProperty.ClrType);
    }

    [Fact]
    public void AddInfrastructure_SemConnectionString_LancaInvalidOperationException()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => services.AddInfrastructure(configuration));

        Assert.Contains("DefaultConnection", exception.Message);
    }
}
