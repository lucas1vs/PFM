using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.Budgets;
using PFM.Application.CreditCards;
using PFM.Application.Dashboard;
using PFM.Application.FinancialSources;
using PFM.Application.InstallmentPlans;
using PFM.Application.Recurrences;
using PFM.Application.Reports;
using PFM.Application.SavingsBoxes;
using PFM.Application.Transactions;
using PFM.Infrastructure.Persistence;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Planning;

/// <summary>
/// Base dos testes de parcelamentos, orçamento e caixinhas: API real, SQL Server real (Testcontainers), relógio controlado
/// (começa em 15/06/2026) e um interceptador que força duas gravações simultâneas.
/// </summary>
public abstract class PlanningApiTest(SqlServerFixture database) : IAsyncLifetime
{
    protected const string Plans = "/api/v1/installment-plans";
    protected const string Budgets = "/api/v1/budgets";
    protected const string Transactions = "/api/v1/transactions";

    protected static readonly Guid Alimentacao = GlobalId("Alimentação");
    protected static readonly Guid Moradia = GlobalId("Moradia");
    protected static readonly Guid Lazer = GlobalId("Lazer");
    protected static readonly Guid Salario = GlobalId("Salário");

    private readonly SaveInterceptor _saves = new();
    private readonly QueryPause _queries = new();
    private readonly CommandLog _commands = new();
    private AuthApiFactory _factory = null!;

    private protected TestClock Clock { get; } = new();

    private protected ApiSession Alice { get; private set; } = null!;

    protected Guid Bank { get; private set; }

    public async Task InitializeAsync()
    {
        TimeProvider clock = Clock;
        _factory = new AuthApiFactory(database.ConnectionString, configureServices: services =>
        {
            services.AddScoped(p => ActivatorUtilities.CreateInstance<TransactionService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<InstallmentPlanService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<BudgetService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<SavingsBoxService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<RecurrenceService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CreditCardService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CardPurchaseService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<CardInvoiceService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<NetWorthService>(p, clock));
            services.AddScoped(p => ActivatorUtilities.CreateInstance<DashboardService>(p, clock));
            services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(_saves, _queries, _commands));
        });
        Alice = await LoggedInSessionAsync();
        Bank = await CreateSourceAsync(Alice, "Banco");
    }

    public Task DisposeAsync()
    {
        Alice.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    protected static Guid GlobalId(string name) => GlobalCategorySeed.Categories.Single(c => c.Name == name).Id;

    protected static DateOnly D(int year, int month, int day) => new(year, month, day);

    private protected async Task<ApiSession> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        return session;
    }

    private protected ApiSession CreateAnonymousSession() => _factory.CreateSession();

    private protected static async Task<Guid> CreateSourceAsync(ApiSession session, string name, string type = "BankAccount") =>
        await IdAsync(await session.Client.PostAsJsonAsync("/api/v1/financial-sources", new { name, type }));

    private protected static async Task<Guid> CreateCategoryAsync(ApiSession session, string name, Guid? parentId = null) =>
        await IdAsync(await session.Client.PostAsJsonAsync("/api/v1/categories",
            parentId is null ? new { name, kind = "Expense" } : (object)new { name, parentId }));

    protected async Task<Guid> EntryAsync(
        string type, decimal amount, DateOnly date, Guid? category = null, Guid? source = null, bool pending = false) =>
        await IdAsync(await PostAsync(Transactions, new
        {
            type, amount, date, sourceId = source ?? Bank, categoryId = category ?? (type == "Income" ? Salario : Alimentacao), pending,
        }));

    protected Task<Guid> IncomeAsync(decimal amount, DateOnly date, Guid? source = null) => EntryAsync("Income", amount, date, null, source);

    protected Task<Guid> ExpenseAsync(decimal amount, DateOnly date, Guid? category = null, Guid? source = null) =>
        EntryAsync("Expense", amount, date, category, source);

    protected Task<HttpResponseMessage> ReverseRawAsync(Guid transactionId, DateOnly? date = null) =>
        PostAsync($"{Transactions}/{transactionId}/reverse", new { date });

    protected async Task ReverseAsync(Guid transactionId, DateOnly? date = null) =>
        await AssertStatusAsync(await ReverseRawAsync(transactionId, date), HttpStatusCode.Created);

    protected async Task<decimal> BalanceAsync(Guid? source = null) =>
        (await GetAsync<FinancialSourceResponse>($"/api/v1/financial-sources/{source ?? Bank}")).Balance;

    protected async Task<decimal> ExpensesAsync(int year, int month) =>
        (await GetAsync<MonthlySummaryResponse>($"/api/v1/reports/monthly-summary?year={year}&month={month}")).Realized.Expenses;

    protected Task<HttpResponseMessage> PostAsync(string url, object? body = null) =>
        Alice.Client.PostAsJsonAsync(url, body ?? new { });

    protected async Task<T> GetAsync<T>(string url) => await ReadAsync<T>(await Alice.Client.GetAsync(url), HttpStatusCode.OK);

    /// <summary>As próximas <paramref name="count"/> gravações esperam umas pelas outras, já com as leituras feitas.</summary>
    protected void HoldNextSaves(int count) => _saves.HoldNext(count);

    /// <summary>
    /// A próxima requisição para depois da consulta de número <paramref name="count"/> que contém o texto, já com o resultado,
    /// até o teste liberar.
    /// </summary>
    protected (Task Paused, TaskCompletionSource Release) PauseAfterQuery(string text, int count) => _queries.PauseAfter(text, count);

    /// <summary>Os comandos SQL que a API executou durante a ação.</summary>
    protected async Task<IReadOnlyList<string>> CommandsOfAsync(Func<Task> action)
    {
        _commands.Clear();
        await action();
        return _commands.Texts;
    }

    /// <summary>As duas requisições leem o banco antes de qualquer uma gravar: uma passa e a outra dá 409.</summary>
    protected async Task AssertOneWinsAsync(Func<Task<HttpResponseMessage>> first, Func<Task<HttpResponseMessage>> second)
    {
        _saves.HoldNext(2);
        var responses = await Task.WhenAll(first(), second());
        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        foreach (var response in responses)
        {
            response.Dispose();
        }
    }

    protected static async Task AssertStatusAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode,
                $"{response.RequestMessage?.RequestUri}: {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    protected static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{response.RequestMessage?.RequestUri}: {response.StatusCode}: {text}");
        response.Dispose();
        return JsonSerializer.Deserialize<T>(text, JsonOptions)!;
    }

    protected static async Task AssertRuleAsync(HttpResponseMessage response, string detail) =>
        Assert.Equal(detail, (await ReadAsync<JsonElement>(response, HttpStatusCode.UnprocessableEntity)).GetProperty("detail").GetString());

    protected static async Task AssertFieldAsync(HttpResponseMessage response, string field)
    {
        var body = await ReadAsync<JsonElement>(response, HttpStatusCode.BadRequest);
        Assert.True(body.GetProperty("errors").TryGetProperty(field, out _), body.ToString());
    }

    private static async Task<Guid> IdAsync(HttpResponseMessage response) =>
        (await ReadAsync<JsonElement>(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private protected sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 6, 15, 15, 0, 0, TimeSpan.Zero);

        public void Set(int year, int month, int day) => _now = new DateTimeOffset(year, month, day, 15, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
