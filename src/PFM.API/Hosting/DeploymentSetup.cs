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

    /// <summary>Único login aceito fora de Development (ver scripts/sql/create-app-logins.sql).</summary>
    public const string ApplicationLogin = "pfm_app";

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
    /// Fora de Development, a API só sobe com o login <see cref="ApplicationLogin"/>. O nome não prova que ele tem só as
    /// permissões mínimas: quem garante isso é o script que cria o login. As mensagens não repetem nada da connection string.
    /// </summary>
    public static void EnsureDatabaseLoginIsRestricted(string? connectionString, IHostEnvironment environment)
    {
        if (environment.IsDevelopment())
        {
            return;
        }

        SqlConnectionStringBuilder settings;
        try
        {
            settings = new SqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            // Sem a exceção original: uma senha com ';' fora de aspas é lida como outra opção, e o erro mostraria um pedaço dela.
            throw new InvalidOperationException(
                $"A connection string '{DependencyInjection.ConnectionStringName}' é inválida. Senha com ';' ou aspas precisa vir entre aspas.");
        }

        // Com autenticação do Windows ou do Entra ID, o User Id não é o login SQL que vai abrir a conexão.
        var usesSqlLogin = !settings.IntegratedSecurity
            && settings.Authentication is (SqlAuthenticationMethod.NotSpecified or SqlAuthenticationMethod.SqlPassword);
        if (!usesSqlLogin || !string.Equals(settings.UserID, ApplicationLogin, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Em '{environment.EnvironmentName}', a API só aceita o login SQL '{ApplicationLogin}', que só lê e grava dados. " +
                $"Ajuste a connection string '{DependencyInjection.ConnectionStringName}'.");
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
