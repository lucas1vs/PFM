namespace PFM.Domain.CreditCards;

/// <summary>
/// Datas de um ciclo de faturamento. O ciclo é identificado pelo mês em que a fatura fecha (sempre o dia 1º desse
/// mês): cada mês tem exatamente um fechamento, mesmo que os dias do cartão mudem. Dia que o mês não tem vira o
/// último dia dele (mesma regra das recorrências).
/// </summary>
public static class BillingCycle
{
    public static DateOnly MonthOf(DateOnly date) => new(date.Year, date.Month, 1);

    public static DateOnly ClosingDate(DateOnly cycleMonth, int closingDay) => DayIn(cycleMonth, closingDay);

    /// <summary>Vence no mês do fechamento se o dia de vencimento for maior que o de fechamento; senão, no mês seguinte.</summary>
    public static DateOnly DueDate(DateOnly cycleMonth, int closingDay, int dueDay) =>
        DayIn(dueDay > closingDay ? cycleMonth : cycleMonth.AddMonths(1), dueDay);

    private static DateOnly DayIn(DateOnly month, int day) =>
        new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));
}
