namespace PFM.Domain.Recurrences;

/// <summary>
/// Cálculo das datas de uma recorrência. A n-ésima data é sempre calculada a partir da data inicial (âncora),
/// nunca da anterior: <c>AddMonths</c>/<c>AddYears</c> cortam para o último dia do mês quando o dia não existe
/// (31/01 → 28/02 ou 29/02; 29/02 → 28/02 em ano não bissexto), e como a conta parte sempre da âncora o dia
/// original volta nos meses e anos em que existe (31/03, 29/02 do bissexto). Nada de ajuste acumulado.
/// </summary>
public static class RecurrenceSchedule
{
    /// <summary>Datas da regra no intervalo [<paramref name="from"/>, <paramref name="to"/>], em ordem.</summary>
    public static IEnumerable<DateOnly> Dates(DateOnly anchor, RecurrenceFrequency frequency, DateOnly from, DateOnly to)
    {
        if (to < from || to < anchor)
        {
            yield break;
        }

        for (var n = FirstIndexNear(anchor, frequency, from); ; n++)
        {
            var date = Nth(anchor, frequency, n);
            if (date > to)
            {
                yield break;
            }

            if (date >= from)
            {
                yield return date;
            }
        }
    }

    /// <summary>Se a data é uma das datas da regra (a partir da âncora).</summary>
    public static bool IsScheduled(DateOnly anchor, RecurrenceFrequency frequency, DateOnly date) =>
        Dates(anchor, frequency, date, date).Any();

    public static DateOnly Nth(DateOnly anchor, RecurrenceFrequency frequency, int n) => frequency switch
    {
        RecurrenceFrequency.Daily => anchor.AddDays(n),
        RecurrenceFrequency.Weekly => anchor.AddDays(7 * n),
        RecurrenceFrequency.Monthly => anchor.AddMonths(n),
        RecurrenceFrequency.Yearly => anchor.AddYears(n),
        _ => throw new ArgumentOutOfRangeException(nameof(frequency)),
    };

    /// <summary>Um índice que com certeza não passa de <paramref name="from"/> (pula as datas anteriores sem percorrê-las).</summary>
    private static int FirstIndexNear(DateOnly anchor, RecurrenceFrequency frequency, DateOnly from)
    {
        if (from <= anchor)
        {
            return 0;
        }

        var estimate = frequency switch
        {
            RecurrenceFrequency.Daily => from.DayNumber - anchor.DayNumber,
            RecurrenceFrequency.Weekly => (from.DayNumber - anchor.DayNumber) / 7,
            RecurrenceFrequency.Monthly => ((from.Year - anchor.Year) * 12) + from.Month - anchor.Month,
            RecurrenceFrequency.Yearly => from.Year - anchor.Year,
            _ => throw new ArgumentOutOfRangeException(nameof(frequency)),
        };

        return Math.Max(0, estimate - 1);
    }
}
