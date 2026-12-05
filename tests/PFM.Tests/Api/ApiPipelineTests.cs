using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Api;

public sealed class ApiPipelineTests(PfmApiFactory factory) : IClassFixture<PfmApiFactory>
{
    private const string ThrowingPath = "/__tests/throw";
    private const string SecretExceptionMessage = "detalhe-interno-que-nao-pode-vazar";

    [Fact]
    public async Task OpenApiDocument_EmDevelopment_Retorna200()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SwaggerUi_EmDevelopment_Retorna200EApontaParaOOpenApiNativo()
    {
        using var client = factory.CreateClient();

        using var page = await client.GetAsync("/swagger/index.html");
        using var config = await client.GetAsync("/swagger/index.js");
        var script = await config.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, config.StatusCode);
        Assert.Contains("/openapi/v1.json", script);
    }

    [Fact]
    public async Task ScalarEOpenApi_ForaDeDevelopment_NaoSaoExpostos()
    {
        using var client = factory
            .WithWebHostBuilder(builder => builder.UseEnvironment("Production"))
            .CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/swagger/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/scalar/v1")).StatusCode);
    }

    [Fact]
    public async Task ExcecaoNaoTratada_Retorna500ProblemDetailsSemDetalhesInternos()
    {
        using var client = factory
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddTransient<IStartupFilter, ThrowingEndpointStartupFilter>()))
            .CreateClient();

        using var response = await client.GetAsync(ThrowingPath);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using var json = JsonDocument.Parse(body);
        Assert.Equal(500, json.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
        Assert.False(json.RootElement.TryGetProperty("detail", out _));
        Assert.False(json.RootElement.TryGetProperty("exception", out _));
        Assert.DoesNotContain(SecretExceptionMessage, body);
        Assert.DoesNotContain(nameof(InvalidOperationException), body);
        Assert.DoesNotContain("   at ", body);
    }

    [Fact]
    public void ContainerDeDependencias_ResolveDbContextEServicosDoIdentity()
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        Assert.NotNull(services.GetRequiredService<AppDbContext>());
        Assert.NotNull(services.GetRequiredService<UserManager<AppUser>>());
        Assert.NotNull(services.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
    }

    /// <summary>
    /// Acrescenta, depois de todo o pipeline da aplicação, um middleware que lança
    /// uma exceção para <see cref="ThrowingPath"/>; assim ela passa pelo UseExceptionHandler real.
    /// </summary>
    private sealed class ThrowingEndpointStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Path.Equals(ThrowingPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(SecretExceptionMessage);
                }

                await nextMiddleware(context);
            });
        };
    }
}
