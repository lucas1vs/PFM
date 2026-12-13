namespace PFM.Application.Common;

/// <summary>
/// Data de "hoje" no horário de Brasília (IANA <c>America/Sao_Paulo</c>, UTC−3), usada nas regras de data dos
/// lançamentos: um lançamento feito às 22h do dia 12 é do dia 12, não do dia 13 (UTC). Fuso fixo por
/// decisão de 12/12 (tudo em BRL); fuso por usuário fica para depois.
/// </summary>
public static class BrasiliaTime
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    public static DateOnly Today(TimeProvider timeProvider) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), Zone).DateTime);
}
