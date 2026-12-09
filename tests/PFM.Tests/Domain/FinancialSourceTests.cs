using PFM.Domain.Accounts;
using PFM.Domain.Common;

namespace PFM.Tests.Domain;

public sealed class FinancialSourceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static FinancialSource CreateValid(string name = "Nubank") =>
        FinancialSource.Create(UserId, name, FinancialSourceType.BankAccount, Now);

    [Fact]
    public void Create_ComDadosValidos_PreencheTodasAsPropriedades()
    {
        var source = FinancialSource.Create(UserId, "Carteira", FinancialSourceType.Cash, Now);

        Assert.NotEqual(Guid.Empty, source.Id);
        Assert.Equal(UserId, source.UserId);
        Assert.Equal("Carteira", source.Name);
        Assert.Equal(FinancialSourceType.Cash, source.Type);
        Assert.Equal(Now, source.CreatedAt);
        Assert.False(source.IsArchived);
        Assert.Null(source.ArchivedAt);
    }

    [Fact]
    public void Create_GeraIdsDiferentesParaCadaFonte()
    {
        Assert.NotEqual(CreateValid().Id, CreateValid().Id);
    }

    [Fact]
    public void Create_ConverteCreatedAtParaUtc()
    {
        var brasilia = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.FromHours(-3));

        var source = FinancialSource.Create(UserId, "VR", FinancialSourceType.MealVoucher, brasilia);

        Assert.Equal(TimeSpan.Zero, source.CreatedAt.Offset);
        Assert.Equal(brasilia.UtcDateTime, source.CreatedAt.UtcDateTime);
    }

    [Fact]
    public void Create_RemoveEspacosDasPontasDoNome()
    {
        Assert.Equal("Conta Itaú", CreateValid("   Conta Itaú  ").Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void Create_SemNome_LancaDomainException(string? name)
    {
        Assert.Throws<DomainException>(() =>
            FinancialSource.Create(UserId, name!, FinancialSourceType.BankAccount, Now));
    }

    [Fact]
    public void Create_NomeNoLimiteDe100Caracteres_EhAceito()
    {
        var name = new string('a', FinancialSource.NameMaxLength);

        Assert.Equal(name, CreateValid(name).Name);
    }

    [Fact]
    public void Create_NomeAcimaDe100Caracteres_LancaDomainException()
    {
        var name = new string('a', FinancialSource.NameMaxLength + 1);

        Assert.Throws<DomainException>(() => CreateValid(name));
    }

    [Fact]
    public void Create_SemUsuario_LancaDomainException()
    {
        Assert.Throws<DomainException>(() =>
            FinancialSource.Create(Guid.Empty, "Nubank", FinancialSourceType.BankAccount, Now));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(-1)]
    [InlineData(999)]
    public void Create_TipoInexistente_LancaDomainException(int type)
    {
        Assert.Throws<DomainException>(() =>
            FinancialSource.Create(UserId, "Nubank", (FinancialSourceType)type, Now));
    }

    [Theory]
    [InlineData(FinancialSourceType.BankAccount)]
    [InlineData(FinancialSourceType.Cash)]
    [InlineData(FinancialSourceType.MealVoucher)]
    [InlineData(FinancialSourceType.FoodVoucher)]
    [InlineData(FinancialSourceType.TransportVoucher)]
    [InlineData(FinancialSourceType.Other)]
    public void Create_TodosOsTiposDoPlano_SaoAceitos(FinancialSourceType type)
    {
        Assert.Equal(type, FinancialSource.Create(UserId, "Fonte", type, Now).Type);
    }

    [Fact]
    public void Rename_ComNomeValido_TrocaONome()
    {
        var source = CreateValid();

        source.Rename("  Nubank PJ ");

        Assert.Equal("Nubank PJ", source.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Rename_SemNome_LancaDomainExceptionEMantemNomeAnterior(string? name)
    {
        var source = CreateValid();

        Assert.Throws<DomainException>(() => source.Rename(name!));
        Assert.Equal("Nubank", source.Name);
    }

    [Fact]
    public void Rename_NomeAcimaDoLimite_LancaDomainExceptionEMantemNomeAnterior()
    {
        var source = CreateValid();

        Assert.Throws<DomainException>(() => source.Rename(new string('x', FinancialSource.NameMaxLength + 1)));
        Assert.Equal("Nubank", source.Name);
    }

    [Fact]
    public void Archive_FonteAtiva_ArquivaComDataEmUtc()
    {
        var source = CreateValid();
        var archivedAt = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(-3));

        source.Archive(archivedAt);

        Assert.True(source.IsArchived);
        Assert.Equal(archivedAt.UtcDateTime, source.ArchivedAt!.Value.UtcDateTime);
        Assert.Equal(TimeSpan.Zero, source.ArchivedAt.Value.Offset);
    }

    [Fact]
    public void Archive_DuasVezes_LancaDomainExceptionEMantemDataOriginal()
    {
        var source = CreateValid();
        source.Archive(Now);

        Assert.Throws<DomainException>(() => source.Archive(Now.AddDays(1)));
        Assert.Equal(Now, source.ArchivedAt);
    }

    [Fact]
    public void Unarchive_FonteArquivada_Reativa()
    {
        var source = CreateValid();
        source.Archive(Now);

        source.Unarchive();

        Assert.False(source.IsArchived);
        Assert.Null(source.ArchivedAt);
    }

    [Fact]
    public void Unarchive_FonteAtiva_LancaDomainException()
    {
        Assert.Throws<DomainException>(() => CreateValid().Unarchive());
    }

    [Fact]
    public void ArquivarEReativar_PodeSerRepetido()
    {
        var source = CreateValid();

        source.Archive(Now);
        source.Unarchive();
        source.Archive(Now.AddDays(1));

        Assert.True(source.IsArchived);
        Assert.Equal(Now.AddDays(1), source.ArchivedAt);
    }

    [Fact]
    public void Propriedades_NaoTemSettersPublicos()
    {
        var publicSetters = typeof(FinancialSource)
            .GetProperties()
            .Where(p => p.SetMethod?.IsPublic == true)
            .Select(p => p.Name);

        Assert.Empty(publicSetters);
    }

    [Fact]
    public void IsUsableForNewEntries_FonteAtiva_EhUtilizavel()
    {
        Assert.True(CreateValid().IsUsableForNewEntries());
    }

    [Fact]
    public void IsUsableForNewEntries_FonteArquivada_NaoEhUtilizavel_EPreservaOsDados()
    {
        var source = CreateValid();

        source.Archive(Now);

        Assert.False(source.IsUsableForNewEntries());
        Assert.Equal("Nubank", source.Name);
        Assert.Equal(FinancialSourceType.BankAccount, source.Type);
    }

    [Fact]
    public void IsUsableForNewEntries_FonteReativada_VoltaASerUtilizavel()
    {
        var source = CreateValid();
        source.Archive(Now);

        source.Unarchive();

        Assert.True(source.IsUsableForNewEntries());
    }
}
