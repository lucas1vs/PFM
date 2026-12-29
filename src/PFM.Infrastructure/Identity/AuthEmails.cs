using System.Net;
using PFM.Application.Common.Email;

namespace PFM.Infrastructure.Identity;

/// <summary>
/// Textos dos e-mails de autenticação. O usuário é chamado pelo nome (nunca pelo e-mail),
/// e o nome é escapado no HTML porque é digitado pelo próprio usuário.
/// </summary>
internal static class AuthEmails
{
    public const string ConfirmationPurpose = "email-confirmation";
    public const string LoginCodePurpose = "login-code";
    public const string RegistrationAttemptPurpose = "registration-attempt";
    public const string PasswordResetPurpose = "password-reset";
    public const string PasswordChangedPurpose = "password-changed";

    /// <summary>Validade do token de recuperação de senha, contada a partir do envio.</summary>
    public static readonly TimeSpan PasswordResetTokenLifespan = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Até quando ainda faz sentido enviar o e-mail, contado do pedido. O código de login vale só enquanto o login está
    /// pendente (5 minutos); os outros continuam úteis mesmo atrasados.
    /// </summary>
    public static TimeSpan? ValidityOf(string purpose) => purpose switch
    {
        LoginCodePurpose => TimeSpan.FromMinutes(5),
        PasswordResetPurpose => PasswordResetTokenLifespan,
        _ => null,
    };

    public static EmailMessage Confirmation(string to, string name, string code) => Build(
        to,
        ConfirmationPurpose,
        "Confirme seu e-mail no PFM",
        name,
        $"Seu código para confirmar o e-mail é {code}.",
        code,
        "Se você não criou uma conta no PFM, ignore este e-mail.");

    public static EmailMessage LoginCode(string to, string name, string code) => Build(
        to,
        LoginCodePurpose,
        "Seu código de acesso ao PFM",
        name,
        $"Seu código para entrar no PFM é {code}.",
        code,
        "Se não foi você que tentou entrar, troque sua senha assim que possível.");

    /// <summary>
    /// Enviado quando alguém tenta cadastrar um e-mail que já tem conta confirmada: o dono fica sabendo,
    /// e a resposta da API continua igual à de um cadastro novo.
    /// </summary>
    public static EmailMessage RegistrationAttempt(string to, string name) => Build(
        to,
        RegistrationAttemptPurpose,
        "Tentativa de cadastro no PFM",
        name,
        "Alguém tentou criar uma conta no PFM com este e-mail, que já está cadastrado. Para entrar, use a sua senha normalmente.",
        code: null,
        "Se não foi você, nenhuma ação é necessária: a sua conta não foi alterada.");

    /// <summary>
    /// E-mails com uma credencial que só vale para o estado de segurança em que a conta estava no pedido
    /// (<see cref="AccountSecurityVersion"/>): se ela mudou, a mensagem é descartada.
    /// </summary>
    public static bool IsBoundToSecurityVersion(string purpose) => purpose is PasswordResetPurpose or LoginCodePurpose;

    /// <summary>O token vai só no texto, para copiar e colar: é longo demais para o destaque dos códigos de 6 dígitos.</summary>
    public static EmailMessage PasswordReset(string to, string name, string token)
    {
        const string footer = "Se não foi você, ignore este e-mail: a sua senha continua a mesma. Não repasse este token a ninguém.";
        var validity = $"O token vale por {PasswordResetTokenLifespan.TotalMinutes:0} minutos e só pode ser usado uma vez.";
        var line = "Recebemos um pedido para trocar a sua senha do PFM. Use este token para criar uma nova:";

        return new EmailMessage(
            to,
            "Recuperação de senha do PFM",
            $"Olá, {name}!\n\n{line}\n\n{token}\n\n{validity}\n\n{footer}",
            $"<p>Olá, {WebUtility.HtmlEncode(name)}!</p><p>{WebUtility.HtmlEncode(line)}</p>" +
            $"<p style=\"font-family:monospace;word-break:break-all\">{WebUtility.HtmlEncode(token)}</p>" +
            $"<p>{WebUtility.HtmlEncode(validity)}</p><p style=\"color:#666\">{WebUtility.HtmlEncode(footer)}</p>",
            PasswordResetPurpose);
    }

    public static EmailMessage PasswordChanged(string to, string name) => Build(
        to,
        PasswordChangedPurpose,
        "Sua senha do PFM foi alterada",
        name,
        "A senha da sua conta no PFM foi alterada. As sessões em outros dispositivos foram encerradas.",
        code: null,
        "Se não foi você, recupere a senha imediatamente e confira a segurança do seu e-mail.");

    private static EmailMessage Build(string to, string purpose, string subject, string name, string line, string? code, string footer)
    {
        var text = $"Olá, {name}!\n\n{line}\n\nO código vale por poucos minutos.\n\n{footer}";
        if (code is null)
        {
            text = $"Olá, {name}!\n\n{line}\n\n{footer}";
        }

        var safeName = WebUtility.HtmlEncode(name);
        var codeHtml = code is null
            ? string.Empty
            : $"<p style=\"font-size:28px;font-weight:bold;letter-spacing:6px\">{code}</p><p>O código vale por poucos minutos.</p>";
        var html = $"<p>Olá, {safeName}!</p><p>{WebUtility.HtmlEncode(line)}</p>{codeHtml}<p style=\"color:#666\">{WebUtility.HtmlEncode(footer)}</p>";

        return new EmailMessage(to, subject, text, html, purpose);
    }
}
