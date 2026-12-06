using System.Text;
using PFM.Domain.Categories;

namespace PFM.Infrastructure.Persistence.Seed;

/// <summary>
/// Categorias globais iniciais (UserId nulo): visíveis para todos os usuários e somente leitura para eles.
/// <para>
/// Versionadas por migration (<c>HasData</c>) com Ids e data fixos, para serem idênticas em qualquer ambiente.
/// NÃO altere Ids, nomes ou tipos existentes aqui: isso gera uma migration de UPDATE/DELETE sobre dados
/// que podem já ter subcategorias e lançamentos. Para ampliar a lista, acrescente itens novos.
/// </para>
/// </summary>
internal static class GlobalCategorySeed
{
    /// <summary>Data de criação fixa (UTC) de todas as categorias desta carga inicial.</summary>
    public static readonly DateTimeOffset CreatedAt = new(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);

    public static readonly IReadOnlyList<SeedCategory> Categories =
    [
        // Despesas
        new(new Guid("bb6d3222-97ba-400a-928c-acbe621c3882"), "Alimentação", CategoryKind.Expense),
        new(new Guid("d0db2c42-7d48-4856-8134-1cdddd098fee"), "Moradia", CategoryKind.Expense),
        new(new Guid("ef2b3eb7-0f77-40e5-832d-c222632d200b"), "Transporte", CategoryKind.Expense),
        new(new Guid("7f0650e0-706e-46b2-8629-5d18866f7ad1"), "Saúde", CategoryKind.Expense),
        new(new Guid("94ebae1f-687d-40c0-bf01-275786923448"), "Lazer", CategoryKind.Expense),
        new(new Guid("f0b08fb1-b3ba-4065-b532-befb0c2ccfb4"), "Educação", CategoryKind.Expense),

        // Receitas
        new(new Guid("73438c82-767f-4c0f-aabe-70de8ef95fd8"), "Salário", CategoryKind.Income),
        new(new Guid("c0edcc2a-0998-4762-a243-4fb14b6eb08e"), "Renda extra", CategoryKind.Income),
    ];

    /// <summary>Linhas para o <c>HasData</c> (tipo anônimo, porque a entidade só se cria pelo domínio).</summary>
    public static IEnumerable<object> AsSeedData() => Categories.Select(category => new
    {
        category.Id,
        UserId = (Guid?)null,
        // Mesma normalização do domínio (Guard.Name): NFC e sem espaços nas pontas.
        Name = category.Name.Normalize(NormalizationForm.FormC).Trim(),
        category.Kind,
        ParentId = (Guid?)null,
        ArchivedAt = (DateTimeOffset?)null,
        CreatedAt,
    });

    public sealed record SeedCategory(Guid Id, string Name, CategoryKind Kind);
}
