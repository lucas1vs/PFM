using System.Text.Json.Serialization;
using PFM.API.Auth;
using PFM.API.ErrorHandling;
using PFM.API.Hosting;
using PFM.API.ModelBinding;
using PFM.Application;
using PFM.Infrastructure;
using Scalar.AspNetCore;
using Serilog;

// Logger de bootstrap: captura falhas que ocorram antes do host estar configurado.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Não anuncia o servidor web nas respostas.
    builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

    builder.Services.AddSerilog((services, loggerConfiguration) => loggerConfiguration
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());

    builder.Services.AddControllers(options =>
    {
        // CSRF em todo método inseguro (POST/PUT/PATCH/DELETE), inclusive login e cadastro.
        options.Filters.Add<AntiforgeryValidationFilter>();

        // Enums na query e na rota só como texto, como no JSON (número dá 400).
        options.ModelBinderProviders.Insert(0, new TextEnumModelBinderProvider());

        // A validação (com mensagens em português) fica no FluentValidation, não no "required" implícito do MVC.
        options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    }).AddJsonOptions(options =>
        // Enums como texto no JSON ("BankAccount", "Expense"), nas respostas e nas requisições; número não é aceito.
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)))
        .ConfigureApiBehaviorOptions(options =>
            // 400 automático (JSON malformado, tipo errado, enum inexistente) em português, sem detalhes do parser.
            options.InvalidModelStateResponseFactory = InvalidModelStateResponse.Create);
    builder.Services.AddProblemDetails();
    // Ordem importa: os erros esperados (400/403/404/409/422) antes do 500 genérico.
    builder.Services.AddExceptionHandler<ExpectedExceptionHandler>();
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddOpenApi(options => options.AddDocumentTransformer<CsrfOpenApiTransformer>());

    builder.Services.AddApplication();
    builder.Services.AddInfrastructure(builder.Configuration);
    builder.Services.AddCookieAuthentication(builder.Configuration);
    builder.Services.AddDeploymentSettings(builder.Configuration, builder.Environment);

    var app = builder.Build();

    // Primeiro middleware: IP e esquema reais do cliente quando a API está atrás de um proxy configurado.
    app.UseForwardedHeadersFromKnownProxies();
    app.UseApiSecurityHeaders();

    app.UseExceptionHandler();
    app.UseStatusCodePages();

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseSerilogRequestLogging();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi().AllowAnonymous();
        app.MapScalarApiReference().AllowAnonymous();

        // Swagger UI em /swagger, lendo o mesmo documento OpenAPI nativo (sem o gerador do Swashbuckle).
        // É um middleware de arquivos estáticos antes do UseAuthorization, por isso fica acessível sem login.
        app.UseSwaggerUI(options =>
        {
            options.RoutePrefix = "swagger";
            options.SwaggerEndpoint("/openapi/v1.json", "PFM API v1");
        });
    }

    app.UseHttpsRedirection();

    app.UseRouting();
    app.UseRateLimiter();
    app.UseAuthentication();
    app.UseAuthorization();

    app.MapControllers();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "A aplicação foi encerrada inesperadamente durante a inicialização.");
    Environment.ExitCode = 1;
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program;
