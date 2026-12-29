using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PFM.Infrastructure.Email.Outbox;

namespace PFM.Tests.Api;

/// <summary>
/// Sobe a API em memória, em ambiente Development, com uma connection string fictícia.
/// Nenhum teste que use esta factory abre conexão com banco: o SQL Server só seria
/// contatado ao executar uma consulta, o que não acontece aqui.
/// </summary>
public sealed class PfmApiFactory : WebApplicationFactory<Program>
{
    public const string FakeConnectionString =
        "Server=localhost,1;Database=PFM_Tests_Fake;User Id=pfm_app;Password=fake;TrustServerCertificate=True";

    /// <summary>Chave fictícia do hash de e-mails nos logs (só para testes).</summary>
    public const string TestEmailHashKey = "chave-de-teste-do-hash-de-email-0123456789";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:DefaultConnection", FakeConnectionString);
        ApplyRequiredTestSettings(builder);
        builder.ConfigureTestServices(RemoveEmailWorker);
    }

    /// <summary>Sem o worker da Outbox: aqui não há banco, e nos testes de API a entrega é feita na hora certa pelo próprio teste.</summary>
    internal static void RemoveEmailWorker(IServiceCollection services) => services.Remove(services.Single(d =>
        d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(EmailOutboxWorker)));

    /// <summary>
    /// Configuração obrigatória (validada na inicialização) com valores de teste, para os testes não dependerem
    /// dos User Secrets da máquina e funcionarem também em ambiente Production.
    /// </summary>
    internal static void ApplyRequiredTestSettings(IWebHostBuilder builder)
    {
        builder.UseSetting("Logging:EmailHashKey", TestEmailHashKey);
        builder.UseSetting("Email:From", "PFM <no-reply@pfm.local>");
        builder.UseSetting("Email:Smtp:Host", "127.0.0.1");
        builder.UseSetting("Email:Smtp:Port", "1025");
        builder.UseSetting("Email:Smtp:Security", "StartTls");
        builder.UseSetting("Email:Smtp:Username", "");
        builder.UseSetting("Email:Smtp:Password", "");
    }
}

/// <summary>
/// Testes que sobem a API (Program) fora da coleção do SQL Server. O Program usa o logger estático do Serilog
/// (bootstrap + CloseAndFlush ao encerrar), que não suporta dois hosts subindo/encerrando ao mesmo tempo;
/// por isso esta coleção roda sozinha, sem paralelismo com as demais.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApiHostCollection
{
    public const string Name = "API em memória (sem paralelismo)";
}
