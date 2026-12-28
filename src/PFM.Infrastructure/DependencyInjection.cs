using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using PFM.Application.Auth;
using PFM.Application.Common;
using PFM.Application.Common.Email;
using PFM.Application.Common.Persistence;
using PFM.Infrastructure.Email;
using PFM.Infrastructure.Email.Outbox;
using PFM.Infrastructure.Identity;
using PFM.Infrastructure.Persistence;

namespace PFM.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "DefaultConnection";

    private const string PasswordResetTokenProvider = "PasswordReset";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Fail fast: a connection string vem de User Secrets (dev) ou variáveis de ambiente, nunca do appsettings.
        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"A connection string 'ConnectionStrings:{ConnectionStringName}' não foi configurada. " +
                "Defina-a via User Secrets (dotnet user-secrets set \"ConnectionStrings:DefaultConnection\" \"...\") " +
                "ou pela variável de ambiente ConnectionStrings__DefaultConnection.");
        }

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

        // Não trocar por AddDbContextPool: o AppDbContext recebe o ICurrentUser no construtor, e um
        // contexto reaproveitado do pool carregaria o usuário de outra requisição para o filtro global.
        services.AddDbContext<AppDbContext>(options =>
            options.UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName))
                // O EF registraria a exceção inteira a cada gravação recusada, e a mensagem do SQL Server para chave
                // duplicada traz o valor (e-mail, nome da fonte). Quem trata a exceção já registra o necessário.
                .ConfigureWarnings(warnings => warnings.Ignore(CoreEventId.SaveChangesFailed)));

        // A Application acessa os dados pela interface; é a MESMA instância (scoped) do AppDbContext da requisição.
        services.AddScoped<IAppDbContext>(provider => provider.GetRequiredService<AppDbContext>());
        services.TryAddSingleton(TimeProvider.System);

        services.AddIdentityCore<AppUser>(ConfigureIdentity)
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            // Contagem de tentativas atômica e troca do SecurityStamp resistente a concorrência (ver AppUserManager).
            .AddUserManager<AppUserManager>()
            .AddSignInManager()
            // Códigos de 6 dígitos por e-mail (TOTP do Identity), usados na confirmação e no login.
            .AddTokenProvider<EmailTokenProvider<AppUser>>(TokenOptions.DefaultEmailProvider)
            // Recuperação de senha: token longo, protegido pelo Data Protection e ligado ao SecurityStamp (uso único).
            .AddTokenProvider<DataProtectorTokenProvider<AppUser>>(PasswordResetTokenProvider)
            // Senhas que já vazaram são recusadas no cadastro, na troca e na recuperação.
            .AddPasswordValidator<BreachedPasswordValidator>();
        services.Configure<DataProtectionTokenProviderOptions>(options =>
            options.TokenLifespan = AuthEmails.PasswordResetTokenLifespan);
        AddBreachedPasswordClient(services, configuration);

        services.AddScoped<IAuthService, IdentityAuthService>();

        // Hash dos e-mails nos logs com chave secreta (HMAC). Sem a chave, a aplicação não sobe.
        services.AddOptions<EmailHashOptions>()
            .Bind(configuration.GetSection(EmailHashOptions.SectionName))
            .Validate(options => options.EmailHashKey is { Length: >= EmailHashOptions.MinimumKeyLength },
                $"Defina '{EmailHashOptions.SectionName}:EmailHashKey' com pelo menos {EmailHashOptions.MinimumKeyLength} caracteres " +
                "(User Secrets em desenvolvimento; variável de ambiente Logging__EmailHashKey em produção).")
            .ValidateOnStart();
        services.AddSingleton<EmailHasher>();

        // Limite por usuário no reenvio de códigos (em memória).
        services.AddMemoryCache();
        services.AddOptions<CodeResendOptions>()
            .Bind(configuration.GetSection(CodeResendOptions.SectionName))
            .Validate(options => options.MinIntervalSeconds >= 0 && options.MaxPerHour >= 1,
                $"Configuração '{CodeResendOptions.SectionName}' inválida: MinIntervalSeconds >= 0 e MaxPerHour >= 1.")
            .ValidateOnStart();
        services.AddSingleton<CodeResendLimiter>();

        services.AddOptions<EmailOptions>().Bind(configuration.GetSection(EmailOptions.SectionName)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<EmailOptions>, EmailOptionsValidator>();
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        AddEmailOutbox(services, configuration);

        return services;
    }

    /// <summary>E-mails gravados no banco e enviados em segundo plano: a requisição não espera o SMTP.</summary>
    private static void AddEmailOutbox(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<EmailOutboxOptions>()
            .Bind(configuration.GetSection(EmailOutboxOptions.SectionName))
            .Validate(options => options.IsValid,
                $"Configuração '{EmailOutboxOptions.SectionName}' inválida: valores positivos, BatchSize até 100, " +
                "RetryMaxSeconds >= RetryBaseSeconds e LeaseSeconds >= 30.")
            .ValidateOnStart();
        services.AddSingleton<EmailOutboxSignal>();
        services.AddSingleton<EmailOutboxProcessor>();
        services.AddScoped<EmailOutbox>();
        services.AddScoped<EmailOutboxRenderer>();
        services.AddHostedService<EmailOutboxWorker>();
    }

    private static void AddBreachedPasswordClient(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<BreachedPasswordOptions>()
            .Bind(configuration.GetSection(BreachedPasswordOptions.SectionName))
            .Validate(options => options.TimeoutSeconds is >= 1 and <= 30,
                $"'{BreachedPasswordOptions.SectionName}:TimeoutSeconds' deve estar entre 1 e 30.")
            .ValidateOnStart();
        services.AddHttpClient(BreachedPasswordValidator.HttpClientName, (provider, client) =>
            {
                client.BaseAddress = new Uri("https://api.pwnedpasswords.com/");
                client.Timeout = TimeSpan.FromSeconds(provider.GetRequiredService<IOptions<BreachedPasswordOptions>>().Value.TimeoutSeconds);
                client.MaxResponseContentBufferSize = 1024 * 1024;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("PFM-API");
                client.DefaultRequestHeaders.Add("Add-Padding", "true");
            })
            // Os logs do HttpClient trazem a URL, que tem o começo do hash da senha.
            .RemoveAllLoggers();
    }

    /// <summary>Regras de conta combinadas para o projeto.</summary>
    private static void ConfigureIdentity(IdentityOptions options)
    {
        // Senha "estilo Google": mínimo 8, com maiúscula, minúscula, número e caractere especial.
        // O máximo (128) é validado no FluentValidation, antes de chegar ao Identity.
        options.Password.RequiredLength = AuthRules.PasswordMinLength;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireDigit = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Password.RequiredUniqueChars = 1;

        // Bloqueio: 5 tentativas erradas → 15 minutos, inclusive para contas novas.
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;

        // Login por e-mail único (comparação pelo e-mail normalizado, sem diferenciar maiúsculas).
        options.User.RequireUniqueEmail = true;

        // Só entra quem confirmou o e-mail (código de 6 dígitos enviado no cadastro).
        options.Tokens.EmailConfirmationTokenProvider = TokenOptions.DefaultEmailProvider;
        options.Tokens.PasswordResetTokenProvider = PasswordResetTokenProvider;
        options.SignIn.RequireConfirmedEmail = true;
        options.SignIn.RequireConfirmedAccount = false;
    }
}
