using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PFM.API.Controllers;
using PFM.API.ErrorHandling;
using PFM.Application.Auth;
using PFM.Application.Common.Errors;
using PFM.Domain.Accounts;
using PFM.Domain.Categories;
using PFM.Domain.Common;
using PFM.Infrastructure.Persistence;

namespace PFM.Tests.Api;

/// <summary>Etapa 1: erros esperados viram 400/403/404/409/422; enums como texto no JSON.</summary>
[Collection(ApiHostCollection.Name)]
public sealed class ExpectedExceptionHandlerTests(PfmApiFactory factory) : IClassFixture<PfmApiFactory>
{
    private const string InternalDetail = "detalhe-interno-que-nao-pode-vazar";

    // ---------- Classificação ----------

    [Fact]
    public void Validacao_Da400ComOsErrosPorCampo()
    {
        var problem = Assert.IsType<ValidationProblemDetails>(ExpectedExceptionHandler.Classify(new ValidationException(
        [
            new ValidationFailure("Name", "Nome é obrigatório."),
            new ValidationFailure("Name", "Nome muito longo."),
            new ValidationFailure("Type", "Tipo inválido."),
        ])));

        Assert.Equal(400, problem.Status);
        Assert.Equal(["Nome é obrigatório.", "Nome muito longo."], problem.Errors["Name"]);
        Assert.Equal(["Tipo inválido."], problem.Errors["Type"]);
    }

    public static TheoryData<Exception, int, bool> ExpectedErrors => new()
    {
        // exceção, status, a mensagem da exceção vai para o "detail"?
        { new ForbiddenOperationException("Categorias globais não podem ser alteradas."), 403, true },
        { new NotFoundException(), 404, false },
        { new OwnershipViolationException(InternalDetail), 404, false },
        { new DbUpdateConcurrencyException(InternalDetail), 404, false },
        { new DuplicateNameException("Já existe uma categoria com esse nome."), 409, true },
        { new DomainException("A fonte financeira já está arquivada."), 422, true },
    };

    [Theory]
    [MemberData(nameof(ExpectedErrors))]
    public void ErroEsperado_ViraOStatusCerto(Exception exception, int status, bool showsMessage)
    {
        var problem = ExpectedExceptionHandler.Classify(exception);

        Assert.NotNull(problem);
        Assert.Equal(status, problem.Status);
        Assert.Equal(showsMessage ? exception.Message : null, problem.Detail);
    }

    [Fact]
    public void ErroInesperado_NaoEhClassificado_EVaiParaO500()
    {
        Assert.Null(ExpectedExceptionHandler.Classify(new InvalidOperationException(InternalDetail)));
        Assert.Null(ExpectedExceptionHandler.Classify(new DbUpdateException(InternalDetail)));
    }

    // ---------- Pela API (pipeline real: UseExceptionHandler + ProblemDetails) ----------

    [Fact]
    public async Task RegraDeDominio_Responde422ComAMensagem()
    {
        using var response = await LoginThrowingAsync(new DomainException("A fonte financeira já está arquivada."));
        using var json = await ProblemAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(422, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("A fonte financeira já está arquivada.", json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task RegistroDeOutroUsuario_Responde404SemDetalhes()
    {
        using var response = await LoginThrowingAsync(new OwnershipViolationException(InternalDetail));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain(InternalDetail, body);
        Assert.DoesNotContain(nameof(OwnershipViolationException), body);
    }

    [Fact]
    public async Task OperacaoProibida_Responde403()
    {
        using var response = await LoginThrowingAsync(new ForbiddenOperationException("Categorias globais não podem ser alteradas."));
        using var json = await ProblemAsync(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Categorias globais não podem ser alteradas.", json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task ValidacaoLancada_Responde400ComErrosPorCampo()
    {
        using var response = await LoginThrowingAsync(new ValidationException([new ValidationFailure("Name", "Nome é obrigatório.")]));
        using var json = await ProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Nome é obrigatório.", json.RootElement.GetProperty("errors").GetProperty("Name")[0].GetString());
    }

    // ---------- 400 automático do [ApiController], em português ----------

    public static TheoryData<string, string, string> InvalidBodies => new()
    {
        // corpo, campo esperado em "errors", mensagem
        { "{", InvalidModelStateResponse.BodyKey, InvalidModelStateResponse.InvalidBodyMessage },
        { "", InvalidModelStateResponse.BodyKey, InvalidModelStateResponse.InvalidBodyMessage },
        { """{ "email": "alguem@example.com", "password": 123 }""", "password", InvalidModelStateResponse.InvalidValueMessage },
    };

    [Theory]
    [MemberData(nameof(InvalidBodies))]
    public async Task CorpoInvalido_Responde400EmPortugues(string body, string field, string message)
    {
        using var client = await ClientWithCsrfAsync(factory);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/api/v1/auth/login", content);
        var text = await response.Content.ReadAsStringAsync();
        using var json = await ProblemAsync(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(InvalidModelStateResponse.Title, json.RootElement.GetProperty("title").GetString());
        Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("traceId").GetString()));
        Assert.DoesNotContain("The JSON value", text);
        Assert.DoesNotContain("is required", text);
        Assert.DoesNotContain("One or more validation errors", text);
        Assert.DoesNotContain("$.", text);
    }

    [Fact]
    public async Task ValidacaoDoFluentValidation_ContinuaComAsMensagensProprias()
    {
        // O 400 manual das actions (FluentValidation) não passa pela tradução genérica.
        using var client = await ClientWithCsrfAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/register", new { name = "", email = "nao-e-email", password = "x" });
        var text = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(text);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("Email", out _), text);
        Assert.DoesNotContain(InvalidModelStateResponse.InvalidValueMessage, text);
        Assert.DoesNotContain(InvalidModelStateResponse.InvalidBodyMessage, text);
    }

    // ---------- Enums como texto ----------

    [Fact]
    public void Json_EnumsSaoTexto_ENumeroNaoEhAceito()
    {
        var options = factory.Services.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;

        Assert.Equal("\"BankAccount\"", JsonSerializer.Serialize(FinancialSourceType.BankAccount, options));
        Assert.Equal("\"Expense\"", JsonSerializer.Serialize(CategoryKind.Expense, options));
        Assert.Equal(CategoryKind.Income, JsonSerializer.Deserialize<CategoryKind>("\"Income\"", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CategoryKind>("1", options));
    }

    private async Task<HttpResponseMessage> LoginThrowingAsync(Exception exception)
    {
        var client = await ClientWithCsrfAsync(factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IAuthService>(_ => new ThrowingAuthService(exception)))));

        return await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "alguem@example.com", password = "Senha@Forte1" });
    }

    private static async Task<HttpClient> ClientWithCsrfAsync(WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var csrf = await client.GetFromJsonAsync<CsrfTokenResponse>("/api/v1/auth/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf!.Token);
        return client;
    }

    private static async Task<JsonDocument> ProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("   at ", body);
        return JsonDocument.Parse(body);
    }

    /// <summary>Serviço de autenticação que lança a exceção dada, para exercitar o pipeline de erros.</summary>
    private sealed class ThrowingAuthService(Exception exception) : IAuthService
    {
        public Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<bool> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<bool> VerifyLoginAsync(VerifyLoginRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<bool> ResendLoginCodeAsync(CancellationToken cancellationToken = default) => throw exception;

        public Task ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<PasswordUpdateResult> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<PasswordUpdateResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default) => throw exception;

        public Task<LogoutResult> LogoutAsync() => throw exception;

        public Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) => throw exception;
    }
}
