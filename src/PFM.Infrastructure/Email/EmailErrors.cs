using MailKit.Net.Smtp;
using Microsoft.Data.SqlClient;

namespace PFM.Infrastructure.Email;

/// <summary>
/// O servidor recusou a mensagem de forma definitiva (ex.: caixa inexistente): tentar de novo não adianta.
/// A mensagem da exceção não traz a resposta do servidor, que costuma repetir o endereço.
/// </summary>
internal sealed class EmailRejectedException(string reason, Exception? innerException = null) : Exception(reason, innerException);

internal static class EmailErrors
{
    /// <summary>Descrição curta e segura para log: tipo do erro e código numérico, nunca o texto (pode ter o destinatário).</summary>
    public static string Describe(Exception exception) => exception switch
    {
        EmailRejectedException rejected => rejected.Message,
        SmtpCommandException smtp => $"{nameof(SmtpCommandException)} {(int)smtp.StatusCode} {smtp.ErrorCode}",
        SqlException sql => $"{nameof(SqlException)} {sql.Number}",
        { InnerException: SqlException sql } => $"{exception.GetType().Name} {sql.Number}",
        _ => exception.GetType().Name,
    };

    /// <summary>
    /// 5xx sobre o destinatário ou o conteúdo é definitivo. O resto (4xx, rede, tempo esgotado, senha do SMTP errada,
    /// remetente recusado) pode ser resolvido sem mexer na mensagem, então vale tentar de novo.
    /// </summary>
    public static bool IsPermanent(SmtpCommandException exception) =>
        (int)exception.StatusCode >= 500
        && exception.ErrorCode is (SmtpErrorCode.RecipientNotAccepted or SmtpErrorCode.MessageNotAccepted);
}
