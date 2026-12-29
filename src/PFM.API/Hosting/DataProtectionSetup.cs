using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;

namespace PFM.API.Hosting;

/// <summary>Chaves que protegem os cookies e os tokens de recuperação de senha: seção "DataProtection".</summary>
public sealed class DataProtectionSettings
{
    public const string SectionName = "DataProtection";

    /// <summary>Pasta das chaves, num volume que sobrevive a deploy e reinício.</summary>
    public string? KeysPath { get; set; }

    /// <summary>Certificado (.pfx, com chave privada RSA) que protege as chaves em repouso. Fica fora da pasta das chaves.</summary>
    public string? CertificatePath { get; set; }

    public string? CertificatePassword { get; set; }

    /// <summary>Certificados anteriores, só para ler as chaves protegidas por eles depois de uma troca.</summary>
    public List<PreviousCertificate> PreviousCertificates { get; set; } = [];

    public sealed class PreviousCertificate
    {
        public string? Path { get; set; }

        public string? Password { get; set; }
    }
}

/// <summary>
/// Data Protection. Fora de Development a pasta das chaves e o certificado são obrigatórios e conferidos na inicialização: sem
/// eles, as chaves ficariam em memória ou em texto puro, e cada reinício deslogaria todo mundo. Em Development, sem
/// configuração, vale o padrão do ASP.NET.
/// </summary>
public static class DataProtectionSetup
{
    /// <summary>Nome fixo: mudar invalida todos os cookies. Isola as chaves e não depende da pasta em que a API roda.</summary>
    public const string ApplicationName = "PFM";

    public static IServiceCollection AddPersistentDataProtection(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, TimeProvider timeProvider)
    {
        var builder = services.AddDataProtection().SetApplicationName(ApplicationName);
        var settings = configuration.GetSection(DataProtectionSettings.SectionName).Get<DataProtectionSettings>() ?? new DataProtectionSettings();

        var configured = !string.IsNullOrWhiteSpace(settings.KeysPath) || !string.IsNullOrWhiteSpace(settings.CertificatePath);
        if (!configured && environment.IsDevelopment())
        {
            return services;
        }

        var keysDirectory = ValidateKeysDirectory(settings.KeysPath);
        var certificate = LoadCurrentCertificate(settings, keysDirectory, timeProvider.GetUtcNow());
        var previous = settings.PreviousCertificates
            .Select((item, index) => LoadCertificate(item.Path, item.Password, $"PreviousCertificates:{index}:Path", keysDirectory))
            .ToArray();

        builder.PersistKeysToFileSystem(keysDirectory)
            .ProtectKeysWithCertificate(certificate)
            .UnprotectKeysWithAnyCertificate([certificate, .. previous]);
        return services;
    }

    /// <summary>
    /// A pasta precisa existir: criá-la aqui esconderia um volume que não foi montado, e as chaves sumiriam no próximo deploy.
    /// </summary>
    private static DirectoryInfo ValidateKeysDirectory(string? path)
    {
        const string key = $"{DataProtectionSettings.SectionName}:{nameof(DataProtectionSettings.KeysPath)}";
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException($"Defina '{key}' com a pasta persistente das chaves do Data Protection.");
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException($"'{key}' precisa ser um caminho absoluto.");
        }

        var directory = new DirectoryInfo(path);
        if (!directory.Exists)
        {
            throw new InvalidOperationException($"A pasta de '{key}' não existe. Crie-a ou confira se o volume foi montado.");
        }

        try
        {
            var probe = Path.Combine(directory.FullName, $".pfm-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, bufferSize: 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"A API não consegue gravar na pasta de '{key}'. Confira as permissões.", ex);
        }

        return directory;
    }

    private static X509Certificate2 LoadCurrentCertificate(DataProtectionSettings settings, DirectoryInfo keysDirectory, DateTimeOffset now)
    {
        var certificate = LoadCertificate(
            settings.CertificatePath, settings.CertificatePassword, nameof(DataProtectionSettings.CertificatePath), keysDirectory);
        if (now < certificate.NotBefore || now > certificate.NotAfter)
        {
            throw new InvalidOperationException(
                $"O certificado de '{DataProtectionSettings.SectionName}:{nameof(DataProtectionSettings.CertificatePath)}' está fora da validade " +
                $"({certificate.NotBefore:yyyy-MM-dd} a {certificate.NotAfter:yyyy-MM-dd}). Troque-o e mantenha o antigo em PreviousCertificates.");
        }

        return certificate;
    }

    private static X509Certificate2 LoadCertificate(string? path, string? password, string setting, DirectoryInfo keysDirectory)
    {
        var key = $"{DataProtectionSettings.SectionName}:{setting}";
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException($"Defina '{key}' com o certificado (.pfx) que protege as chaves do Data Protection.");
        }

        var fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(Path.TrimEndingDirectorySeparator(keysDirectory.FullName) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"O certificado de '{key}' não pode ficar na pasta das chaves: quem copiasse a pasta levaria as chaves e o que as protege.");
        }

        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12FromFile(fullPath, password);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Não foi possível abrir o certificado de '{key}'. Confira o caminho, a permissão e a senha.", ex);
        }

        using var privateKey = certificate.GetRSAPrivateKey();
        return privateKey is not null
            ? certificate
            : throw new InvalidOperationException($"O certificado de '{key}' precisa ter chave privada RSA.");
    }
}
