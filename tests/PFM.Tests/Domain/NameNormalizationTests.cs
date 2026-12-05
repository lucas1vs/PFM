using System.Text;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;

namespace PFM.Tests.Domain;

/// <summary>
/// Nomes são normalizados para Unicode NFC: a mesma palavra escrita com acento composto
/// ou decomposto vira exatamente o mesmo texto.
/// </summary>
public sealed class NameNormalizationTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    // "ç" composto (U+00E7) e decomposto ("c" + cedilha combinante U+0327).
    private const string Composed = "Poupança";
    private const string Decomposed = "Poupança";

    [Fact]
    public void PremissaDoTeste_FormasSaoDiferentesAntesDeNormalizar()
    {
        Assert.NotEqual(Composed, Decomposed);
        Assert.Equal(Composed, Decomposed.Normalize(NormalizationForm.FormC));
    }

    [Fact]
    public void FinancialSource_Create_NormalizaParaNfc()
    {
        var source = FinancialSource.Create(UserId, Decomposed, FinancialSourceType.BankAccount, Now);

        Assert.Equal(Composed, source.Name);
        Assert.True(source.Name.IsNormalized(NormalizationForm.FormC));
    }

    [Fact]
    public void FinancialSource_Rename_NormalizaParaNfc()
    {
        var source = FinancialSource.Create(UserId, "Conta", FinancialSourceType.BankAccount, Now);

        source.Rename("  " + Decomposed + " ");

        Assert.Equal(Composed, source.Name);
    }

    [Fact]
    public void Category_CreateCreateGlobalESubcategoria_NormalizamParaNfc()
    {
        var root = Category.Create(UserId, Decomposed, CategoryKind.Income, Now);
        var global = Category.CreateGlobal(Decomposed, CategoryKind.Income, Now);
        var sub = root.CreateSubcategory(UserId, Decomposed, Now);

        Assert.Equal(Composed, root.Name);
        Assert.Equal(Composed, global.Name);
        Assert.Equal(Composed, sub.Name);
    }

    [Fact]
    public void Category_Rename_NormalizaParaNfc()
    {
        var category = Category.Create(UserId, "Reserva", CategoryKind.Income, Now);

        category.Rename(Decomposed);

        Assert.Equal(Composed, category.Name);
    }

    [Fact]
    public void LimiteDe100Caracteres_EhContadoDepoisDeNormalizar()
    {
        // 100 "ç" decompostos = 200 caracteres antes, 100 depois de normalizar.
        var decomposed = string.Concat(Enumerable.Repeat("ç", FinancialSource.NameMaxLength));
        Assert.Equal(200, decomposed.Length);

        var source = FinancialSource.Create(UserId, decomposed, FinancialSourceType.Other, Now);
        var category = Category.Create(UserId, decomposed, CategoryKind.Expense, Now);

        Assert.Equal(FinancialSource.NameMaxLength, source.Name.Length);
        Assert.Equal(Category.NameMaxLength, category.Name.Length);
    }

    [Fact]
    public void LimiteDe100Caracteres_AcimaDoLimiteDepoisDeNormalizar_LancaDomainException()
    {
        var decomposed = string.Concat(Enumerable.Repeat("ç", FinancialSource.NameMaxLength + 1));

        Assert.Throws<DomainException>(() =>
            FinancialSource.Create(UserId, decomposed, FinancialSourceType.Other, Now));
        Assert.Throws<DomainException>(() =>
            Category.Create(UserId, decomposed, CategoryKind.Expense, Now));
    }
}
