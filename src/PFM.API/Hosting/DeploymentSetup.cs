using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using PFM.Infrastructure;

namespace PFM.API.Hosting;

/// <summary>
/// Preparação para publicar a API: proxy reverso (Forwarded Headers), login do banco, hosts permitidos e Data Protection.
/// Em Development, sem configuração, nada muda.
/// </summary>
public static class DeploymentSetup
{
    public const string KnownProxiesSection = "ForwardedHeaders:KnownProxies";

    private static readonly HashSet<string> PrivilegedLogins = new(StringComparer.OrdinalIgnoreCase) { "sa", "pfm_migrator" };

    public static IServiceCollection AddDeploymentSettings(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        EnsureAllowedHostsIsRestricted(configuration["AllowedHosts"], environment);
        EnsureDatabaseLoginIsRestricted(configuration.GetConnectionString(DependencyInjection.ConnectionStringName), environment);

        var knownProxies = ParseKnownProxies(configuration.GetSection(KnownProxiesSection).Get<string[]>());
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;

            // Por padrão o ASP.NET confia no loopback; aqui só se confia nos proxies configurados.
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (var proxy in knownProxies)
            {
                options.KnownProxies.Add(proxy);
            }
        });

        return services.AddPersistentDataProtection(configuration, environment, TimeProvider.System);
    }

    /// <summary>
    /// Fora de Development, a API não sobe com um login que pode mais do que ler e gravar dados: o administrador do servidor
    /// (<c>sa</c>) e o login das migrations. O esperado é o <c>pfm_app</c> (ver scripts/sql/create-app-logins.sql).
    /// </summary>
    public static void EnsureDatabaseLoginIsRestricted(string? connectionString, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            return;
        }

        var login = new SqlConnectionStringBuilder(connectionString).UserID.Trim();
        if (PrivilegedLogins.Contains(login))
        {
            throw new InvalidOperationException(
                $"Em '{environment.EnvironmentName}', a API não pode usar o login '{login}'. Use o 'pfm_app', que só lê e grava dados.");
        }
    }

    /// <summary>
    /// Primeiro middleware do pipeline. Só entra se houver proxy configurado: com as listas de confiança vazias,
    /// o middleware do ASP.NET aceitaria o X-Forwarded-For de QUALQUER cliente.
    /// </summary>
    public static WebApplication UseForwardedHeadersFromKnownProxies(this WebApplication app)
    {
        if (app.Services.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value.KnownProxies.Count > 0)
        {
            app.UseForwardedHeaders();
        }

        return app;
    }

    public static IReadOnlyList<IPAddress> ParseKnownProxies(IEnumerable<string>? values)
    {
        var proxies = new List<IPAddress>();
        foreach (var value in values ?? [])
        {
            if (!IPAddress.TryParse(value?.Trim(), out var address))
            {
                throw new InvalidOperationException(
                    $"'{KnownProxiesSection}' contém um endereço IP inválido: '{value}'.");
            }

            proxies.Add(address);
        }

        return proxies;
    }

    /// <summary>Fora de Development, "AllowedHosts" precisa listar os domínios da API ("*" não é aceito).</summary>
    public static void EnsureAllowedHostsIsRestricted(string? allowedHosts, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            return;
        }

        var hosts = (allowedHosts ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (hosts.Length == 0 || hosts.Contains("*"))
        {
            throw new InvalidOperationException(
                $"Em '{environment.EnvironmentName}', defina 'AllowedHosts' com os domínios da API, separados por ';' " +
                "(ex.: variável de ambiente AllowedHosts=api.seudominio.com.br). '*' só é aceito em Development.");
        }
    }
}
