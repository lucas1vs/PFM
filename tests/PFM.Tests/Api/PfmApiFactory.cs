using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PFM.Tests.Api;

/// <summary>
/// Sobe a API em memória, em ambiente Development, com uma connection string fictícia.
/// Nenhum teste que use esta factory abre conexão com banco: o SQL Server só seria
/// contatado ao executar uma consulta, o que não acontece aqui.
/// </summary>
public sealed class PfmApiFactory : WebApplicationFactory<Program>
{
    public const string FakeConnectionString =
        "Server=localhost,1;Database=PFM_Tests_Fake;User Id=fake;Password=fake;TrustServerCertificate=True";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", FakeConnectionString);
    }
}
