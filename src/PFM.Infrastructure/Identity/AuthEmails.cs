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
