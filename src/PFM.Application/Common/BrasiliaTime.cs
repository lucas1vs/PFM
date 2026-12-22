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

    /// <summary>Primeiro instante depois do dia: o que foi registrado antes dele é do dia ou anterior.</summary>
    public static DateTimeOffset EndOf(DateOnly date)
    {
        var midnight = date.AddDays(1).ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(midnight, Zone.GetUtcOffset(midnight)).ToUniversalTime();
    }
}
