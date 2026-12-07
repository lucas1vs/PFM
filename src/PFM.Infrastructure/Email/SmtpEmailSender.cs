using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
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

        /// <summary>Tempo máximo de cada operação de rede (conectar, autenticar, enviar). Padrão: 15 s.</summary>
        public int TimeoutSeconds { get; set; } = 15;
    }
}

/// <summary>
/// Validação da seção "Email" na inicialização (ValidateOnStart): a aplicação não sobe com o e-mail mal configurado.
/// Fora do Development, exige conexão protegida (Security diferente de None): senha do SMTP e códigos não podem
/// trafegar em texto puro.
/// </summary>
internal sealed class EmailOptionsValidator(IHostEnvironment environment) : IValidateOptions<EmailOptions>
{
    public ValidateOptionsResult Validate(string? name, EmailOptions options)
    {
        var errors = new List<string>();
        var section = EmailOptions.SectionName;

        if (string.IsNullOrWhiteSpace(options.From))
        {
            errors.Add($"Defina '{section}:From' (remetente).");
        }

        if (string.IsNullOrWhiteSpace(options.Smtp.Host))
        {
            errors.Add($"Defina '{section}:Smtp:Host'.");
        }

        if (options.Smtp.Port is < 1 or > 65535)
        {
            errors.Add($"'{section}:Smtp:Port' deve estar entre 1 e 65535.");
        }

        if (options.Smtp.TimeoutSeconds < 1)
        {
            errors.Add($"'{section}:Smtp:TimeoutSeconds' deve ser maior que zero.");
        }

        if (!string.IsNullOrWhiteSpace(options.Smtp.Username) && string.IsNullOrEmpty(options.Smtp.Password))
        {
            errors.Add($"'{section}:Smtp:Username' foi definido sem '{section}:Smtp:Password'.");
        }

        if (options.Smtp.Security == SecureSocketOptions.None && !environment.IsDevelopment())
        {
            errors.Add($"'{section}:Smtp:Security' = None só é permitido em Development (use StartTls ou SslOnConnect).");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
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

        using var client = new SmtpClient { Timeout = (int)TimeSpan.FromSeconds(settings.Smtp.TimeoutSeconds).TotalMilliseconds };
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
