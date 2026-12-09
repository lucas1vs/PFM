using System.Reflection;
using System.Reflection.Emit;
using Microsoft.EntityFrameworkCore;
using PFM.Domain.Categories;

namespace PFM.Tests.Architecture;

/// <summary>
/// A API e a Application não podem contornar o isolamento por usuário do AppDbContext:
/// nada de operações em lote (ExecuteUpdate/ExecuteDelete, que não passam pela proteção de dono do SaveChanges),
/// SQL cru (FromSql/ExecuteSql/SqlQuery) nem IgnoreQueryFilters.
/// <para>
/// O teste lê o IL de todos os métodos dos dois assemblies (inclusive lambdas e máquinas de estado de async)
/// e procura chamadas a esses métodos do EF Core. A Infrastructure fica de fora: o AppUserManager usa
/// ExecuteUpdate de propósito (contagem atômica de tentativas), e o AppDbContext usa IgnoreQueryFilters
/// só em operação de sistema.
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

    public static TheoryData<string> Assemblies => new() { "PFM.API", "PFM.Application" };

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void ApiEApplication_NaoUsamLoteSqlCruNemIgnoreQueryFilters(string assemblyName)
    {
        var assembly = Assembly.Load(assemblyName);

        var violations = assembly.GetTypes().SelectMany(FindForbiddenCalls).ToList();

        Assert.True(violations.Count == 0, "Chamadas proibidas:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void Verificador_EncontraAsChamadasProibidas()
    {
        // Controle positivo: sem isto, um verificador quebrado passaria sempre.
        var violations = WithNestedTypes(typeof(CodeThatBypassesIsolation)).SelectMany(FindForbiddenCalls).ToList();

        Assert.Contains(violations, v => v.Contains("IgnoreQueryFilters", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("ExecuteDeleteAsync", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("FromSqlRaw", StringComparison.Ordinal));
    }

    /// <summary>O tipo e os aninhados (o código de um método async fica numa máquina de estado aninhada).</summary>
    private static IEnumerable<Type> WithNestedTypes(Type type) =>
        type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).SelectMany(WithNestedTypes).Prepend(type);

    private static IEnumerable<string> FindForbiddenCalls(Type type)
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
                    yield return $"{type.FullName}.{method.Name} → {called.DeclaringType.Name}.{called.Name}";
                }
            }
        }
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
    }
}
