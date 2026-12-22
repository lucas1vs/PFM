using System.Globalization;

namespace PFM.Application.Reports;

/// <summary>Mês dos relatórios: <c>AAAA-MM</c> na API, dia 1º por dentro.</summary>
internal static class ReportMonths
{
    private const string Format = "yyyy-MM";

    public static bool TryParse(string? text, out DateOnly month) =>
        DateOnly.TryParseExact(text, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out month);

    public static DateOnly Parse(string text) => DateOnly.ParseExact(text, Format, CultureInfo.InvariantCulture);

    public static string Text(DateOnly month) => month.ToString(Format, CultureInfo.InvariantCulture);

    public static DateOnly Of(DateOnly date) => new(date.Year, date.Month, 1);

    public static DateOnly LastDay(DateOnly month) => new(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));

    /// <summary>Quantos meses há de <paramref name="from"/> a <paramref name="to"/>, contando os dois.</summary>
    public static int Count(DateOnly from, DateOnly to) => ((to.Year - from.Year) * 12) + to.Month - from.Month + 1;

    /// <summary>Todos os meses do intervalo, em ordem: os sem movimento também aparecem nos relatórios.</summary>
    public static List<DateOnly> Range(DateOnly from, DateOnly to) =>
        Enumerable.Range(0, Count(from, to)).Select(i => from.AddMonths(i)).ToList();
}
