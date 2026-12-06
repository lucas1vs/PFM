using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace PFM.API.Hosting;

/// <summary>
/// Preparação para publicar a API: proxy reverso (Forwarded Headers), Data Protection e hosts permitidos.
/// Em Development, sem configuração, nada muda.
/// </summary>
public static class DeploymentSetup
{
    public const string KnownProxiesSection = "ForwardedHeaders:KnownProxies";
    public const string DataProtectionApplicationName = "PFM";

    public static IServiceCollection AddDeploymentSettings(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        EnsureAllowedHostsIsRestricted(configuration["AllowedHosts"], environment);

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

        // O nome fixo isola as chaves da aplicação e não depende da pasta em que ela roda.
        // Em produção as chaves também precisam ficar em volume persistente e protegidas (ver README).
        services.AddDataProtection().SetApplicationName(DataProtectionApplicationName);

        return services;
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
