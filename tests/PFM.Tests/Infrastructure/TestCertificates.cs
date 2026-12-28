using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PFM.Tests.Infrastructure;

/// <summary>Pasta temporária com as chaves e certificados autoassinados de teste; apagada no Dispose.</summary>
internal sealed class DataProtectionFolder : IDisposable
{
    public const string Password = "senha-do-pfx-de-teste";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("pfm-dp-");

    public DataProtectionFolder() => Directory.CreateDirectory(KeysPath);

    public string KeysPath => Path.Combine(_root.FullName, "keys");

    /// <summary>Grava um .pfx RSA e devolve o caminho.</summary>
    public string CreateCertificate(DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null, string? folder = null)
    {
        using var key = RSA.Create(2048);
        return Save(new CertificateRequest("CN=PFM teste", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), notBefore, notAfter, folder);
    }

    public string CreateEcdsaCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Save(new CertificateRequest("CN=PFM teste", key, HashAlgorithmName.SHA256), null, null, null);
    }

    public Dictionary<string, string?> Settings(string certificatePath) => new()
    {
        ["DataProtection:KeysPath"] = KeysPath,
        ["DataProtection:CertificatePath"] = certificatePath,
        ["DataProtection:CertificatePassword"] = Password,
    };

    public void Dispose()
    {
        // O WebApplicationFactory pode chamar o Dispose mais de uma vez.
        if (Directory.Exists(_root.FullName))
        {
            _root.Delete(recursive: true);
        }
    }

    private string Save(CertificateRequest request, DateTimeOffset? notBefore, DateTimeOffset? notAfter, string? folder)
    {
        using var certificate = request.CreateSelfSigned(notBefore ?? DateTimeOffset.UtcNow.AddDays(-1), notAfter ?? DateTimeOffset.UtcNow.AddDays(30));
        var path = Path.Combine(folder ?? _root.FullName, $"{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, Password));
        return path;
    }
}
