using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace PFM.API.Auth;

/// <summary>
/// Só documentação (o documento OpenAPI é exposto apenas em Development): declara o header X-CSRF-TOKEN
/// como esquema de segurança nas operações que alteram estado (POST/PUT/PATCH/DELETE).
/// Assim o botão "Authorize" do Swagger UI/Scalar aceita o token de GET /api/v1/auth/csrf e o envia
/// nessas chamadas. O cookie de sessão e o cookie CSRF o navegador envia sozinho (mesma origem).
/// </summary>
internal sealed class CsrfOpenApiTransformer : IOpenApiDocumentTransformer
{
    public const string SchemeName = "csrf";

    private static readonly HashSet<HttpMethod> UnsafeMethods =
        [HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch, HttpMethod.Delete];

    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[SchemeName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = AuthenticationSetup.CsrfHeaderName,
            Description = "Token de GET /api/v1/auth/csrf. Pegue um novo (e cole de novo) depois do login e depois do logout.",
        };

        var requirement = new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(SchemeName, document)] = [],
        };

        foreach (var path in document.Paths.Values)
        {
            if (path.Operations is null)
            {
                continue;
            }

            foreach (var (method, operation) in path.Operations)
            {
                if (UnsafeMethods.Contains(method))
                {
                    operation.Security ??= [];
                    operation.Security.Add(requirement);
                }
            }
        }

        return Task.CompletedTask;
    }
}
