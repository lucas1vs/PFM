namespace PFM.Infrastructure.Persistence.Configurations;

/// <summary>
/// Collations definidas explicitamente nas colunas, para não depender do padrão do servidor ou do banco.
/// </summary>
internal static class SqlCollations
{
    /// <summary>
    /// Sem diferenciar maiúsculas e minúsculas (CI), diferenciando acentos (AS).
    /// Usada nos nomes de fontes e categorias: "Nubank" e "NUBANK" são o mesmo nome;
    /// "Alimentacao" e "Alimentação" não são.
    /// </summary>
    public const string CaseInsensitive = "Latin1_General_100_CI_AS";
}
