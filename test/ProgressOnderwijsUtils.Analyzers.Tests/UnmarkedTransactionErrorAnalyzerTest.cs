using System.Linq;
using System.Threading.Tasks;
using ExpressionToCodeLib;
using Microsoft.CodeAnalysis;
using Xunit;

namespace ProgressOnderwijsUtils.Analyzers.Tests;

public sealed class UnmarkedTransactionErrorAnalyzerTest
{
    static async Task<int> CountErrors(string statements)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using ProgressOnderwijsUtils.Collections;

            namespace Progress.Business
            {
                public class PDbReader { }

                public class PDbTransactionWriter
                {
                    public void MarkTransactionAsFailed() { }
                    public static implicit operator PDbReader(PDbTransactionWriter conn) => new PDbReader();
                }

                static class C
                {
                    static Maybe<int, string> Write(PDbTransactionWriter conn) => Maybe.Ok(1);
                    static Task<Maybe<int, string>> WriteAsync(PDbTransactionWriter conn) => Task.FromResult(Write(conn));
                    static Maybe<int, string> Read(PDbReader conn) => Maybe.Ok(1);
                    static T ExecuteInTransaction<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static T RunExperimentInRollbackedTransaction<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static Maybe<TOk, TErr> MarkTransactionAsFailedWhenError<TOk, TErr>(this Maybe<TOk, TErr> maybe, PDbTransactionWriter conn) => maybe;
                    static Maybe<TOk, TErr> CommitDespiteError<TOk, TErr>(this Maybe<TOk, TErr> maybe, PDbTransactionWriter conn, string reason) => maybe;
                    static void Log(string message) { }
                    static string lastError;

                    {{statements}}
                }
            }
            """;
        var diagnostics = await DiagnosticHelper.GetDiagnostics(new UnmarkedTransactionErrorAnalyzer(), source);
        var compileErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).ToArray();
        Assert.Empty(compileErrors);
        return diagnostics.Count(d => d.Id == UnmarkedTransactionErrorAnalyzer.Rule.Id);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).If(_ => { }, e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfOk(_ => { });")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => \"\", e => e);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenErrorTry(e => Maybe.Ok(1).AsMaybeWithoutError<string>());")]
    [InlineData("static void Test(PDbTransactionWriter conn) { _ = Write(conn); }")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => Write(conn).IsOk();")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Write(conn); result.IfError(e => Log(e)); }")]
    [InlineData("static async Task Test(PDbTransactionWriter conn) { (await WriteAsync(conn)).IfError(e => Log(e)); }")]
    [InlineData("static Task Test(PDbTransactionWriter conn) => WriteAsync(conn).IfError(e => Log(e));")]
    public async Task Consuming_the_error_of_a_write_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => (from a in Read(conn) from b in Write(conn) select b).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).MarkTransactionAsFailedWhenError(conn).WhenOkTry(_ => Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test() => ExecuteInTransaction(conn => { Write(conn).IfError(e => Log(e)); return 1; });")]
    public async Task A_write_anywhere_after_the_last_mark_in_the_chain_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).MarkTransactionAsFailedWhenError(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\").IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => { conn.MarkTransactionAsFailed(); Log(e); });")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).WhenError(e => { conn.MarkTransactionAsFailed(); return e; }).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); r.IfError(_ => conn.MarkTransactionAsFailed()); r.IfOk(_ => { }); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { conn.MarkTransactionAsFailed(); Log(e); } }")]
    public async Task Marking_or_deliberately_committing_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenOk(o => o + 1);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); r.IfOk(_ => { }); return r; }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { if (!Write(conn).TryGet(out var ok, out var e)) { return Maybe.Error(e); } return Maybe.Ok(ok); }")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Write(conn).AssertOk();")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Write(conn).Extract(o => o, e => throw new Exception(e));")]
    public async Task Returning_or_throwing_the_error_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull();")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull()?.Trim();")]
    [InlineData("static IEnumerable<string> Test(PDbTransactionWriter conn) { yield return Write(conn).ErrorOrNull(); }")]
    [InlineData("static IEnumerable<string> Test(PDbTransactionWriter conn) { if (Write(conn).ErrorOrNull() is { } error) { yield return error; } }")]
    [InlineData("static IEnumerable<string> Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { yield return r.AssertError(); } }")]
    [InlineData("static string[] Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => new string[0], e => new[] { e, });")]
    public async Task Returning_the_error_itself_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => lastError = Write(conn).ErrorOrNull();")]
    [InlineData("static int Test(PDbTransactionWriter conn) { if (Write(conn).ErrorOrNull() is { } error) { return error.Length; } return 0; }")]
    [InlineData("static int Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var error)) { return error.Length; } return 0; }")]
    public async Task Turning_the_error_into_something_else_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).IfError(e => Log(e));")]
    [InlineData("static void Test() => ExecuteInTransaction(conn => Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test() { _ = ExecuteInTransaction(conn => Write(conn)); }")]
    [InlineData("static int Test() => RunExperimentInRollbackedTransaction(conn => Write(conn).Extract(o => o, e => 0));")]
    public async Task Errors_without_a_write_in_the_current_transaction_are_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }
}
