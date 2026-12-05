using PFM.Domain.Categories;

namespace PFM.Infrastructure.Persistence;

/// <summary>
/// Caminho administrativo para cadastrar categorias globais (sem dono, visíveis a todos).
/// É <c>internal</c> e não é registrado na injeção de dependência: não há como uma requisição da API
/// chegar aqui. Um futuro seed ou comando administrativo deve viver no próprio Infrastructure e usar
/// esta classe. É o único ponto que abre uma operação de sistema no <see cref="AppDbContext"/>.
/// </summary>
internal sealed class GlobalCategoryAdministration(AppDbContext context, TimeProvider timeProvider)
{
    public async Task<Category> CreateAsync(string name, CategoryKind kind, CancellationToken cancellationToken = default)
    {
        var category = Category.CreateGlobal(name, kind, timeProvider.GetUtcNow());

        using (context.BeginSystemOperation())
        {
            context.Categories.Add(category);
            await context.SaveChangesAsync(cancellationToken);
        }

        return category;
    }
}
