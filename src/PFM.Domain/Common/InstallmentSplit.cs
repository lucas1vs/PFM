namespace PFM.Domain.Common;

/// <summary>Divisão de um total em parcelas, igual para a compra no cartão e para o parcelamento manual.</summary>
internal static class InstallmentSplit
{
    /// <summary>Parcelas iguais; os centavos que sobram ficam na primeira. A soma é sempre o total.</summary>
    public static IReadOnlyList<decimal> Of(decimal total, int count)
    {
        var each = Math.Floor(total * 100m / count) / 100m;
        if (each <= 0m)
        {
            throw new DomainException("O valor é baixo demais para esse número de parcelas.");
        }

        return [total - (each * (count - 1)), .. Enumerable.Repeat(each, count - 1)];
    }
}
