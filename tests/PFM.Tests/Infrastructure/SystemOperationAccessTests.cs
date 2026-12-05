using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PFM.Infrastructure;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// O desvio da checagem de dono (operação de sistema) só é acessível dentro do Infrastructure.
/// </summary>
public sealed class SystemOperationAccessTests
{
    [Fact]
    public void BeginSystemOperation_NaoEhPublico()
    {
        var method = typeof(AppDbContext).GetMethod(
            nameof(AppDbContext.BeginSystemOperation),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.NotNull(method);
        Assert.False(method.IsPublic);
        Assert.True(method.IsAssembly); // internal
    }

    [Fact]
    public void AdministracaoDeCategoriasGlobais_NaoEhPublica()
    {
        Assert.False(typeof(GlobalCategoryAdministration).IsPublic);
    }

    [Fact]
    public void AdministracaoDeCategoriasGlobais_NaoEhRegistradaNaInjecaoDeDependencia()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Server=localhost,1;Database=Fake;User Id=x;Password=x",
            })
            .Build();

        var services = new ServiceCollection().AddInfrastructure(configuration);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(GlobalCategoryAdministration));
    }

    [Fact]
    public void NenhumMembroPublicoDoContextoAbreOperacaoDeSistema()
    {
        var publicDisposables = typeof(AppDbContext)
            .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType == typeof(IDisposable))
            .Select(m => m.Name);

        Assert.Empty(publicDisposables);
    }
}
