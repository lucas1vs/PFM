using System.Reflection;
using System.Reflection.Emit;
using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;
using PFM.Domain.Transactions;

namespace PFM.Tests.Architecture;

/// <summary>
/// Nenhum projeto de src pode contornar o isolamento por usuário do AppDbContext sem uma exceção explícita:
/// nada de operações em lote (ExecuteUpdate/ExecuteDelete, que não passam pela proteção de dono nem pela
/// validação do SaveChanges), SQL cru (FromSql/ExecuteSql/SqlQuery) nem IgnoreQueryFilters.
/// <para>
/// O teste lê o IL de todos os métodos (inclusive lambdas e máquinas de estado de async) do Domain, da
/// Application, da Infrastructure e da API, e procura chamadas a esses métodos do EF Core. As únicas exceções
/// estão em <see cref="AllowedExceptions"/>, cada uma com a justificativa e os testes que a cobrem; uma exceção
/// que deixa de existir também falha, para a lista não ficar obsoleta. As migrations não usam nenhum desses
/// métodos (<c>MigrationBuilder.Sql</c> não está na lista).
/// </para>
/// </summary>
public sealed class DataAccessArchitectureTests
{
    private static readonly HashSet<string> ForbiddenMethods =
    [
        "ExecuteUpdate", "ExecuteUpdateAsync", "ExecuteDelete", "ExecuteDeleteAsync",
        "FromSql", "FromSqlRaw", "FromSqlInterpolated",
        "ExecuteSql", "ExecuteSqlAsync", "ExecuteSqlRaw", "ExecuteSqlRawAsync",
        "ExecuteSqlInterpolated", "ExecuteSqlInterpolatedAsync",
        "SqlQuery", "SqlQueryRaw",
        "IgnoreQueryFilters",
    ];

    /// <summary>Chamada encontrada: tipo e método como no código-fonte, e o método do EF Core chamado.</summary>
    public sealed record Call(string Type, string Member, string Called)
    {
        public override string ToString() => $"{Type}.{Member} → {Called}";
    }

    /// <summary>
    /// Exceções justificadas. Para incluir uma nova: justificativa aqui, testes que cubram o comportamento e a
    /// seção "Exceções ao isolamento" do README.
    /// </summary>
    private static readonly Dictionary<Call, string> AllowedExceptions = new()
    {
        // Contagem atômica de tentativas erradas: o UPDATE com SET relativo trava a linha e não perde incremento
        // em requisições simultâneas. AspNetUsers não tem filtro por usuário nem proteção de dono.
        // Testes: AuthConcurrencyAndFailureTests (AccessFailed_*, *EmParalelo*).
        [new("PFM.Infrastructure.Identity.AppUserManager", "AccessFailedAsync", "ExecuteUpdateAsync")] =
            "contagem atômica de tentativas de login",

        // Validação da hierarquia de categorias no SaveChanges: só em operação de sistema (seed das globais;
        // BeginSystemOperation é interno) a principal é procurada sem o filtro. Para o usuário, o filtro vale.
        // Testes: SystemOperationAccessTests, CategoryHierarchyIntegrityTests e CategoryIsolationTests.
        [new("PFM.Infrastructure.Persistence.AppDbContext", "ParentsQuery", "IgnoreQueryFilters")] =
            "hierarquia de categorias em operação de sistema",
    };

    public static TheoryData<string> Assemblies => new() { "PFM.Domain", "PFM.Application", "PFM.Infrastructure", "PFM.API" };

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void NenhumProjeto_UsaLoteSqlCruNemIgnoreQueryFilters_ForaDasExcecoes(string assemblyName)
    {
        var violations = FindAll(assemblyName).Where(call => !AllowedExceptions.ContainsKey(call)).ToList();

        Assert.True(violations.Count == 0,
            "Chamadas proibidas (se for mesmo necessário, justifique em AllowedExceptions):\n" + string.Join("\n", violations));
    }

    [Fact]
    public void ExcecoesPermitidas_ContinuamExistindo()
    {
        var found = new[] { "PFM.Domain", "PFM.Application", "PFM.Infrastructure", "PFM.API" }.SelectMany(FindAll).ToHashSet();

        var stale = AllowedExceptions.Keys.Where(call => !found.Contains(call)).ToList();

        Assert.True(stale.Count == 0, "Exceções que não existem mais (remova da lista e do README):\n" + string.Join("\n", stale));
    }

    [Fact]
    public void Verificador_EncontraAsChamadasProibidas_ComTipoEMetodoDoCodigoFonte()
    {
        // Controle positivo: sem isto, um verificador quebrado passaria sempre.
        var violations = WithNestedTypes(typeof(CodeThatBypassesIsolation)).SelectMany(FindForbiddenCalls).ToList();

        var bypass = typeof(CodeThatBypassesIsolation).FullName!;
        Assert.Contains(new Call(bypass, "Bypass", "IgnoreQueryFilters"), violations);
        Assert.Contains(new Call(bypass, "Bypass", "FromSqlRaw"), violations);
        Assert.Contains(new Call(bypass, "Bypass", "ExecuteDeleteAsync"), violations); // dentro da máquina de estado
        Assert.Contains(new Call(bypass, "Lambda", "ExecuteSqlRawAsync"), violations); // dentro de uma lambda
    }

    /// <summary>
    /// Regras dos lançamentos num lugar só: fora do domínio, lançamento só é criado, editado, confirmado,
    /// cancelado ou estornado pelo <c>TransactionService</c>. As recorrências e o pagamento de fatura usam os métodos <c>Prepare*</c> dele,
    /// nunca o domínio do lançamento direto (para não duplicar validação, carga de fonte e categoria).
    /// </summary>
    [Fact]
    public void LancamentosSoMudamPeloTransactionService()
    {
        string[] mutators =
        [
            nameof(Transaction.CreateIncomeOrExpense), nameof(Transaction.CreateTransfer),
            nameof(Transaction.CreateAdjustment), nameof(Transaction.CreateCardPayment), nameof(Transaction.EditPending),
            nameof(Transaction.CreateDeposit), nameof(Transaction.CreateWithdrawal),
            nameof(Transaction.CreateTransferBetweenBoxes), nameof(Transaction.CreateBoxOpening), nameof(Transaction.EditPendingDeposit),
            nameof(Transaction.Confirm), nameof(Transaction.Cancel),
            nameof(Transaction.Reverse), nameof(Transaction.Describe),
            nameof(Transaction.Recategorize),
        ];
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var callers = new[] { "PFM.Application", "PFM.Infrastructure", "PFM.API" }
            .SelectMany(name => Assembly.Load(name).GetTypes())
            .SelectMany(type => type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all))
                .SelectMany(method => CalledMethods(method)
                    .Where(called => called.DeclaringType == typeof(Transaction) && mutators.Contains(called.Name))
                    .Select(called => (Source: SourceMember(type, method), called.Name))))
            .Distinct()
            .ToList();

        var outside = callers.Where(c => c.Source.Type != "PFM.Application.Transactions.TransactionService").ToList();
        Assert.True(outside.Count == 0,
            "Lançamento alterado fora do TransactionService:\n" + string.Join("\n", outside.Select(c => $"{c.Source.Type}.{c.Source.Member} → {c.Name}")));
        Assert.Contains(callers, c => c.Name == nameof(Transaction.CreateIncomeOrExpense)); // controle positivo
        Assert.Contains(callers, c => c.Name == nameof(Transaction.CreateCardPayment));
        Assert.Contains(callers, c => c.Name == nameof(Transaction.CreateDeposit));
    }

    private static IEnumerable<Call> FindAll(string assemblyName) =>
        Assembly.Load(assemblyName).GetTypes().SelectMany(FindForbiddenCalls).Distinct();

    /// <summary>O tipo e os aninhados (o código de um método async fica numa máquina de estado aninhada).</summary>
    private static IEnumerable<Type> WithNestedTypes(Type type) =>
        type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(WithNestedTypes).Prepend(type);

    private static IEnumerable<Call> FindForbiddenCalls(Type type)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var methods = type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all));
        foreach (var method in methods)
        {
            foreach (var called in CalledMethods(method))
            {
                if (ForbiddenMethods.Contains(called.Name)
                    && called.DeclaringType?.Namespace?.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) == true)
                {
                    var (owner, member) = SourceMember(type, method);
                    yield return new Call(owner, member, called.Name);
                }
            }
        }
    }

    /// <summary>
    /// Tipo e método como aparecem no código-fonte: o compilador põe o corpo de um método async em
    /// <c>Tipo+&lt;Metodo&gt;d__N.MoveNext</c> e uma lambda em <c>Tipo+&lt;&gt;c.&lt;Metodo&gt;b__N_M</c>
    /// (ou <c>Tipo+&lt;&gt;c__DisplayClass</c>).
    /// </summary>
    private static (string Type, string Member) SourceMember(Type type, MethodBase method)
    {
        var member = GeneratedFrom(type.Name) ?? GeneratedFrom(method.Name) ?? method.Name;
        while (type.DeclaringType is not null && type.Name.StartsWith('<'))
        {
            type = type.DeclaringType;
        }

        return (type.FullName!, member);

        static string? GeneratedFrom(string name) =>
            name.StartsWith('<') && name.IndexOf('>') > 1 ? name[1..name.IndexOf('>')] : null;
    }

    /// <summary>Métodos referenciados no IL (call, callvirt, newobj, ldftn...).</summary>
    private static IEnumerable<MethodBase> CalledMethods(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            yield break;
        }

        var typeArgs = method.DeclaringType?.IsGenericType == true ? method.DeclaringType.GetGenericArguments() : null;
        var methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;

        var position = 0;
        while (position < il.Length)
        {
            var opCode = ReadOpCode(il, ref position);
            if (opCode.OperandType == OperandType.InlineMethod)
            {
                var token = BitConverter.ToInt32(il, position);
                MethodBase? called = null;
                try
                {
                    called = method.Module.ResolveMethod(token, typeArgs, methodArgs);
                }
                catch (ArgumentException)
                {
                    // Token que não resolve neste contexto genérico: não é chamada a método do EF Core.
                }

                if (called is not null)
                {
                    yield return called;
                }
            }

            position += OperandSize(opCode, il, position);
        }
    }

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opCode => opCode.Value);

    private static OpCode ReadOpCode(byte[] il, ref int position)
    {
        short value = il[position++];
        if (value == 0xFE)
        {
            value = (short)(0xFE00 | il[position++]);
        }

        return OpCodesByValue[value];
    }

    private static int OperandSize(OpCode opCode, byte[] il, int position) => opCode.OperandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (BitConverter.ToInt32(il, position) * 4),
        _ => 4,
    };

    /// <summary>Exemplo do que é proibido, só para o controle positivo (nunca é executado).</summary>
    private static class CodeThatBypassesIsolation
    {
        public static async Task Bypass(DbContext context)
        {
            _ = context.Set<Category>().IgnoreQueryFilters().ToList();
            _ = context.Set<Category>().FromSqlRaw("SELECT * FROM Categories").ToList();
            await context.Set<Category>().ExecuteDeleteAsync();
        }

        public static Func<Task> Lambda(DbContext context) =>
            () => context.Database.ExecuteSqlRawAsync("DELETE FROM Categories");
    }
}
