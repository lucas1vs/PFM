using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using PFM.Application.Common.Errors;
using PFM.Domain.Common;
using PFM.Infrastructure.Persistence;

namespace PFM.API.ErrorHandling;

/// <summary>
/// Erros esperados viram respostas HTTP próprias; roda antes do <see cref="GlobalExceptionHandler"/> (500 genérico).
/// <list type="bullet">
/// <item><see cref="ValidationException"/> (FluentValidation) → 400 com os erros por campo;</item>
/// <item><see cref="ForbiddenOperationException"/> (ex.: alterar categoria global) → 403;</item>
/// <item><see cref="NotFoundException"/>, <see cref="OwnershipViolationException"/> e
/// <see cref="DbUpdateConcurrencyException"/> (dono forjado) → 404, sem revelar que o registro existe;</item>
/// <item><see cref="DbUpdateConcurrencyException"/> em entidade com versão (rowversion, ex.: lançamentos) → 409:
/// edição simultânea de verdade. O dono forjado nunca chega aqui, porque o serviço só carrega registros do
/// usuário (filtro global) e o SaveChanges recusa dono diferente antes;</item>
/// <item>violação do índice único de estorno (<c>IX_Transactions_ReversalOfId</c>) → 409 "já foi estornado";</item>
/// <item>violação dos índices únicos das ocorrências de recorrência → 409 (geração simultânea);</item>
/// <item>violação do índice único da fatura do cartão (duas operações criando a mesma fatura) → 409;</item>
/// <item>violação dos índices únicos do orçamento (duas requisições criando ou fechando o mesmo mês) → 409;</item>
/// <item>violação dos índices únicos do patrimônio registrado (duas correções simultâneas) → 409;</item>
/// <item><see cref="DuplicateNameException"/> e violação (2601/2627) de um dos índices únicos de nome de
/// <c>FinancialSources</c>, <c>Categories</c> e <c>CreditCards</c> → 409. Índice único de outras tabelas (ex.: e-mail em AspNetUsers
/// num cadastro simultâneo) continua 500: o /register nunca pode revelar que o e-mail existe;</item>
/// <item><see cref="DomainException"/> (regra de negócio) → 422 com a mensagem da regra.</item>
/// </list>
/// Nenhuma resposta leva detalhes internos (tipo da exceção, pilha, SQL).
/// </summary>
internal sealed class ExpectedExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<ExpectedExceptionHandler> logger) : IExceptionHandler
{
    public const string NotFoundTitle = "Registro não encontrado.";
    public const string DuplicateNameTitle = "Já existe um registro com esse nome.";
    public const string ValidationTitle = "Dados inválidos.";
    public const string ForbiddenTitle = "Operação não permitida.";
    public const string BusinessRuleTitle = "Operação não permitida pela regra de negócio.";
    public const string ConcurrentEditTitle = "O registro foi alterado por outra requisição.";
    public const string ConcurrentEditDetail = "Recarregue o registro e tente de novo.";
    public const string AlreadyReversedDetail = "O lançamento já foi estornado.";
    public const string ConcurrentGenerationDetail = "A recorrência foi atualizada por outra requisição. Tente de novo.";

    public const string ConcurrentCardDetail = "O cartão recebeu outra operação ao mesmo tempo. Tente de novo.";

    /// <summary>Índice único que impede estornar o mesmo lançamento duas vezes (conferido por teste).</summary>
    public const string ReversalIndex = "IX_Transactions_ReversalOfId";

    /// <summary>
    /// Índices únicos das ocorrências de recorrência: a mesma data (ou o mesmo lançamento) gravada por duas
    /// gerações ao mesmo tempo. O gerador já tenta de novo uma vez; se ainda assim colidir, 409 (conferido por teste).
    /// </summary>
    public static readonly IReadOnlySet<string> OccurrenceIndexes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IX_RecurrenceOccurrences_RecurrenceId_ScheduledDate",
        "IX_RecurrenceOccurrences_TransactionId",
    };

    /// <summary>
    /// Índice único da fatura (cartão + ciclo): duas compras simultâneas criando a mesma fatura (conferido por teste).
    /// </summary>
    public const string CardInvoiceIndex = "IX_CardInvoices_CardId_CycleMonth";

    /// <summary>Índices únicos do orçamento: o mesmo mês criado ou fechado por duas requisições ao mesmo tempo (conferido por teste).</summary>
    public static readonly IReadOnlySet<string> BudgetIndexes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IX_Budgets_UserId_Month",
        "IX_BudgetItems_BudgetId_CategoryId",
        "IX_BudgetClosures_BudgetId",
    };

    /// <summary>Índice único do encerramento em vigor: a mesma caixinha encerrada duas vezes ao mesmo tempo (conferido por teste).</summary>
    public const string SavingsBoxClosureIndex = "IX_SavingsBoxClosures_SavingsBoxId";

    /// <summary>
    /// Índices únicos do patrimônio. O do mês repetido o serviço já resolve, devolvendo o registro existente; o da correção
    /// aparece quando duas são feitas ao mesmo tempo (conferido por teste).
    /// </summary>
    public static readonly IReadOnlySet<string> NetWorthIndexes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IX_NetWorthSnapshots_UserId_Month",
        "IX_NetWorthCorrections_SnapshotId_Number",
    };

    /// <summary>Erros do SQL Server para chave duplicada: 2601 (índice único) e 2627 (constraint UNIQUE/PK).</summary>
    private static readonly int[] UniqueViolationNumbers = [2601, 2627];

    /// <summary>
    /// Índices únicos de nome que viram 409. Precisam bater com o modelo do EF Core
    /// (conferido por teste: <c>UniqueViolationDetectionTests</c>).
    /// </summary>
    public static readonly IReadOnlySet<string> DuplicateNameIndexes = new HashSet<string>(StringComparer.Ordinal)
    {
        "IX_FinancialSources_UserId_Name",
        "IX_Categories_UserId_ParentId_Kind_Name",
        "IX_CreditCards_UserId_Name",
    };

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = Classify(exception);
        if (problem is null)
        {
            return false;
        }

        // Tentativa de mexer no registro de outro usuário merece aviso; o resto é fluxo normal.
        var suspicious = exception is OwnershipViolationException
            || (exception is DbUpdateConcurrencyException && problem.Status == StatusCodes.Status404NotFound);
        var level = suspicious ? LogLevel.Warning : LogLevel.Information;
        logger.Log(level, "Erro esperado {ExceptionType} em {Method} {Path} → {StatusCode}.",
            exception.GetType().Name, httpContext.Request.Method, httpContext.Request.Path, problem.Status);

        httpContext.Response.StatusCode = problem.Status!.Value;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
    }

    /// <summary>ProblemDetails do erro esperado, ou <c>null</c> se a exceção não é um erro esperado (vai para o 500).</summary>
    public static ProblemDetails? Classify(Exception exception) => exception switch
    {
        ValidationException validation => new ValidationProblemDetails(validation.Errors
            .GroupBy(error => error.PropertyName)
            .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).ToArray()))
        {
            Status = StatusCodes.Status400BadRequest,
            Title = ValidationTitle,
        },
        ForbiddenOperationException => Problem(StatusCodes.Status403Forbidden, ForbiddenTitle, exception.Message),
        DbUpdateConcurrencyException concurrency when HasRowVersion(concurrency) =>
            Problem(StatusCodes.Status409Conflict, ConcurrentEditTitle, ConcurrentEditDetail),
        NotFoundException or OwnershipViolationException or DbUpdateConcurrencyException =>
            Problem(StatusCodes.Status404NotFound, NotFoundTitle, detail: null),
        DuplicateNameException => Problem(StatusCodes.Status409Conflict, DuplicateNameTitle, exception.Message),
        DbUpdateException update when IsUniqueViolation(update, ReversalIndex) =>
            Problem(StatusCodes.Status409Conflict, ConcurrentEditTitle, AlreadyReversedDetail),
        DbUpdateException update when OccurrenceIndexes.Any(index => IsUniqueViolation(update, index)) =>
            Problem(StatusCodes.Status409Conflict, ConcurrentEditTitle, ConcurrentGenerationDetail),
        DbUpdateException update when IsUniqueViolation(update, CardInvoiceIndex) =>
            Problem(StatusCodes.Status409Conflict, ConcurrentEditTitle, ConcurrentCardDetail),
        DbUpdateException update when BudgetIndexes.Concat(NetWorthIndexes).Append(SavingsBoxClosureIndex).Any(index => IsUniqueViolation(update, index)) =>
            Problem(StatusCodes.Status409Conflict, ConcurrentEditTitle, ConcurrentEditDetail),
        DbUpdateException update when IsDuplicateNameViolation(update) =>
            Problem(StatusCodes.Status409Conflict, DuplicateNameTitle, detail: null),
        DomainException => Problem(StatusCodes.Status422UnprocessableEntity, BusinessRuleTitle, exception.Message),
        _ => null,
    };

    /// <summary>
    /// Chave duplicada (2601/2627) em um dos <see cref="DuplicateNameIndexes"/>. O nome do índice vem entre aspas
    /// simples na mensagem do SQL Server (ex.: "... with unique index 'IX_...'").
    /// </summary>
    public static bool IsDuplicateNameViolation(DbUpdateException exception) =>
        DuplicateNameIndexes.Any(index => IsUniqueViolation(exception, index));

    private static bool IsUniqueViolation(DbUpdateException exception, string index) =>
        exception.InnerException is SqlException sql
        && UniqueViolationNumbers.Contains(sql.Number)
        && sql.Message.Contains($"'{index}'", StringComparison.Ordinal);

    /// <summary>Alguma entidade envolvida tem versão gerada pelo banco (rowversion) como token de concorrência.</summary>
    private static bool HasRowVersion(DbUpdateConcurrencyException exception) =>
        exception.Entries.Any(entry => entry.Metadata.GetProperties().Any(property =>
            property.IsConcurrencyToken && property.ValueGenerated == Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.OnAddOrUpdate));

    private static ProblemDetails Problem(int status, string title, string? detail) =>
        new() { Status = status, Title = title, Detail = detail };
}
