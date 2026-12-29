using Microsoft.AspNetCore.Identity;
using PFM.Application.Common.Email;
using PFM.Infrastructure.Identity;

namespace PFM.Infrastructure.Email.Outbox;

/// <summary>
/// Monta o e-mail na hora do envio. É aqui, e não na requisição, que o código ou token é gerado: ele só existe em memória e
/// no próprio e-mail, e a validade começa a contar quando ele sai. Numa nova tentativa, outro é gerado.
/// </summary>
internal sealed class EmailOutboxRenderer(AppUserManager userManager)
{
    /// <summary><c>null</c>: o usuário não existe mais, mudou de e-mail, a recuperação de senha perdeu a validade ou o tipo é desconhecido.</summary>
    public async Task<EmailMessage?> RenderAsync(EmailOutboxMessage message)
    {
        var user = await userManager.FindByIdAsync(message.UserId.ToString());
        if (user is null || !string.Equals(user.Email, message.Recipient, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var to = message.Recipient;
        var name = user.DisplayName;
        var email = message.Purpose switch
        {
            AuthEmails.ConfirmationPurpose =>
                AuthEmails.Confirmation(to, name, await userManager.GenerateEmailConfirmationTokenAsync(user)),
            AuthEmails.LoginCodePurpose =>
                AuthEmails.LoginCode(to, name, await userManager.GenerateTwoFactorTokenAsync(user, TokenOptions.DefaultEmailProvider)),
            AuthEmails.PasswordResetPurpose => await RenderPasswordResetAsync(user, message),
            AuthEmails.PasswordChangedPurpose => AuthEmails.PasswordChanged(to, name),
            AuthEmails.RegistrationAttemptPurpose => AuthEmails.RegistrationAttempt(to, name),
            _ => null,
        };

        // Mesmo Message-ID em todas as tentativas: muitos provedores descartam a cópia se o e-mail for enviado duas vezes.
        return email is null ? null : email with { MessageId = message.Id.ToString("N") };
    }

    /// <summary>
    /// Só gera o token se a conta continua no estado de segurança em que estava no pedido. A conferência e o token usam o
    /// MESMO objeto em memória, e o Identity grava o SecurityStamp dele dentro do token: se a senha mudar logo depois da
    /// conferência, ou durante o envio, o token sai com o stamp antigo e é recusado. Por isso o usuário não é recarregado aqui.
    /// </summary>
    private async Task<EmailMessage?> RenderPasswordResetAsync(AppUser user, EmailOutboxMessage message) =>
        AccountSecurityVersion.Matches(user, message.SecurityVersion)
            ? AuthEmails.PasswordReset(message.Recipient, user.DisplayName, await userManager.GeneratePasswordResetTokenAsync(user))
            : null;
}
