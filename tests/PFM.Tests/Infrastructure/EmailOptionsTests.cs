using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PFM.Infrastructure.Email;

namespace PFM.Tests.Infrastructure;

/// <summary>
/// A seção "Email" do appsettings.Development.json (Mailpit) é sobrescrita por uma fonte de maior prioridade
/// (User Secrets / variáveis de ambiente), como na configuração de um SMTP real (ex.: Gmail, porta 587, STARTTLS).
/// </summary>
public sealed class EmailOptionsTests
{
    [Fact]
    public void FonteDeMaiorPrioridade_SobrescreveOMailpitComSmtpReal()
    {
        var configuration = new ConfigurationBuilder()
            // appsettings.Development.json
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:From"] = "PFM <no-reply@pfm.local>",
                ["Email:Smtp:Host"] = "127.0.0.1",
                ["Email:Smtp:Port"] = "1025",
                ["Email:Smtp:Security"] = "None",
            })
            // User Secrets (adicionados depois, então prevalecem)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:From"] = "PFM <remetente@example.com>",
                ["Email:Smtp:Host"] = "smtp.gmail.com",
                ["Email:Smtp:Port"] = "587",
                ["Email:Smtp:Security"] = "StartTls",
                ["Email:Smtp:Username"] = "remetente@example.com",
                ["Email:Smtp:Password"] = "senha-de-app-ficticia",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddOptions<EmailOptions>().Bind(configuration.GetSection(EmailOptions.SectionName));
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<EmailOptions>>().Value;

        Assert.Equal("PFM <remetente@example.com>", options.From);
        Assert.Equal("smtp.gmail.com", options.Smtp.Host);
        Assert.Equal(587, options.Smtp.Port);
        Assert.Equal(SecureSocketOptions.StartTls, options.Smtp.Security);
        Assert.Equal("remetente@example.com", options.Smtp.Username);
        Assert.Equal("senha-de-app-ficticia", options.Smtp.Password);
    }
}
