using System;
using System.Linq;
using System.Threading.Tasks;
using ExpressionToCodeLib;
using Microsoft.CodeAnalysis;
using Xunit;

namespace ProgressOnderwijsUtils.Analyzers.Tests;

public sealed class UnmarkedTransactionErrorAnalyzerTest
{
    static async Task<int> CountErrors(string statements)
        => (await DiagnosticIds(statements)).Count(id => id == UnmarkedTransactionErrorAnalyzer.Rule.Id);

    static async Task<string[]> DiagnosticIds(string statements)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using ProgressOnderwijsUtils.Collections;

            namespace Progress.Business
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class RunsInRolledBackTransactionAttribute : Attribute { }

                public class PDbReader { }

                public class PDbTransactionWriter
                {
                    public void MarkTransactionAsFailed() { }
                    public static implicit operator PDbReader(PDbTransactionWriter conn) => new PDbReader();
                }

                static class C
                {
                    static T Session<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    [RunsInRolledBackTransaction] static T RolledBackSession<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static Maybe<int, string> Write(PDbTransactionWriter conn) => Maybe.Ok(1);
                    static Task<Maybe<int, string>> WriteAsync(PDbTransactionWriter conn) => Task.FromResult(Write(conn));
                    static Maybe<int, Unit> WriteUnit(PDbTransactionWriter conn) => Maybe.Ok(1).AsMaybeWithoutError<Unit>();
                    static Maybe<int, string> Read(PDbReader conn) => Maybe.Ok(1);
                    static T ExecuteInTransaction<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static T WithWriter<T>(PDbTransactionWriter conn, Func<PDbTransactionWriter, T> func) => func(conn);
                    [RunsInRolledBackTransaction] static T RunExperimentInRollbackedTransaction<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static Maybe<TOk, TErr> MarkTransactionAsFailedWhenError<TOk, TErr>(this Maybe<TOk, TErr> maybe, PDbTransactionWriter conn) => maybe;
                    static Maybe<TOk, TErr> CommitDespiteError<TOk, TErr>(this Maybe<TOk, TErr> maybe, PDbTransactionWriter conn, string reason) => maybe;
                    static void Log(string message) { }
                    [System.Diagnostics.CodeAnalysis.DoesNotReturn] static void Fail(string message) => throw new Exception(message);
                    static string lastError;

                    {{statements}}
                }
            }
            """;
        var diagnostics = await DiagnosticHelper.GetDiagnostics(new UnmarkedTransactionErrorAnalyzer(), source);
        var compileErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("POU", StringComparison.Ordinal)).Select(d => d.ToString()).ToArray();
        Assert.Empty(compileErrors);
        return diagnostics.Select(d => d.Id).Where(id => id.StartsWith("POU", StringComparison.Ordinal)).ToArray();
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).If(_ => { }, e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfOk(_ => { });")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => \"\", e => e);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenErrorTry(e => Maybe.Ok(1).AsMaybeWithoutError<string>());")]
    [InlineData("static int Test() => Session(conn => Write(conn).Extract(o => o, e => 0));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { _ = Write(conn); }")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => Write(conn).IsOk();")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Log(Write(conn).AssertError());")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { Log(r.AssertError()); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Write(conn); result.IfError(e => Log(e)); }")]
    [InlineData("static async Task Test(PDbTransactionWriter conn) { (await WriteAsync(conn)).IfError(e => Log(e)); }")]
    [InlineData("static Task Test(PDbTransactionWriter conn) => WriteAsync(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).If(_ => conn.MarkTransactionAsFailed(), e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfOk(_ => conn.MarkTransactionAsFailed());")]
    [InlineData("static void Test(PDbTransactionWriter conn, bool other) => Write(conn).IfError(e => { if (other) { conn.MarkTransactionAsFailed(); } Log(e); });")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => { Action later = () => conn.MarkTransactionAsFailed(); Log(e); });")]
    [InlineData("static void Test(PDbTransactionWriter conn, bool ignore) => Write(conn).IfError(e => { if (ignore) { return; } conn.MarkTransactionAsFailed(); });")]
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
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => { Write(conn).AssertOk(); return Read(conn); }).IfError(e => Log(e));")]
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
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => Write(conn).MarkTransactionAsFailedWhenError(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => WriteUnit(conn).IfError(conn.MarkTransactionAsFailed);")]
    [InlineData("static void Test(PDbTransactionWriter conn, bool other) => Write(conn).IfError(e => { conn.MarkTransactionAsFailed(); if (other) { return; } Log(e); });")]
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
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { return Maybe.Error(r.AssertError()); } return r; }")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Write(conn).Extract(o => o, e => throw new Exception(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => Fail(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { Fail(e); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(Fail);")]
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
    [InlineData("static string[] Test(PDbTransactionWriter conn, bool many) => Write(conn).Extract(_ => new string[0], e => many ? new[] { e, e, } : new[] { e, });")]
    [InlineData("static string Test(PDbTransactionWriter conn) => WithWriter(conn, c => Write(c).ErrorOrNull());")]
    public async Task Returning_the_error_itself_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => lastError = Write(conn).ErrorOrNull();")]
    [InlineData("static int Test(PDbTransactionWriter conn) { if (Write(conn).ErrorOrNull() is { } error) { return error.Length; } return 0; }")]
    [InlineData("static int Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var error)) { return error.Length; } return 0; }")]
    [InlineData("static string[] Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => new string[0], e => new string[0]);")]
    [InlineData("static string[] Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => new string[0], e => { Log(e); return new string[0]; });")]
    [InlineData("static string[] Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => new string[0], e => e == \"ignored\" ? new string[0] : new[] { e, });")]
    [InlineData("static string[] Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => new string[0], e => e switch { \"ignored\" => new string[0], _ => new[] { e, }, });")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).WhenOk(_ => \"value\").TryGet(out var ok, out var error) ? ok : \"\";")]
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
    [InlineData("static int Test() => RolledBackSession(conn => Write(conn).Extract(o => o, e => 0));")]
    [InlineData("static int Test() => RolledBackSession(conn => Write(conn).AssertError().Length);")]
    public async Task Errors_without_a_write_in_the_current_transaction_are_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static string Test() => ExecuteInTransaction(conn => Write(conn).ErrorOrNull());")]
    [InlineData("static string[] Test() => ExecuteInTransaction(conn => Write(conn).Extract(_ => new string[0], e => new[] { e, }));")]
    [InlineData("static (int, string) Test() => ExecuteInTransaction(conn => (1, Write(conn).ErrorOrNull()));")]
    [InlineData("static string Test() => Session(conn => Write(conn).ErrorOrNull());")]
    public async Task Returning_the_error_itself_to_a_transaction_runner_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\");")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\").WhenOk(o => o + 1);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn).CommitDespiteError(conn, \"reason\"); return r; }")]
    [InlineData("static Maybe<int, string> Test() => ExecuteInTransaction(conn => Write(conn).CommitDespiteError(conn, \"reason\"));")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn).CommitDespiteError(conn, \"reason\"); return r.WhenOk(o => o + 1); }")]
    [InlineData("static Maybe<int, string> Test() => ExecuteInTransaction(conn => { var r = Write(conn).CommitDespiteError(conn, \"reason\"); return r; });")]
    public async Task Committing_despite_an_error_that_is_returned_is_reported(string code)
    {
        var ids = (await DiagnosticIds(code)).JoinStrings(", ");
        PAssert.That(() => ids == "POU1006");
    }

    [Fact]
    public async Task Committing_despite_an_error_that_a_later_step_turns_into_ok_is_accepted()
    {
        var ids = (await DiagnosticIds("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\").WhenErrorTry(e => Maybe.Ok(1).AsMaybeWithoutError<string>());")).JoinStrings(", ");
        PAssert.That(() => ids == "");
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Write(conn); }")]
    [InlineData("static async Task Test(PDbTransactionWriter conn) { var result = await WriteAsync(conn); }")]
    public async Task A_written_maybe_in_a_local_that_is_never_read_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Read(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var failed = Write(conn).IsError(); if (failed) { conn.MarkTransactionAsFailed(); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var error = Write(conn).ErrorOrNull(); if (error != null) { throw new Exception(error); } }")]
    public async Task An_error_dealt_with_where_it_is_used_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn, bool other) { if (Write(conn).IsError()) { Log(\"fout\"); } if (other) { conn.MarkTransactionAsFailed(); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn, bool other) { var ok = Write(conn).IsOk(); Log(ok.ToString()); if (other) { throw new Exception(); } }")]
    public async Task A_mark_unrelated_to_the_inspected_error_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }
}
