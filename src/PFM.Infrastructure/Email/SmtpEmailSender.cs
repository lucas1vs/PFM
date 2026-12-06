using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using PFM.Application.Common.Email;

namespace PFM.Infrastructure.Email;

/// <summary>
/// Configuração da seção "Email". Em desenvolvimento aponta para o Mailpit (127.0.0.1:1025, sem senha).
/// Usuário e senha de um SMTP real vão em User Secrets ou variáveis de ambiente, nunca no appsettings.
/// </summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>Remetente, ex.: "PFM &lt;no-reply@pfm.local&gt;".</summary>
    public string From { get; set; } = string.Empty;

    public SmtpSettings Smtp { get; set; } = new();

    public sealed class SmtpSettings
    {
        public string Host { get; set; } = string.Empty;

        public int Port { get; set; } = 587;

        /// <summary>None, Auto, StartTls, StartTlsWhenAvailable ou SslOnConnect.</summary>
        public SecureSocketOptions Security { get; set; } = SecureSocketOptions.StartTls;

        public string? Username { get; set; }

        public string? Password { get; set; }
    }
}

/// <summary>
/// Envio por SMTP com MailKit. Nunca registra destinatário nem conteúdo no log, só o propósito do e-mail.
/// </summary>
internal sealed class SmtpEmailSender(IOptions<EmailOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.From) || string.IsNullOrWhiteSpace(settings.Smtp.Host))
        {
            throw new InvalidOperationException(
                $"Envio de e-mail não configurado: defina '{EmailOptions.SectionName}:From' e '{EmailOptions.SectionName}:Smtp:Host'.");
        }

        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(settings.From));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody }.ToMessageBody();

        using var client = new SmtpClient();
        await client.ConnectAsync(settings.Smtp.Host, settings.Smtp.Port, settings.Smtp.Security, cancellationToken);
        if (!string.IsNullOrEmpty(settings.Smtp.Username))
        {
            await client.AuthenticateAsync(settings.Smtp.Username, settings.Smtp.Password ?? string.Empty, cancellationToken);
        }

        await client.SendAsync(new SendRequest(mime), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);

        logger.LogInformation("E-mail '{Purpose}' enviado.", message.Purpose);
    }
}
