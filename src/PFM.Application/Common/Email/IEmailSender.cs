namespace PFM.Application.Common.Email;

/// <summary>Envio de e-mail (SMTP na Infrastructure). O conteúdo nunca deve ser registrado em log.</summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// E-mail em texto e HTML. <paramref name="Purpose"/> é um rótulo curto, seguro para log (ex.: "login-code").
/// <paramref name="MessageId"/> identifica o e-mail entre tentativas de envio (vira o Message-ID).
/// </summary>
public sealed record EmailMessage(string To, string Subject, string TextBody, string HtmlBody, string Purpose, string? MessageId = null);
