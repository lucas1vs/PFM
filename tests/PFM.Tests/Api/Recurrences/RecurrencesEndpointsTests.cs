using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PFM.Application.Common;
using PFM.Application.FinancialSources;
using PFM.Application.Recurrences;
using PFM.Application.Reports;
using PFM.Application.Transactions;
using PFM.Domain.Recurrences;
using PFM.Domain.Transactions;
using PFM.Infrastructure.Persistence;
using PFM.Infrastructure.Persistence.Seed;
using PFM.Tests.Api.Auth;
using PFM.Tests.Infrastructure;

namespace PFM.Tests.Api.Recurrences;

/// <summary>
/// Recorrências pela API real, com SQL Server real (Testcontainers): geração, janela, atrasadas, ocorrências,
/// isolamento, atomicidade e concorrência.
/// <para>
/// O relógio das recorrências é controlável (<see cref="MutableClock"/>, só no <see cref="RecurrenceService"/>):
/// começa em "agora" e o teste avança os dias para simular o tempo passando. O resto da API (login, cookie,
/// lançamentos) usa o relógio real. Um interceptador de comandos (<see cref="FailingCommandInterceptor"/>) simula
/// falha no meio da gravação; com lote de 1 comando, os lançamentos já foram inseridos quando a falha acontece.
/// </para>
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RecurrencesEndpointsTests(SqlServerFixture database) : IAsyncLifetime
{
    private const string Route = "/api/v1/recurrences";

    private static readonly DateOnly Today = BrasiliaTime.Today(TimeProvider.System);
    private static readonly Guid Alimentacao = GlobalId("Alimentação");
    private static readonly Guid Salario = GlobalId("Salário");

    private readonly MutableClock _clock = new(DateTimeOffset.UtcNow);
    private readonly FailingCommandInterceptor _interceptor = new();
    private AuthApiFactory _factory = null!;
    private ApiSession _alice = null!;
    private Guid _aliceId;
    private Guid _bank;

    public async Task InitializeAsync()
    {
        _factory = new AuthApiFactory(database.ConnectionString, configureServices: services =>
        {
            services.AddScoped(provider => ActivatorUtilities.CreateInstance<RecurrenceService>(provider, (TimeProvider)_clock));
            services.ConfigureDbContext<AppDbContext>(options => options
                .UseSqlServer(database.ConnectionString, sql => sql.MaxBatchSize(1))
                .AddInterceptors(_interceptor));
        });
        (_alice, _aliceId) = await LoggedInSessionAsync();
        _bank = await CreateSourceAsync(_alice, "Banco");
    }

    public Task DisposeAsync()
    {
        _alice.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // ---------- Criar e gerar ----------

    [Fact]
    public async Task CriarDespesaDiaria_GeraPrevistasAteHojeMais29_ComDataProgramadaIgualAData()
    {
        using var response = await _alice.Client.PostAsJsonAsync(Route, Daily(amount: 12.34m, description: "Café"));
        var created = await ReadAsync<RecurrenceResponse>(response, HttpStatusCode.Created);

        Assert.Equal($"{Route}/{created.Id}", response.Headers.Location?.AbsolutePath);
        Assert.Equal((RecurrenceStatus.Active, (DateOnly?)Today.AddDays(29)), (created.Status, created.GeneratedThrough));

        var occurrences = await OccurrencesAsync(_alice, created.Id);
        Assert.Equal(Enumerable.Range(0, 30).Select(Today.AddDays), occurrences.Select(o => o.ScheduledDate));
        Assert.All(occurrences, o =>
        {
            var t = o.Transaction!;
            Assert.Equal((TransactionType.Expense, TransactionStatus.Pending, 12.34m, o.ScheduledDate, "Café", _bank, (Guid?)Alimentacao),
                (t.Type, t.Status, t.Amount, t.Date, t.Description, t.SourceId, t.CategoryId));
            Assert.Null(o.SkippedAt);
        });
    }

    [Fact]
    public async Task CriarReceitaMensalNoPassado_RecuperaAsAtrasadasComoPrevistas()
    {
        var start = Today.AddMonths(-3);
        var created = await CreateAsync(_alice, new
        {
            type = "Income", amount = 5000m, description = "Salário", sourceId = _bank, categoryId = Salario,
            frequency = "Monthly", startDate = start,
        });

        var expected = RecurrenceSchedule.Dates(start, RecurrenceFrequency.Monthly, start, Today.AddDays(29)).ToList();
        var occurrences = await OccurrencesAsync(_alice, created.Id);

        Assert.True(expected.Count(d => d < Today) >= 3);
        Assert.Equal(expected, occurrences.Select(o => o.ScheduledDate));
        Assert.All(occurrences, o => Assert.Equal((TransactionStatus.Pending, o.ScheduledDate), (o.Transaction!.Status, o.Transaction.Date)));
    }

    [Fact]
    public async Task CriarComDataFinal_NaoGeraDepoisDela()
    {
        var created = await CreateAsync(_alice, Daily(endDate: Today.AddDays(4)));

        var occurrences = await OccurrencesAsync(_alice, created.Id);

        Assert.Equal(Enumerable.Range(0, 5).Select(Today.AddDays), occurrences.Select(o => o.ScheduledDate));
    }

    [Fact]
    public async Task Criar_ComRegrasInvalidas_Recusa()
    {
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Daily(start: Today.AddYears(-1).AddDays(-1))),
            HttpStatusCode.UnprocessableEntity, Recurrence.StartTooOldMessage);
        await AssertFieldAsync(await _alice.Client.PostAsJsonAsync(Route, new
        {
            type = "Transfer", amount = 10m, sourceId = _bank, categoryId = Alimentacao, frequency = "Daily", startDate = Today,
        }), "Type", Recurrence.OnlyIncomeOrExpenseMessage);
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync(Route, Daily(category: Salario)),
            HttpStatusCode.UnprocessableEntity, "Despesa exige uma categoria de despesa.");

        Assert.Empty(await ListAsync(_alice));
    }

    [Fact]
    public async Task GerarDeNovo_NaoDuplica()
    {
        var created = await CreateAsync(_alice, Daily());

        var first = await GenerateAsync(_alice);
        var second = await GenerateAsync(_alice);

        Assert.Equal((0, 0), (first.Generated, second.Generated));
        Assert.Equal(30, (await OccurrencesAsync(_alice, created.Id)).Count);
        Assert.Equal(30, await CountTransactionsAsync());
    }

    [Fact]
    public async Task Gerar_DiasDepois_RecuperaAsAtrasadasEEstendeAJanela()
    {
        var created = await CreateAsync(_alice, Daily());
        _clock.AdvanceDays(40);

        var result = await GenerateAsync(_alice);

        Assert.Equal(40, result.Generated);
        var occurrences = await OccurrencesAsync(_alice, created.Id);
        Assert.Equal(Enumerable.Range(0, 70).Select(Today.AddDays), occurrences.Select(o => o.ScheduledDate));
        Assert.Equal(Today.AddDays(69), (await GetAsync(_alice, created.Id)).GeneratedThrough);
    }

    // ---------- Concorrência ----------

    [Fact]
    public async Task DuasGeracoesSimultaneas_GeramCadaDataUmaVez_ESomamOTotalEsperado()
    {
        var created = await CreateAsync(_alice, Daily());
        await SimulateGeneratorNeverRanAsync(created.Id);

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => _alice.Client.PostAsync($"{Route}/generate", null)));

        var results = new List<GenerationResponse>();
        foreach (var response in responses)
        {
            results.Add(await ReadAsync<GenerationResponse>(response, HttpStatusCode.OK));
        }

        Assert.Equal(30, results.Sum(r => r.Generated));
        await AssertExactlyOncePerDateAsync(created.Id, 30);
    }

    [Fact]
    public async Task VariasGeracoesSimultaneas_SucessoOuConflitoControlado_NuncaDuplicam()
    {
        var created = await CreateAsync(_alice, Daily());
        await SimulateGeneratorNeverRanAsync(created.Id);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => _alice.Client.PostAsync($"{Route}/generate", null)));

        var generated = 0;
        foreach (var response in responses)
        {
            using (response)
            {
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict,
                    $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    generated += (await response.Content.ReadFromJsonAsync<GenerationResponse>(JsonOptions))!.Generated;
                }
            }
        }

        // Um 409 só sai quando a geração não gravou nada; quem respondeu 200 gravou exatamente o que diz.
        Assert.Equal(30, generated);
        await AssertExactlyOncePerDateAsync(created.Id, 30);
    }

    // ---------- Atomicidade ----------

    [Fact]
    public async Task FalhaNoMeioDaCriacao_NaoGravaNada()
    {
        _interceptor.Arm(failures: 1);

        using var response = await _alice.Client.PostAsJsonAsync(Route, Daily());

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.True(_interceptor.TransactionInsertsBeforeFailure > 0, "a falha deveria acontecer depois de inserir lançamentos");
        Assert.Empty(await ListAsync(_alice));
        Assert.Equal(0, await CountTransactionsAsync());
    }

    [Fact]
    public async Task FalhaUmaVezNaGeracao_RefazNumEscopoNovo_EGeraTudoUmaVez()
    {
        var created = await CreateAsync(_alice, Daily());
        await SimulateGeneratorNeverRanAsync(created.Id);
        _interceptor.Arm(failures: 1);

        var result = await GenerateAsync(_alice);

        Assert.Equal(30, result.Generated);
        await AssertExactlyOncePerDateAsync(created.Id, 30);
    }

    [Fact]
    public async Task FalhaDuasVezesNaGeracao_RespondeErro_SemGravarNemAvancarOCursor()
    {
        var created = await CreateAsync(_alice, Daily());
        await SimulateGeneratorNeverRanAsync(created.Id);
        _interceptor.Arm(failures: 2);

        using (var response = await _alice.Client.PostAsync($"{Route}/generate", null))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }

        Assert.True(_interceptor.TransactionInsertsBeforeFailure > 0);
        Assert.Empty(await OccurrencesAsync(_alice, created.Id));
        Assert.Equal(0, await CountTransactionsAsync());
        Assert.Null((await GetAsync(_alice, created.Id)).GeneratedThrough);

        // Sem a falha, a próxima geração faz tudo.
        Assert.Equal(30, (await GenerateAsync(_alice)).Generated);
        await AssertExactlyOncePerDateAsync(created.Id, 30);
    }

    // ---------- Saldo, confirmação e resumo mensal ----------

    [Fact]
    public async Task Previsto_NaoMudaSaldo_ConfirmarPelaOcorrenciaMuda_SemMudarAData()
    {
        var created = await CreateAsync(_alice, Daily(amount: 50m, start: Today.AddDays(-2)));
        var occurrences = await OccurrencesAsync(_alice, created.Id);
        Assert.Equal(0m, await BalanceAsync());

        var overdue = occurrences.Single(o => o.ScheduledDate == Today.AddDays(-2));
        var confirmed = await PostOccurrenceAsync<OccurrenceResponse>(created.Id, overdue.Id, "confirm", HttpStatusCode.OK);

        Assert.Equal((TransactionStatus.Confirmed, Today.AddDays(-2)), (confirmed.Transaction!.Status, confirmed.Transaction.Date));
        Assert.NotNull(confirmed.Transaction.ConfirmedAt);
        Assert.Equal(-50m, await BalanceAsync());

        var canceled = await PostOccurrenceAsync<OccurrenceResponse>(created.Id, occurrences[3].Id, "cancel", HttpStatusCode.OK);
        Assert.Equal(TransactionStatus.Canceled, canceled.Transaction!.Status);
        Assert.Equal(-50m, await BalanceAsync());
    }

    [Fact]
    public async Task ConfirmarOcorrenciaFutura_SegueARegraDosLancamentos()
    {
        var created = await CreateAsync(_alice, Daily());
        var future = (await OccurrencesAsync(_alice, created.Id)).Single(o => o.ScheduledDate == Today.AddDays(1));

        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/occurrences/{future.Id}/confirm", null),
            HttpStatusCode.UnprocessableEntity, "Lançamento com data futura não pode ser confirmado. Altere a data antes.");
    }

    [Fact]
    public async Task ResumoMensal_MostraAsPrevistasNoBlocoDePrevistos()
    {
        await CreateAsync(_alice, Daily(amount: 10m));

        using var response = await _alice.Client.GetAsync($"/api/v1/reports/monthly-summary?year={Today.Year}&month={Today.Month}");
        var summary = await ReadAsync<MonthlySummaryResponse>(response, HttpStatusCode.OK);

        var inMonth = Enumerable.Range(0, 30).Select(Today.AddDays).Count(d => d.Month == Today.Month);
        Assert.Equal((0m, 0m), (summary.Realized.Income, summary.Realized.Expenses));
        Assert.Equal((0m, 10m * inMonth), (summary.Pending.Income, summary.Pending.Expenses));
    }

    // ---------- Ocorrências ----------

    [Fact]
    public async Task AdiarOcorrencia_MudaADataDoLancamento_MantemADataProgramada_ENaoGeraOutra()
    {
        var created = await CreateAsync(_alice, Daily());
        var occurrence = (await OccurrencesAsync(_alice, created.Id)).Single(o => o.ScheduledDate == Today.AddDays(5));

        using var response = await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}/occurrences/{occurrence.Id}",
            new { date = Today.AddDays(8), amount = 99m });
        var updated = await ReadAsync<OccurrenceResponse>(response, HttpStatusCode.OK);

        Assert.Equal((Today.AddDays(5), Today.AddDays(8), 99m), (updated.ScheduledDate, updated.Transaction!.Date, updated.Transaction.Amount));
        Assert.Equal(0, (await GenerateAsync(_alice)).Generated);
        Assert.Equal(30, (await OccurrencesAsync(_alice, created.Id)).Count);
        Assert.Equal(10m, (await GetAsync(_alice, created.Id)).Amount); // a regra não muda
    }

    [Fact]
    public async Task IgnorarOcorrencia_CancelaOPrevisto_ENaoGeraDeNovo()
    {
        var created = await CreateAsync(_alice, Daily());
        var occurrence = (await OccurrencesAsync(_alice, created.Id))[2];

        var skipped = await PostOccurrenceAsync<OccurrenceResponse>(created.Id, occurrence.Id, "skip", HttpStatusCode.OK);

        Assert.NotNull(skipped.SkippedAt);
        Assert.Equal(TransactionStatus.Canceled, skipped.Transaction!.Status);
        Assert.Equal(0, (await GenerateAsync(_alice)).Generated);
        Assert.Equal(30, await CountTransactionsAsync());

        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/occurrences/{occurrence.Id}/skip", null),
            HttpStatusCode.UnprocessableEntity, "A ocorrência já foi ignorada.");
        await AssertDetailAsync(await _alice.Client.PostAsync($"{Route}/{created.Id}/occurrences/{occurrence.Id}/confirm", null),
            HttpStatusCode.UnprocessableEntity, "Ocorrência ignorada não pode ser alterada.");
    }

    [Fact]
    public async Task IgnorarDataFutura_AntesDeGerar_ADataNaoEhGerada()
    {
        var created = await CreateAsync(_alice, Daily());
        var date = Today.AddDays(35);

        using (var response = await _alice.Client.PostAsJsonAsync($"{Route}/{created.Id}/skips", new { date }))
        {
            var skipped = await ReadAsync<OccurrenceResponse>(response, HttpStatusCode.Created);
            Assert.Equal((date, (TransactionResponse?)null), (skipped.ScheduledDate, skipped.Transaction));
            Assert.NotNull(skipped.SkippedAt);
        }

        _clock.AdvanceDays(10);
        Assert.Equal(9, (await GenerateAsync(_alice)).Generated); // Today+30..Today+39, menos a ignorada

        var occurrences = await OccurrencesAsync(_alice, created.Id);
        Assert.Null(occurrences.Single(o => o.ScheduledDate == date).Transaction);
        Assert.Equal(39, await CountTransactionsAsync());
    }

    [Fact]
    public async Task IgnorarDataFutura_ForaDaRegraOuJaProcessada_Recusa()
    {
        var created = await CreateAsync(_alice, new
        {
            type = "Expense", amount = 10m, sourceId = _bank, categoryId = Alimentacao, frequency = "Weekly", startDate = Today,
        });

        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync($"{Route}/{created.Id}/skips", new { date = Today.AddDays(1) }),
            HttpStatusCode.UnprocessableEntity, "A data não é uma das datas desta recorrência.");
        await AssertDetailAsync(await _alice.Client.PostAsJsonAsync($"{Route}/{created.Id}/skips", new { date = Today.AddDays(7) }),
            HttpStatusCode.UnprocessableEntity, "Essa data já tem ocorrência; ignore a ocorrência dela.");
    }

    // ---------- Editar ----------

    [Fact]
    public async Task Editar_SemApplyToPending_NaoMexeNasPrevistasJaGeradas()
    {
        var created = await CreateAsync(_alice, Daily(amount: 10m));
        _clock.AdvanceDays(1);

        using var response = await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { amount = 25m });
        var updated = await ReadAsync<RecurrenceResponse>(response, HttpStatusCode.OK);

        Assert.Equal(25m, updated.Amount);
        var occurrences = await OccurrencesAsync(_alice, created.Id);
        Assert.All(occurrences.Where(o => o.ScheduledDate <= Today.AddDays(29)), o => Assert.Equal(10m, o.Transaction!.Amount));
        Assert.Equal(25m, occurrences.Single(o => o.ScheduledDate == Today.AddDays(30)).Transaction!.Amount); // gerada depois
    }

    [Fact]
    public async Task Editar_ComApplyToPending_SoMudaAsElegiveis()
    {
        var created = await CreateAsync(_alice, Daily(amount: 10m, start: Today.AddDays(-2), description: "Almoço"));
        var occurrences = await OccurrencesAsync(_alice, created.Id);
        var editedByHand = occurrences.Single(o => o.ScheduledDate == Today.AddDays(3)).Transaction!;
        var confirmed = occurrences.Single(o => o.ScheduledDate == Today);
        using (var r = await _alice.Client.PatchAsJsonAsync($"/api/v1/transactions/{editedByHand.Id}", new { description = "Almoço com cliente" }))
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }

        await PostOccurrenceAsync<OccurrenceResponse>(created.Id, confirmed.Id, "confirm", HttpStatusCode.OK);

        using var response = await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}",
            new { amount = 30m, description = "Almoço (novo)", applyToPending = true });
        await ReadAsync<RecurrenceResponse>(response, HttpStatusCode.OK);

        var after = (await OccurrencesAsync(_alice, created.Id)).ToDictionary(o => o.ScheduledDate, o => o.Transaction!);
        Assert.Equal((10m, "Almoço"), (after[Today.AddDays(-1)].Amount, after[Today.AddDays(-1)].Description)); // atrasada
        Assert.Equal((10m, TransactionStatus.Confirmed), (after[Today].Amount, after[Today].Status));          // confirmada
        Assert.Equal((10m, "Almoço com cliente"), (after[Today.AddDays(3)].Amount, after[Today.AddDays(3)].Description)); // editada
        Assert.Equal((30m, "Almoço (novo)", TransactionStatus.Pending),
            (after[Today.AddDays(1)].Amount, after[Today.AddDays(1)].Description, after[Today.AddDays(1)].Status));
        Assert.Equal(28, after.Values.Count(t => t.Amount == 30m)); // Today+1..Today+29 menos a editada
    }

    [Fact]
    public async Task MudarFrequencia_ExigeNovaDataInicial_EComApplyToPendingAjustaAsPrevistas()
    {
        var created = await CreateAsync(_alice, Daily(amount: 10m, start: Today.AddDays(-3)));
        var newStart = Today.AddDays(10);

        // A data inicial atual (no passado) não serve de âncora para a frequência nova.
        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { frequency = "Weekly" }),
            HttpStatusCode.UnprocessableEntity, Recurrence.NewAnchorRequiredMessage);

        using var response = await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}",
            new { frequency = "Weekly", startDate = newStart, amount = 70m, applyToPending = true });
        var updated = await ReadAsync<RecurrenceResponse>(response, HttpStatusCode.OK);
        Assert.Equal((RecurrenceFrequency.Weekly, newStart, (DateOnly?)Today.AddDays(29)), (updated.Frequency, updated.StartDate, updated.GeneratedThrough));

        var live = (await OccurrencesAsync(_alice, created.Id))
            .Where(o => o.Transaction!.Status == TransactionStatus.Pending)
            .ToDictionary(o => o.ScheduledDate, o => o.Transaction!.Amount);

        // Atrasadas: intocadas. De hoje até a véspera da nova data inicial: regra antiga com o valor novo.
        // A partir dela: só as datas semanais (as diárias fora da regra nova foram canceladas).
        var expected = Enumerable.Range(-3, 13).Select(Today.AddDays)
            .Concat(RecurrenceSchedule.Dates(newStart, RecurrenceFrequency.Weekly, newStart, Today.AddDays(29)));
        Assert.Equal(expected, live.Keys.Order());
        Assert.All(live.Where(p => p.Key < Today), p => Assert.Equal(10m, p.Value));
        Assert.All(live.Where(p => p.Key >= Today), p => Assert.Equal(70m, p.Value));
        Assert.Equal(33, await CountTransactionsAsync()); // nenhuma duplicada: as semanais reaproveitam a ocorrência da data
    }

    // ---------- Pausar, reativar, encerrar ----------

    [Fact]
    public async Task Pausar_MantemAsFuturas_EComCancelPendingCancelaSoAsElegiveis()
    {
        var keep = await CreateAsync(_alice, Daily(description: "Mantém"));
        var cancel = await CreateAsync(_alice, Daily(start: Today.AddDays(-1), description: "Cancela"));
        var cancelOccurrences = await OccurrencesAsync(_alice, cancel.Id);
        var editedByHand = cancelOccurrences.Single(o => o.ScheduledDate == Today.AddDays(2)).Transaction!;
        using (var r = await _alice.Client.PatchAsJsonAsync($"/api/v1/transactions/{editedByHand.Id}", new { amount = 11m }))
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }

        var paused = await PostAsync<RecurrenceResponse>($"{Route}/{keep.Id}/pause", null, HttpStatusCode.OK);
        await PostAsync<RecurrenceResponse>($"{Route}/{cancel.Id}/pause", new { cancelPending = true }, HttpStatusCode.OK);

        Assert.Equal(RecurrenceStatus.Paused, paused.Status);
        Assert.All(await OccurrencesAsync(_alice, keep.Id), o => Assert.Equal(TransactionStatus.Pending, o.Transaction!.Status));

        var after = (await OccurrencesAsync(_alice, cancel.Id)).ToDictionary(o => o.ScheduledDate, o => o.Transaction!.Status);
        Assert.Equal(TransactionStatus.Pending, after[Today.AddDays(-1)]); // atrasada
        Assert.Equal(TransactionStatus.Pending, after[Today.AddDays(2)]);  // editada
        Assert.Equal(29, after.Values.Count(s => s == TransactionStatus.Canceled)); // Today..Today+29 menos a editada

        // Pausada não gera.
        _clock.AdvanceDays(5);
        Assert.Equal(0, (await GenerateAsync(_alice)).Generated);
    }

    [Fact]
    public async Task Reativar_NaoGeraOPeriodoPausado_ERecomecaNoDiaDaReativacao()
    {
        var created = await CreateAsync(_alice, Daily());
        await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/pause", null, HttpStatusCode.OK);
        _clock.AdvanceDays(40);

        var resumed = await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/resume", null, HttpStatusCode.OK);

        Assert.Equal((RecurrenceStatus.Active, (DateOnly?)Today.AddDays(69)), (resumed.Status, resumed.GeneratedThrough));
        var dates = (await OccurrencesAsync(_alice, created.Id)).Select(o => o.ScheduledDate).ToList();
        Assert.Equal(Enumerable.Range(0, 30).Concat(Enumerable.Range(40, 30)).Select(Today.AddDays), dates);
    }

    [Fact]
    public async Task Encerrar_EhDefinitivo()
    {
        var created = await CreateAsync(_alice, Daily());

        var ended = await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/end", new { cancelPending = true }, HttpStatusCode.OK);

        Assert.Equal(RecurrenceStatus.Ended, ended.Status);
        Assert.All(await OccurrencesAsync(_alice, created.Id), o => Assert.Equal(TransactionStatus.Canceled, o.Transaction!.Status));
        foreach (var action in new[] { "pause", "resume", "end" })
        {
            using var response = await _alice.Client.PostAsync($"{Route}/{created.Id}/{action}", null);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        }

        await AssertDetailAsync(await _alice.Client.PatchAsJsonAsync($"{Route}/{created.Id}", new { amount = 1m }),
            HttpStatusCode.UnprocessableEntity, Recurrence.EndedIsFinalMessage);
        _clock.AdvanceDays(5);
        Assert.Equal(0, (await GenerateAsync(_alice)).Generated);
        Assert.Equal([created.Id], (await ListAsync(_alice, "?status=Ended")).Select(r => r.Id));
        Assert.Empty(await ListAsync(_alice, "?status=Active"));
    }

    // ---------- Fonte ou categoria arquivada ----------

    [Fact]
    public async Task FonteArquivada_GeracaoPulaEAvisa_SemAvancarOCursor()
    {
        var created = await CreateAsync(_alice, Daily(description: "Academia"));
        using (var r = await _alice.Client.PostAsync($"/api/v1/financial-sources/{_bank}/archive", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        }

        _clock.AdvanceDays(3);
        var result = await GenerateAsync(_alice);

        Assert.Equal(0, result.Generated);
        var blocked = Assert.Single(result.Blocked);
        Assert.Equal((created.Id, "Academia", RecurrenceService.ArchivedSourceReason), (blocked.Id, blocked.Description, blocked.Reason));
        var current = await GetAsync(_alice, created.Id);
        Assert.Equal((RecurrenceStatus.Active, (DateOnly?)Today.AddDays(29)), (current.Status, current.GeneratedThrough));

        // Desarquivada, a geração recupera o que faltou.
        using (var r = await _alice.Client.PostAsync($"/api/v1/financial-sources/{_bank}/unarchive", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        }

        Assert.Equal(3, (await GenerateAsync(_alice)).Generated);
    }

    [Fact]
    public async Task CategoriaArquivada_GeracaoPulaEAvisa()
    {
        var category = await CreateCategoryAsync(_alice, new { name = "Assinaturas", kind = "Expense" });
        var created = await CreateAsync(_alice, Daily(category: category));
        using (var r = await _alice.Client.PostAsync($"/api/v1/categories/{category}/archive", null))
        {
            Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        }

        _clock.AdvanceDays(1);
        var result = await GenerateAsync(_alice);

        Assert.Equal((created.Id, RecurrenceService.ArchivedCategoryReason), (Assert.Single(result.Blocked).Id, result.Blocked[0].Reason));
        Assert.Equal(Today.AddDays(29), (await GetAsync(_alice, created.Id)).GeneratedThrough);
    }

    public static TheoryData<string, string> StopsWithArchived => new()
    {
        { "pause", "source" }, { "pause", "category" }, { "end", "source" }, { "end", "category" },
    };

    [Theory]
    [MemberData(nameof(StopsWithArchived))]
    public async Task PausarOuEncerrar_ComGeracaoVencidaBloqueada_Responde422ENaoMudaNada(string action, string archived)
    {
        var category = await CreateCategoryAsync(_alice, new { name = "Assinaturas", kind = "Expense" });
        var created = await CreateAsync(_alice, Daily(category: category));
        _clock.AdvanceDays(35); // vencidas a gerar: Today+30..Today+35
        await ArchiveAsync(archived == "source" ? $"/api/v1/financial-sources/{_bank}" : $"/api/v1/categories/{category}");
        var before = await PersistedAsync(created.Id);

        using var response = await _alice.Client.PostAsJsonAsync($"{Route}/{created.Id}/{action}", new { cancelPending = true });

        await AssertDetailAsync(response, HttpStatusCode.UnprocessableEntity,
            $"{Reason(archived)} {RecurrenceService.BlockedStopMessage}");
        var after = await PersistedAsync(created.Id);
        Assert.Equal(before, after);
        Assert.Equal((RecurrenceStatus.Active, (DateOnly?)Today.AddDays(29), 30, 30, 30), after);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("category")]
    public async Task Reativar_ComGeracaoBloqueada_Responde422EContinuaPausada(string archived)
    {
        var category = await CreateCategoryAsync(_alice, new { name = "Assinaturas", kind = "Expense" });
        var created = await CreateAsync(_alice, Daily(category: category));
        await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/pause", null, HttpStatusCode.OK);
        _clock.AdvanceDays(5); // a reativação geraria Today+30..Today+34
        await ArchiveAsync(archived == "source" ? $"/api/v1/financial-sources/{_bank}" : $"/api/v1/categories/{category}");
        var before = await PersistedAsync(created.Id);

        using var response = await _alice.Client.PostAsync($"{Route}/{created.Id}/resume", null);

        await AssertDetailAsync(response, HttpStatusCode.UnprocessableEntity,
            $"{Reason(archived)} {RecurrenceService.BlockedResumeMessage}");
        var after = await PersistedAsync(created.Id);
        Assert.Equal(before, after);
        Assert.Equal((RecurrenceStatus.Paused, (DateOnly?)Today.AddDays(29), 30, 30, 30), after);

        // Desarquivada, a reativação funciona e gera a janela a partir de hoje.
        await ArchiveAsync(archived == "source" ? $"/api/v1/financial-sources/{_bank}" : $"/api/v1/categories/{category}", "unarchive");
        var resumed = await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/resume", null, HttpStatusCode.OK);
        Assert.Equal((RecurrenceStatus.Active, (DateOnly?)Today.AddDays(34)), (resumed.Status, resumed.GeneratedThrough));
        Assert.Equal(35, (await PersistedAsync(created.Id)).Occurrences);
    }

    [Fact]
    public async Task PausarDepoisDeDesarquivar_GeraAsVencidasEPausa_SemPerderNenhuma()
    {
        var created = await CreateAsync(_alice, Daily());
        _clock.AdvanceDays(35); // vencidas a gerar: Today+30..Today+35
        await ArchiveAsync($"/api/v1/financial-sources/{_bank}");
        using (var blocked = await _alice.Client.PostAsync($"{Route}/{created.Id}/pause", null))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, blocked.StatusCode);
        }

        await ArchiveAsync($"/api/v1/financial-sources/{_bank}", "unarchive");
        await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/pause", null, HttpStatusCode.OK);

        Assert.Equal((RecurrenceStatus.Paused, (DateOnly?)Today.AddDays(35), 36, 36, 36), await PersistedAsync(created.Id));
        Assert.Equal(Enumerable.Range(0, 36).Select(Today.AddDays), (await OccurrencesAsync(_alice, created.Id)).Select(o => o.ScheduledDate));
    }

    [Fact]
    public async Task PausarComFonteArquivada_SemVencidasAGerar_Pausa()
    {
        // Bloqueio só importa quando há o que gerar: sem vencidas, pausar não perde nada.
        var created = await CreateAsync(_alice, Daily());
        await ArchiveAsync($"/api/v1/financial-sources/{_bank}");

        var paused = await PostAsync<RecurrenceResponse>($"{Route}/{created.Id}/pause", null, HttpStatusCode.OK);

        Assert.Equal(RecurrenceStatus.Paused, paused.Status);
        Assert.Equal(RecurrenceStatus.Paused, (await PersistedAsync(created.Id)).Status);
    }

    // ---------- Isolamento ----------

    [Fact]
    public async Task OutroUsuario_Recebe404EmTodasAsRotas_ENaoVeNemGeraNada()
    {
        var created = await CreateAsync(_alice, Daily());
        var occurrence = (await OccurrencesAsync(_alice, created.Id))[0];
        using var bob = (await LoggedInSessionAsync()).Session;
        var bobBank = await CreateSourceAsync(bob, "Banco do Bob");
        var bobRecurrence = await CreateAsync(bob, new
        {
            type = "Expense", amount = 1m, sourceId = bobBank, categoryId = Alimentacao, frequency = "Monthly", startDate = Today,
        });

        var r = $"{Route}/{created.Id}";
        var o = $"{r}/occurrences/{occurrence.Id}";
        var calls = new Func<Task<HttpResponseMessage>>[]
        {
            () => bob.Client.GetAsync(r),
            () => bob.Client.PatchAsJsonAsync(r, new { amount = 1m }),
            () => bob.Client.PostAsync($"{r}/pause", null),
            () => bob.Client.PostAsync($"{r}/resume", null),
            () => bob.Client.PostAsync($"{r}/end", null),
            () => bob.Client.GetAsync($"{r}/occurrences"),
            () => bob.Client.PostAsJsonAsync($"{r}/skips", new { date = Today.AddDays(40) }),
            () => bob.Client.GetAsync(o),
            () => bob.Client.PatchAsJsonAsync(o, new { amount = 1m }),
            () => bob.Client.PostAsync($"{o}/skip", null),
            () => bob.Client.PostAsync($"{o}/cancel", null),
            () => bob.Client.PostAsync($"{o}/confirm", null),
            // Ocorrência da Alice pendurada na recorrência do Bob.
            () => bob.Client.GetAsync($"{Route}/{bobRecurrence.Id}/occurrences/{occurrence.Id}"),
            () => bob.Client.PostAsync($"{Route}/{bobRecurrence.Id}/occurrences/{occurrence.Id}/confirm", null),
            // Lançamento gerado para a Alice, pela rota de lançamentos.
            () => bob.Client.GetAsync($"/api/v1/transactions/{occurrence.Transaction!.Id}"),
        };

        foreach (var call in calls)
        {
            using var response = await call();
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal([bobRecurrence.Id], (await ListAsync(bob)).Select(x => x.Id));
        _clock.AdvanceDays(40);
        await GenerateAsync(bob);
        Assert.Equal(30, (await OccurrencesAsync(_alice, created.Id)).Count); // a geração do Bob não tocou na da Alice
        var unchanged = await GetAsync(_alice, created.Id);
        Assert.Equal((RecurrenceStatus.Active, (DateOnly?)Today.AddDays(29)), (unchanged.Status, unchanged.GeneratedThrough));
    }

    [Fact]
    public async Task OutroUsuario_NaoUsaFonteNemCategoriaDaAlice()
    {
        var aliceCategory = await CreateCategoryAsync(_alice, new { name = "Pets", kind = "Expense" });
        using var bob = (await LoggedInSessionAsync()).Session;
        var bobBank = await CreateSourceAsync(bob, "Banco do Bob");

        using (var response = await bob.Client.PostAsJsonAsync(Route, Daily(source: _bank)))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using (var response = await bob.Client.PostAsJsonAsync(Route, Daily(source: bobBank, category: aliceCategory)))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        var bobRecurrence = await CreateAsync(bob, Daily(source: bobBank));
        using (var response = await bob.Client.PatchAsJsonAsync($"{Route}/{bobRecurrence.Id}", new { sourceId = _bank }))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using (var response = await bob.Client.PatchAsJsonAsync($"{Route}/{bobRecurrence.Id}", new { categoryId = aliceCategory }))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Empty(await ListAsync(_alice));
    }

    [Fact]
    public async Task SemLogin_Responde401()
    {
        using var anonymous = _factory.CreateSession();

        using var response = await anonymous.Client.GetAsync(Route);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ---------- Apoio ----------

    private object Daily(decimal amount = 10m, DateOnly? start = null, DateOnly? endDate = null, string? description = null,
        Guid? source = null, Guid? category = null) => new
    {
        type = "Expense", amount, description, sourceId = source ?? _bank, categoryId = category ?? Alimentacao,
        frequency = "Daily", startDate = start ?? Today, endDate,
    };

    private static Guid GlobalId(string name) => GlobalCategorySeed.Categories.Single(c => c.Name == name).Id;

    private async Task<(ApiSession Session, Guid UserId)> LoggedInSessionAsync()
    {
        var session = _factory.CreateSession();
        await session.RegisterAndLoginAsync();
        using var me = await session.MeAsync();
        return (session, (await me.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private static async Task<Guid> CreateSourceAsync(ApiSession session, string name)
    {
        using var response = await session.Client.PostAsJsonAsync("/api/v1/financial-sources", new { name, type = "BankAccount" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateCategoryAsync(ApiSession session, object body)
    {
        using var response = await session.Client.PostAsJsonAsync("/api/v1/categories", body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<RecurrenceResponse> CreateAsync(ApiSession session, object body) =>
        await ReadAsync<RecurrenceResponse>(await session.Client.PostAsJsonAsync(Route, body), HttpStatusCode.Created);

    private static async Task<RecurrenceResponse> GetAsync(ApiSession session, Guid id) =>
        await ReadAsync<RecurrenceResponse>(await session.Client.GetAsync($"{Route}/{id}"), HttpStatusCode.OK);

    private static async Task<List<RecurrenceResponse>> ListAsync(ApiSession session, string query = "") =>
        await ReadAsync<List<RecurrenceResponse>>(await session.Client.GetAsync($"{Route}{query}"), HttpStatusCode.OK);

    private static async Task<List<OccurrenceResponse>> OccurrencesAsync(ApiSession session, Guid id) =>
        await ReadAsync<List<OccurrenceResponse>>(await session.Client.GetAsync($"{Route}/{id}/occurrences"), HttpStatusCode.OK);

    private static async Task<GenerationResponse> GenerateAsync(ApiSession session) =>
        await ReadAsync<GenerationResponse>(await session.Client.PostAsync($"{Route}/generate", null), HttpStatusCode.OK);

    private async Task<T> PostAsync<T>(string url, object? body, HttpStatusCode expected) =>
        await ReadAsync<T>(body is null ? await _alice.Client.PostAsync(url, null) : await _alice.Client.PostAsJsonAsync(url, body), expected);

    private Task<T> PostOccurrenceAsync<T>(Guid recurrenceId, Guid occurrenceId, string action, HttpStatusCode expected) =>
        PostAsync<T>($"{Route}/{recurrenceId}/occurrences/{occurrenceId}/{action}", null, expected);

    private async Task<decimal> BalanceAsync() =>
        (await ReadAsync<FinancialSourceBalanceResponse>(
            await _alice.Client.GetAsync($"/api/v1/financial-sources/{_bank}/balance"), HttpStatusCode.OK)).Balance;

    private async Task ArchiveAsync(string resource, string action = "archive")
    {
        using var response = await _alice.Client.PostAsync($"{resource}/{action}", null);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
    }

    private static string Reason(string archived) =>
        archived == "source" ? RecurrenceService.ArchivedSourceReason : RecurrenceService.ArchivedCategoryReason;

    /// <summary>
    /// Estado gravado no banco (não a resposta da API): situação e cursor da recorrência, ocorrências, lançamentos
    /// da Alice e quantos deles continuam previstos.
    /// </summary>
    private async Task<(RecurrenceStatus Status, DateOnly? Cursor, int Occurrences, int Transactions, int Pending)> PersistedAsync(Guid recurrenceId)
    {
        await using var context = database.CreateContext(_aliceId);
        var recurrence = await context.Recurrences.AsNoTracking().SingleAsync(r => r.Id == recurrenceId);
        return (recurrence.Status, recurrence.GeneratedThrough,
            await context.RecurrenceOccurrences.CountAsync(o => o.RecurrenceId == recurrenceId),
            await context.Transactions.CountAsync(),
            await context.Transactions.CountAsync(t => t.Status == TransactionStatus.Pending));
    }

    /// <summary>Lançamentos da Alice no banco (pelo filtro de usuário).</summary>
    private async Task<int> CountTransactionsAsync()
    {
        await using var context = database.CreateContext(_aliceId);
        return await context.Transactions.CountAsync();
    }

    /// <summary>Cada data programada tem uma ocorrência e um lançamento, e o cursor chegou ao fim da janela.</summary>
    private async Task AssertExactlyOncePerDateAsync(Guid recurrenceId, int expected)
    {
        await using var context = database.CreateContext(_aliceId);
        var occurrences = await context.RecurrenceOccurrences.Where(o => o.RecurrenceId == recurrenceId).ToListAsync();
        var transactionIds = occurrences.Select(o => o.TransactionId!.Value).ToList();

        Assert.Equal(expected, occurrences.Count);
        Assert.Equal(expected, occurrences.Select(o => o.ScheduledDate).Distinct().Count());
        Assert.Equal(expected, await context.Transactions.CountAsync());
        Assert.Equal(expected, await context.Transactions.CountAsync(t => transactionIds.Contains(t.Id)));
        Assert.Equal(BrasiliaTime.Today(_clock).AddDays(29),
            (await context.Recurrences.AsNoTracking().SingleAsync(r => r.Id == recurrenceId)).GeneratedThrough);
    }

    /// <summary>
    /// Deixa a recorrência como se o gerador nunca tivesse rodado (sem ocorrências, sem lançamentos, cursor nulo),
    /// por SQL direto no teste, para várias gerações disputarem as mesmas datas.
    /// </summary>
    private async Task SimulateGeneratorNeverRanAsync(Guid recurrenceId)
    {
        await using var context = database.CreateContext(currentUserId: null);
        await context.Database.ExecuteSqlAsync($"""
            DECLARE @ids TABLE (Id uniqueidentifier);
            INSERT INTO @ids SELECT TransactionId FROM RecurrenceOccurrences WHERE RecurrenceId = {recurrenceId} AND TransactionId IS NOT NULL;
            DELETE FROM RecurrenceOccurrences WHERE RecurrenceId = {recurrenceId};
            DELETE FROM Transactions WHERE Id IN (SELECT Id FROM @ids);
            UPDATE Recurrences SET GeneratedThrough = NULL WHERE Id = {recurrenceId};
            """);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        using (response)
        {
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
        }
    }

    private static async Task AssertDetailAsync(HttpResponseMessage response, HttpStatusCode expected, string expectedDetail)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(expected == response.StatusCode, $"{response.StatusCode}: {body}");
            using var json = JsonDocument.Parse(body);
            Assert.Equal(expectedDetail, json.RootElement.GetProperty("detail").GetString());
        }
    }

    private static async Task AssertFieldAsync(HttpResponseMessage response, string field, string message)
    {
        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{response.StatusCode}: {body}");
            using var json = JsonDocument.Parse(body);
            Assert.Equal(message, json.RootElement.GetProperty("errors").GetProperty(field)[0].GetString());
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Relógio que o teste avança (só o das recorrências).</summary>
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void AdvanceDays(int days) => _now = _now.AddDays(days);

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>
    /// Falha os próximos <c>failures</c> INSERTs em RecurrenceOccurrences. Conta quantos INSERTs em Transactions a
    /// gravação que falhou já tinha executado, para provar que a falha veio no meio e que o rollback desfez tudo.
    /// </summary>
    private sealed class FailingCommandInterceptor : DbCommandInterceptor
    {
        private int _failuresLeft;
        private int _transactionInserts;

        public int TransactionInsertsBeforeFailure { get; private set; }

        public void Arm(int failures) => _failuresLeft = failures;

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Check(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Check(command);
            return ValueTask.FromResult(result);
        }

        private void Check(DbCommand command)
        {
            if (Volatile.Read(ref _failuresLeft) <= 0)
            {
                return;
            }

            if (command.CommandText.Contains("INSERT INTO [Transactions]", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _transactionInserts);
            }
            else if (command.CommandText.Contains("INSERT INTO [RecurrenceOccurrences]", StringComparison.Ordinal)
                && Interlocked.Decrement(ref _failuresLeft) >= 0)
            {
                TransactionInsertsBeforeFailure = Interlocked.Exchange(ref _transactionInserts, 0);
                throw new InvalidOperationException("Falha simulada no meio da gravação.");
            }
        }
    }
}
