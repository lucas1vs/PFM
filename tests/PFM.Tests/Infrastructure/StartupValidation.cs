using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PFM.Infrastructure;
using PFM.Tests.Api;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// Roda as validações de inicialização (ValidateOnStart) da Infrastructure, como o host faz ao subir.
/// Não sobe a API: uma falha de inicialização dentro do WebApplicationFactory passa pelo catch do Program
/// (que fecha o logger estático do Serilog) e afetaria os outros testes que rodam em paralelo.
/// </summary>
internal static class StartupValidation
{
    /// <summary>Configuração válida (a mesma dos testes de API), com <paramref name="overrides"/> por cima.</summary>
    public static void Run(string environment, IDictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = PfmApiFactory.FakeConnectionString,
            ["Logging:EmailHashKey"] = PfmApiFactory.TestEmailHashKey,
            ["Email:From"] = "PFM <no-reply@pfm.local>",
            ["Email:Smtp:Host"] = "127.0.0.1",
            ["Email:Smtp:Port"] = "1025",
            ["Email:Smtp:Security"] = "StartTls",
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new Environment(environment));
        services.AddInfrastructure(configuration);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync().GetAwaiter().GetResult();
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "PFM";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
