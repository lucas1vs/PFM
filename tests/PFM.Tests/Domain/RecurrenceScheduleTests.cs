using PFM.Domain.Recurrences;

namespace PFM.Tests.Domain;

/// <summary>Recorrências: cálculo das datas (calendário), sem banco.</summary>
public sealed class RecurrenceScheduleTests
{
    private static List<DateOnly> Dates(string anchor, RecurrenceFrequency frequency, string from, string to) =>
        RecurrenceSchedule.Dates(DateOnly.Parse(anchor), frequency, DateOnly.Parse(from), DateOnly.Parse(to)).ToList();

    private static List<DateOnly> Parse(params string[] dates) => dates.Select(DateOnly.Parse).ToList();

    [Fact]
    public void Diaria_UmaPorDia()
    {
        Assert.Equal(Parse("2026-01-30", "2026-01-31", "2026-02-01"), Dates("2026-01-30", RecurrenceFrequency.Daily, "2026-01-01", "2026-02-01"));
    }

    [Fact]
    public void Semanal_MesmoDiaDaSemanaDaDataInicial()
    {
        var dates = Dates("2026-12-03", RecurrenceFrequency.Weekly, "2026-12-01", "2026-12-31"); // quinta-feira

        Assert.Equal(Parse("2026-12-03", "2026-12-10", "2026-12-17", "2026-12-24", "2026-12-31"), dates);
        Assert.All(dates, d => Assert.Equal(DayOfWeek.Thursday, d.DayOfWeek));
    }

    [Fact]
    public void Mensal_Dia31_CortaNosMesesMenores_EVoltaAo31()
    {
        Assert.Equal(
            Parse("2025-01-31", "2025-02-28", "2025-03-31", "2025-04-30", "2025-05-31"),
            Dates("2025-01-31", RecurrenceFrequency.Monthly, "2025-01-01", "2025-05-31"));
    }

    [Fact]
    public void Mensal_Dia31_EmAnoBissexto_Fevereiro29()
    {
        Assert.Equal(
            Parse("2024-01-31", "2024-02-29", "2024-03-31"),
            Dates("2024-01-31", RecurrenceFrequency.Monthly, "2024-01-01", "2024-03-31"));
    }

    [Fact]
    public void Mensal_Dia30_FevereiroNaoMudaODiaDeReferencia()
    {
        Assert.Equal(
            Parse("2026-01-30", "2026-02-28", "2026-03-30"),
            Dates("2026-01-30", RecurrenceFrequency.Monthly, "2026-01-01", "2026-03-31"));
    }

    [Fact]
    public void Anual_Iniciada29DeFevereiro_28NosAnosComuns_29NoBissexto()
    {
        Assert.Equal(
            Parse("2024-02-29", "2025-02-28", "2026-02-28", "2027-02-28", "2028-02-29"),
            Dates("2024-02-29", RecurrenceFrequency.Yearly, "2024-01-01", "2028-12-31"));
    }

    [Fact]
    public void Anual_MesmoDiaEMes()
    {
        Assert.Equal(Parse("2026-03-15", "2027-03-15"), Dates("2026-03-15", RecurrenceFrequency.Yearly, "2026-01-01", "2027-12-31"));
    }

    [Fact]
    public void Intervalo_PulaAsDatasAnteriores_SemPerderAReferencia()
    {
        // Âncora antiga: a primeira data devolvida já é a do intervalo, com o dia 31 preservado.
        Assert.Equal(Parse("2026-03-31", "2026-04-30"), Dates("2025-01-31", RecurrenceFrequency.Monthly, "2026-03-01", "2026-04-30"));
        Assert.Equal(Parse("2026-12-17"), Dates("2024-01-04", RecurrenceFrequency.Weekly, "2026-12-15", "2026-12-21"));
    }

    [Fact]
    public void AntesDaDataInicial_NadaEhGerado()
    {
        Assert.Empty(Dates("2026-12-20", RecurrenceFrequency.Daily, "2026-12-01", "2026-12-19"));
        Assert.Empty(Dates("2026-12-01", RecurrenceFrequency.Daily, "2026-12-10", "2026-12-09"));
    }

    [Theory]
    [InlineData("2025-01-31", RecurrenceFrequency.Monthly, "2025-02-28", true)]
    [InlineData("2025-01-31", RecurrenceFrequency.Monthly, "2025-02-27", false)]
    [InlineData("2024-02-29", RecurrenceFrequency.Yearly, "2025-02-28", true)]
    [InlineData("2026-12-03", RecurrenceFrequency.Weekly, "2026-12-09", false)]
    public void IsScheduled_ConfereSeADataEhDaRegra(string anchor, RecurrenceFrequency frequency, string date, bool expected)
    {
        Assert.Equal(expected, RecurrenceSchedule.IsScheduled(DateOnly.Parse(anchor), frequency, DateOnly.Parse(date)));
    }
}
