using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using PFM.Infrastructure.Identity;

namespace PFM.Tests.Infrastructure;

public sealed class HttpContextCurrentUserTests
{
    private static HttpContextCurrentUser CreateSut(HttpContext? context) =>
        new(new HttpContextAccessor { HttpContext = context });

    private static HttpContext ContextWith(string? authenticationType, params Claim[] claims) =>
        new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType)) };

    [Fact]
    public void UsuarioAutenticadoComGuidValido_RetornaOId()
    {
        var userId = Guid.NewGuid();
        var sut = CreateSut(ContextWith("Test", new Claim(ClaimTypes.NameIdentifier, userId.ToString())));

        Assert.Equal(userId, sut.UserId);
    }

    [Fact]
    public void SemHttpContext_RetornaNull()
    {
        Assert.Null(CreateSut(null).UserId);
    }

    [Fact]
    public void UsuarioNaoAutenticado_RetornaNullMesmoComClaim()
    {
        // Sem authenticationType a identidade não é autenticada: claim forjada não pode valer.
        var sut = CreateSut(ContextWith(null, new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())));

        Assert.Null(sut.UserId);
    }

    [Fact]
    public void AutenticadoSemClaimNameIdentifier_RetornaNull()
    {
        var sut = CreateSut(ContextWith("Test", new Claim(ClaimTypes.Name, "lucas")));

        Assert.Null(sut.UserId);
    }

    [Theory]
    [InlineData("nao-eh-guid")]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("1 OR 1=1")]
    public void ClaimComValorInvalido_RetornaNull(string value)
    {
        var sut = CreateSut(ContextWith("Test", new Claim(ClaimTypes.NameIdentifier, value)));

        Assert.Null(sut.UserId);
    }
}
