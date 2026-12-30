using System;
using System.Linq;
using System.Threading.Tasks;
using ExpressionToCodeLib;
using Microsoft.CodeAnalysis;
using Xunit;

namespace ProgressOnderwijsUtils.Analyzers.Tests;

public sealed class RunsInRolledBackTransactionAnalyzerTest
{
    static async Task<int> CountDiagnostics(string members)
    {
        var source = $$"""
            using System;
            using System.Linq;

            namespace Progress.Business
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class RunsInRolledBackTransactionAttribute : Attribute { }

                public class PDbTransactionWriter : IDisposable
                {
                    public void CommitAndDispose() { }
                    public void Dispose() { }
                }

                static class Extensions
                {
                    public static Func<PDbTransactionWriter, int> ToIntReturningFunc(this Action<PDbTransactionWriter> action) => conn => { action(conn); return 0; };
                }

                static class C
                {
                    static PDbTransactionWriter StartTransaction() => new PDbTransactionWriter();
                    [RunsInRolledBackTransaction] static T RolledBack<T>(Func<PDbTransactionWriter, T> func) { using var trans = StartTransaction(); return func(trans); }
                    static T Committed<T>(Func<PDbTransactionWriter, T> func) { var trans = StartTransaction(); var result = func(trans); trans.CommitAndDispose(); return result; }

                    {{members}}
                }
            }
            """;
        var diagnostics = await DiagnosticHelper.GetDiagnostics(new RunsInRolledBackTransactionAnalyzer(), source);
        var compileErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("POU", StringComparison.Ordinal)).Select(d => d.ToString()).ToArray();
        Assert.Empty(compileErrors);
        return diagnostics.Count(d => d.Id == RunsInRolledBackTransactionAnalyzer.Rule.Id);
    }

    [Theory]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(test);")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, string, T> test) => RolledBack(conn => test(conn, \"session\"));")]
    [InlineData("[RunsInRolledBackTransaction] static void Test(Action<PDbTransactionWriter> test) => RolledBack(test.ToIntReturningFunc());")]
    [InlineData("[RunsInRolledBackTransaction] static int[] Test(Func<int, bool> predicate, Func<PDbTransactionWriter, int> test) => new[] { 1, 2, }.Where(predicate).Select(_ => RolledBack(test)).ToArray();")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { using var trans = StartTransaction(); return test(trans); }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { using (var trans = StartTransaction()) { return test(trans); } }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> first, Func<PDbTransactionWriter, T> second) { RolledBack(first); return RolledBack(second); }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { RolledBack(test); using var trans = StartTransaction(); return test(trans); }")]
    public async Task A_method_that_rightly_carries_the_mark_is_accepted(string code)
    {
        var count = await CountDiagnostics(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) => Committed(test);")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { var trans = StartTransaction(); var result = test(trans); trans.CommitAndDispose(); return result; }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { RolledBack(test); return Committed(test); }")]
    [InlineData("[RunsInRolledBackTransaction] static int Test() => 1;")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> first, Func<PDbTransactionWriter, T> second) { RolledBack(first); return Committed(second); }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(_ => Committed(test));")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { using var unused = StartTransaction(); return Committed(test); }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(Func<PDbTransactionWriter, T> test) { using var unused = StartTransaction(); return test(new PDbTransactionWriter()); }")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(PDbTransactionWriter conn, Func<PDbTransactionWriter, T> test) => RolledBack(_ => test(conn));")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(PDbTransactionWriter outer, Func<PDbTransactionWriter, T> test) { var trans = StartTransaction(); trans = outer; return test(trans); }")]
    [InlineData("[RunsInRolledBackTransaction] static PDbTransactionWriter Test(Action<PDbTransactionWriter> test) { var trans = StartTransaction(); test(trans); return trans; }")]
    [InlineData("[RunsInRolledBackTransaction] static Func<PDbTransactionWriter, T> Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(_ => test);")]
    [InlineData("[RunsInRolledBackTransaction] static Tuple<Func<PDbTransactionWriter, T>> Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(_ => new Tuple<Func<PDbTransactionWriter, T>>(test));")]
    [InlineData("[RunsInRolledBackTransaction] static Func<PDbTransactionWriter, T> Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(_ => new Func<PDbTransactionWriter, T>(conn => test(conn)));")]
    [InlineData("[RunsInRolledBackTransaction] static T Test<T>(PDbTransactionWriter outer, Func<PDbTransactionWriter, PDbTransactionWriter, T> test) { using var trans = StartTransaction(); return test(trans, outer); }")]
    public async Task A_method_that_wrongly_carries_the_mark_is_reported(string code)
    {
        var count = await CountDiagnostics(code);
        PAssert.That(() => count == 1);
    }

    [Fact]
    public async Task A_method_that_hands_its_function_only_to_marked_methods_must_carry_the_mark()
    {
        var count = await CountDiagnostics("static T Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(test);");
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static T Test<T>(Func<PDbTransactionWriter, T> test) => Committed(test);")]
    [InlineData("static T Test<T>(Func<PDbTransactionWriter, T> test) { RolledBack(test); return Committed(test); }")]
    [InlineData("static int Test() => RolledBack(conn => 1);")]
    [InlineData("static T Test<T>(Func<PDbTransactionWriter, T> first, Func<PDbTransactionWriter, T> second) { RolledBack(first); return Committed(second); }")]
    [InlineData("static T Test<T>(Func<PDbTransactionWriter, T> test) => RolledBack(_ => Committed(test));")]
    [InlineData("static int Test(Func<string, int> check) => RolledBack(conn => check(\"session\"));")]
    public async Task A_method_that_doesnt_only_run_its_function_in_a_rolled_back_transaction_needs_no_mark(string code)
    {
        var count = await CountDiagnostics(code);
        PAssert.That(() => count == 0);
    }
}
