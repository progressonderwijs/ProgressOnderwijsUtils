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
        => (await ReportedDiagnostics(statements)).Select(d => d.Id).ToArray();

    static async Task<Diagnostic[]> ReportedDiagnostics(string statements)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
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

                public sealed class Problem : ICanBeInErrorState
                {
                    public bool IsError() => true;
                }

                public sealed class Confirmation : ICanBeInErrorState
                {
                    public Maybe<int, string> Content;
                    public Maybe<int, string> ContentProperty => Content;
                    public bool IsError() => Content.IsError();
                    public static implicit operator Confirmation(Maybe<int, string> content) => new Confirmation { Content = content, };
                }

                static class C
                {
                    static T Session<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    [RunsInRolledBackTransaction] static T RolledBackSession<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static Maybe<int, string> Write(PDbTransactionWriter conn) => Maybe.Ok(1);
                    static Task<Maybe<int, string>> WriteAsync(PDbTransactionWriter conn) => Task.FromResult(Write(conn));
                    static Maybe<int, Problem> WriteWithProblem(PDbTransactionWriter conn) => Maybe.Ok(1);
                    static IEnumerable<Problem> Hook(PDbTransactionWriter conn) => new Problem[0];
                    static Confirmation Confirm(PDbTransactionWriter conn) => Write(conn);
                    static Maybe<int, string> Read(PDbReader conn) => Maybe.Ok(1);
                    static T ExecuteInTransaction<T>(Func<PDbTransactionWriter, T> func) => func(new PDbTransactionWriter());
                    static T WithWriter<T>(PDbTransactionWriter conn, Func<PDbTransactionWriter, T> func) => func(conn);
                    static Maybe<TOk, TErr> MarkTransactionAsFailedWhenError<TOk, TErr>(this Maybe<TOk, TErr> maybe, PDbTransactionWriter conn) => maybe;
                    static Problem MarkTransactionAsFailedWhenError(this Problem problem, PDbTransactionWriter conn) => problem;
                    static Maybe<TOk, TErr> CommitDespiteError<TOk, TErr>(this Maybe<TOk, TErr> maybe, PDbTransactionWriter conn, string reason) => maybe;
                    static Maybe<int, string> PassOn(Maybe<int, string> maybe) => maybe;
                    static Func<T> F<T>(Func<T> f) => f;
                    static Func<int> Later<T>(Func<T> f) => () => 1;
                    static Problem ToProblem(this string error) => new Problem();
                    static void Log(string message) { }
                    [System.Diagnostics.CodeAnalysis.DoesNotReturn] static void Fail(string message) => throw new Exception(message);
                    static string lastError;
                    static Maybe<int, string> lastResult;

                    {{statements}}
                }
            }
            """;
        var diagnostics = await DiagnosticHelper.GetDiagnostics(new UnmarkedTransactionErrorAnalyzer(), source);
        var analyzerFailures = diagnostics.Where(d => d.Id == "AD0001").Select(d => d.ToString()).ToArray();
        Assert.Empty(analyzerFailures);
        var compileErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("POU", StringComparison.Ordinal)).Select(d => d.ToString()).ToArray();
        Assert.Empty(compileErrors);
        return diagnostics.Where(d => d.Id.StartsWith("POU", StringComparison.Ordinal)).ToArray();
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).If(_ => { }, e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfOk(_ => { });")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => \"\", e => e);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenErrorTry(e => Maybe.Ok(1).AsMaybeWithoutError<string>());")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).Extract(o => Maybe.Ok(o).AsMaybeWithoutError<string>(), e => Maybe.Ok(0));")]
    [InlineData("static int Test() => Session(conn => Write(conn).Extract(o => o, e => 0));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { _ = Write(conn); }")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => Write(conn).IsOk();")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Log(Write(conn).AssertError());")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull();")]
    [InlineData("static void Test(PDbTransactionWriter conn) => lastError = Write(conn).ErrorOrNull();")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Write(conn); result.IfError(e => Log(e)); }")]
    [InlineData("static async Task Test(PDbTransactionWriter conn) { (await WriteAsync(conn)).IfError(e => Log(e)); }")]
    [InlineData("static Task Test(PDbTransactionWriter conn) => WriteAsync(conn).IfError(e => Log(e));")]
    [InlineData("static void Test() => ExecuteInTransaction(conn => { Write(conn).IfError(e => Log(e)); return 1; });")]
    [InlineData("static string Test(PDbTransactionWriter conn) => WithWriter(conn, c => Write(c).ErrorOrNull());")]
    [InlineData("static string Test() => ExecuteInTransaction(conn => Write(conn).ErrorOrNull());")]
    public async Task Consuming_the_error_of_a_write_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => { conn.MarkTransactionAsFailed(); Log(e); });")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(e => Fail(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).IfError(Fail);")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Write(conn).Extract(o => o, e => throw new Exception(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { conn.MarkTransactionAsFailed(); Log(e); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { Fail(e); } }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenError(e => { conn.MarkTransactionAsFailed(); return e; }).Extract(o => Maybe.Ok(o), e => Maybe.Ok(0));")]
    [InlineData("static string[] Test(PDbTransactionWriter conn) => Write(conn).Extract(_ => new string[0], e => new[] { e, });")]
    public async Task What_follows_the_consuming_use_makes_no_difference(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) { var (_, _, error) = Write(conn); Log(error); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn) is var r) { Log(\"x\"); } }")]
    [InlineData("static object Test(PDbTransactionWriter conn) => Write(conn);")]
    [InlineData("static (int, Maybe<int, string>) Test(PDbTransactionWriter conn) => (1, Write(conn));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { lastResult = Write(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn, out Maybe<int, string> result) { result = Write(conn); }")]
    [InlineData("static string Describe(this Maybe<int, string> m) => \"\"; static string Test(PDbTransactionWriter conn) => Write(conn).Describe();")]
    [InlineData("static void Handle(Maybe<int, string> m) { } static void Test(PDbTransactionWriter conn) => Handle(Write(conn));")]
    [InlineData("static Func<Maybe<int, string>> Test(PDbTransactionWriter conn) { Func<Maybe<int, string>> later = () => Write(conn); return later; }")]
    [InlineData("static int Test(PDbTransactionWriter conn) => new[] { 1, 2, }.Select(i => Write(conn)).Count();")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => Hook(conn).Any();")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull() != null;")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull()?.IsError() ?? false;")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => Confirm(conn).IsError();")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); new[] { 1, }.Select(_ => r).ToArray(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { new[] { 1, }.Select(_ => Write(conn)).ToArray(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(PDbTransactionWriter c) { Write(c).IfError(e => Log(e)); return Maybe.Ok(1); } Next(conn).AssertOk(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn); new[] { 1, }.Select(Next).ToArray(); }")]
    [InlineData("static int Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn); return new[] { 1, }.Select(Next).Count(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Write(conn)); void Handle(Maybe<int, string> result) { result = Maybe.Ok(0); } }")]
    [InlineData("static bool Test(PDbTransactionWriter conn) { var r = Write(conn); Log(nameof(r)); return r.IsError(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn); Read(conn).WhenOkTry(Next).IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) { Write(conn).AssertOk(); return Read(conn); } Read(conn).WhenOkTry(Next).IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Confirm(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { WriteAsync(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Hook(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull();")]
    [InlineData("static void Test(PDbTransactionWriter conn) => F(() => Write(conn))().IfError(e => Log(e));")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Later(() => Write(conn))();")]
    [InlineData("static Func<Maybe<int, string>> Test(PDbTransactionWriter conn) => F(() => Write(conn));")]
    [InlineData("static bool Test(PDbTransactionWriter conn) { var r = Write(conn); return r.IsError(); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { if (Write(conn).IsError()) { return Maybe.Error(\"x\"); } return Maybe.Ok(1); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { if (!Write(conn).TryGet(out var ok, out var e)) { return Maybe.Error(\"other\"); } return Maybe.Ok(ok); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { if (!Write(conn).TryGet(out var ok, out _)) { return Maybe.Error(\"other\"); } return Maybe.Ok(ok); }")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).IsError(out var e) ? e : null;")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { var copy = e; Log(\"x\"); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { string e; if (Write(conn).IsError(out e)) { Log(\"x\"); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { Maybe.Error(e).AsMaybeWithoutValue<int>().IfError(x => Log(x)); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (WriteWithProblem(conn).ErrorOrNull() is { } problem) { Log(problem.ToString()); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { if (WriteWithProblem(conn).ErrorOrNull() is { } problem) { Log(\"x\"); } }")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull() is not null;")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull() is { };")]
    [InlineData("static int? Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull()?.ToString()?.Length;")]
    [InlineData("static int? Test(PDbTransactionWriter conn) => Confirm(conn)?.Content.ErrorOrNull()?.Length;")]
    public async Task Every_use_that_neither_marks_nor_passes_on_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> r; r = Write(conn); r.IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); var copy = r; copy.IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn, bool other) { var r = Read(conn); if (other) { r = Write(conn); } r.IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> F() => Write(conn); F().IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var all = new[] { Write(conn), Write(conn), }; foreach (var r in all) { r.IfError(e => Log(e)); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var all = new[] { Write(conn), Write(conn), }; all[0].IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { foreach (var problem in Hook(conn)) { Log(problem.ToString()); } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) => PassOn(Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Write(conn)); void Handle(Maybe<int, string> result) => result.IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Read(conn)); Handle(Write(conn)); void Handle(Maybe<int, string> result) => result.IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Write(conn)); void Handle(Maybe<int, string> result) { } }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Write(conn)); void Handle<T>(T result) where T : ICanBeInErrorState => Log(result.IsError().ToString()); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).ToMaybeAdd().WhenOkTryAdd(_ => Read(conn)).ToMaybe().IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).ToMaybeAdd().WhenOkTryAdd(_ => Write(conn)).ToMaybe().IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var problem = Write(conn).ErrorOrNull()?.ToProblem(); Log(problem.ToString()); }")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull()?.ToProblem().ToString();")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull()?.Trim();")]
    [InlineData("static void Test(PDbTransactionWriter conn, Func<PDbTransactionWriter, Maybe<int, string>> write) => write(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Confirm(conn).Content.IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Confirm(conn).ContentProperty.IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn, int n) => (n switch { 1 => Write(conn), _ => Read(conn), }).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var problem = WriteWithProblem(conn).ErrorOrNull(); if (problem != null) { Log(\"x\"); } }")]
    public async Task A_write_is_followed_through_locals_collections_and_calls_that_pass_it_on(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { Log(r.AssertError()); } }", 2)]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { Log(\"x\"); } if (r.IsOk()) { Log(\"y\"); } }", 2)]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { Log(\"x\"); } r.IfError(e => Log(e)); }", 2)]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); r.IfError(_ => conn.MarkTransactionAsFailed()); r.IfOk(_ => { }); }", 2)]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); r.IfOk(_ => { }); return r; }", 1)]
    public async Task Each_consuming_use_of_a_local_is_reported(string code, int expected)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == expected);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => (from a in Read(conn) from b in Write(conn) select b).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).MarkTransactionAsFailedWhenError(conn).WhenOkTry(_ => Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => { Write(conn).AssertOk(); return Read(conn); }).IfError(e => Log(e));")]
    public async Task A_write_anywhere_after_the_last_mark_in_the_chain_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).MarkTransactionAsFailedWhenError(conn).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\").IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn).MarkTransactionAsFailedWhenError(conn); if (r.IsError()) { Log(r.AssertError()); } r.IfOk(_ => { }); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); r.MarkTransactionAsFailedWhenError(conn).IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => Write(conn).MarkTransactionAsFailedWhenError(conn)).IfError(e => Log(e));")]
    [InlineData("static string Test(PDbTransactionWriter conn) => Write(conn).MarkTransactionAsFailedWhenError(conn).ErrorOrNull();")]
    [InlineData("static void Test(PDbTransactionWriter conn, int n) => (n switch { 1 => Write(conn).MarkTransactionAsFailedWhenError(conn), _ => Write(conn).MarkTransactionAsFailedWhenError(conn), }).IfError(e => Log(e));")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull()?.MarkTransactionAsFailedWhenError(conn) != null;")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Write(conn).AssertOk();")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Write(conn)); void Handle(Maybe<int, string> result) => result.MarkTransactionAsFailedWhenError(conn).IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Handle(Read(conn)); void Handle(Maybe<int, string> result) => result.IfError(e => Log(e)); }")]
    public async Task Marking_deliberately_committing_or_asserting_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenOk(o => o + 1);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).WhenError(e => e + \"!\");")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); var copy = r; return copy; }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn, bool other) => other ? Write(conn) : Read(conn);")]
    [InlineData("static async Task<Maybe<int, string>> Test(PDbTransactionWriter conn) => await WriteAsync(conn).ConfigureAwait(false);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => PassOn(Write(conn));")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { Maybe<int, string> F() => Write(conn); return F(); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Confirm(conn).Content;")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn).MarkTransactionAsFailedWhenError(conn); new[] { 1, }.Select(Next).ToArray(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { new[] { 1, }.Select(_ => Write(conn).MarkTransactionAsFailedWhenError(conn)).ToArray(); }")]
    [InlineData("static void Test() { Maybe<int, string> Next(PDbTransactionWriter c) => Write(c); ExecuteInTransaction(Next).IfError(e => Log(e)); }")]
    [InlineData("static Maybe<int, string>[] Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn); return new[] { 1, }.Select(Next).ToArray(); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Read(conn); new[] { 1, }.Select(Next).ToArray(); }")]
    [InlineData("static Maybe<int, string> Test() => ExecuteInTransaction(Write);")]
    [InlineData("static IEnumerable<Problem> Test() => RolledBackSession(Hook);")]
    [InlineData("static IEnumerable<Problem> Test(PDbTransactionWriter conn) => WithWriter(conn, Hook);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn); return Read(conn).WhenOkTry(Next); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Write(conn).MarkTransactionAsFailedWhenError(conn); Read(conn).WhenOkTry(Next).IfError(e => Log(e)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { Maybe<int, string> Next(int value) => Read(conn); Read(conn).WhenOkTry(Next).IfError(e => Log(e)); }")]
    [InlineData("static T Test<T>(Func<PDbTransactionWriter, T> write) where T : ICanBeInErrorState => ExecuteInTransaction(conn => write(conn));")]
    [InlineData("static Task<T> Test<T>(Func<PDbTransactionWriter, Task<T>> write) where T : ICanBeInErrorState => ExecuteInTransaction(conn => write(conn));")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { string e; if (Write(conn).IsError(out e)) { return Maybe.Error(e); } return Maybe.Ok(1); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { string e; int ok; if (!Write(conn).TryGet(out ok, out e)) { return Maybe.Error(e); } return Maybe.Ok(ok); }")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) { Problem problem; problem = WriteWithProblem(conn).ErrorOrNull(); return problem; }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { WriteWithProblem(conn).ErrorOrNull().MarkTransactionAsFailedWhenError(conn); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => F(() => { if (conn == null) { return Maybe.Ok(1); } return Write(conn); })();")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => from a in Read(conn) from b in F(() => Write(conn))() select b;")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { return r; } return Maybe.Ok(1); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); if (!r.IsOk()) { return r; } return Maybe.Ok(r.AssertOk()); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError()) { Log(\"x\"); } r.MarkTransactionAsFailedWhenError(conn).IfError(e => Log(e)); }")]
    [InlineData("static Confirmation Test(PDbTransactionWriter conn) { var c = Confirm(conn); if (c.IsError()) { return c; } return null; }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { if (!Write(conn).TryGet(out var ok, out var e)) { return Maybe.Error(e); } return Maybe.Ok(ok); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn); if (r.IsError(out var e)) { return Maybe.Error(e); } return Maybe.Ok(1); }")]
    [InlineData("static Maybe<int, Problem> Test(PDbTransactionWriter conn) { if (!WriteWithProblem(conn).TryGet(out var ok, out var problem)) { return Maybe.Error(problem); } return Maybe.Ok(ok); }")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) => WriteWithProblem(conn).TryGet(out _, out var problem) ? null : problem;")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) => Write(conn).IsError(out var e) ? e.ToProblem() : null;")]
    [InlineData("static Maybe<int, object> Test(PDbTransactionWriter conn) { if (Write(conn).IsError(out var e)) { return Maybe.Error<object>(e); } return Maybe.Ok(1); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { return Same(Write(conn)); Maybe<int, string> Same(Maybe<int, string> result) => result; }")]
    [InlineData("static Maybe<(int, int), string> Test(PDbTransactionWriter conn) => Write(conn).ToMaybeAdd().WhenOkTryAdd(_ => Write(conn)).ToMaybe();")]
    [InlineData("static Task<Maybe<(int, int), string>> Test(PDbTransactionWriter conn) => WriteAsync(conn).ToMaybeAdd().WhenOkTryAdd(_ => Write(conn)).ToMaybe();")]
    [InlineData("static Func<PDbTransactionWriter, Maybe<int, string>> Test() => conn => Write(conn);")]
    [InlineData("static Func<PDbTransactionWriter, Maybe<int, string>> Test() { Func<PDbTransactionWriter, Maybe<int, string>> later = conn => Write(conn); return later; }")]
    public async Task Returning_the_maybe_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static Problem Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull();")]
    [InlineData("static IEnumerable<Problem> Test(PDbTransactionWriter conn) { yield return WriteWithProblem(conn).ErrorOrNull(); }")]
    [InlineData("static IEnumerable<Problem> Test(PDbTransactionWriter conn) { foreach (var problem in Hook(conn)) { yield return problem; } }")]
    [InlineData("static IEnumerable<Problem> Test(PDbTransactionWriter conn) => Hook(conn).Concat(Hook(conn)).ToArray();")]
    [InlineData("static Problem[] Test(PDbTransactionWriter conn) => [WriteWithProblem(conn).ErrorOrNull(), .. Hook(conn),];")]
    [InlineData("static IEnumerable<Problem> Test(PDbTransactionWriter conn) { if (WriteWithProblem(conn).ErrorOrNull() is { } problem) { yield return problem; yield break; } }")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) => WriteWithProblem(conn).ErrorOrNull() is { } problem ? problem : null;")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) { if (WriteWithProblem(conn).ErrorOrNull() is not { } problem) { return null; } return problem; }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn) is var result ? result : Read(conn);")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull()?.ToProblem();")]
    [InlineData("static Problem Test(PDbTransactionWriter conn) => Write(conn).ErrorOrNull()?.Trim()?.ToProblem();")]
    [InlineData("static IEnumerable<Problem> Test(PDbTransactionWriter conn) { yield return Write(conn).ErrorOrNull()?.ToProblem(); }")]
    [InlineData("static Confirmation Test(PDbTransactionWriter conn) => Write(conn);")]
    [InlineData("static Confirmation Test(PDbTransactionWriter conn) => new Confirmation { Content = Read(conn), };")]
    [InlineData("static ICanBeInErrorState Test(PDbTransactionWriter conn) => Write(conn);")]
    [InlineData("static Maybe<int, string>[] Test(PDbTransactionWriter conn) => new[] { Write(conn), Write(conn), };")]
    [InlineData("static IEnumerable<Maybe<int, string>> Test(PDbTransactionWriter conn) => new[] { 1, 2, }.Select(i => Write(conn));")]
    [InlineData("static Maybe<int[], string[]> Test(PDbTransactionWriter conn) => new[] { 1, 2, }.Select(i => Write(conn)).WhenAllOk();")]
    public async Task Passing_the_error_on_in_another_carrier_is_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).IfError(e => Log(e));")]
    [InlineData("static void Test() => ExecuteInTransaction(conn => Write(conn)).IfError(e => Log(e));")]
    [InlineData("static void Test() { _ = ExecuteInTransaction(conn => Write(conn)); }")]
    [InlineData("static Problem Test() => ExecuteInTransaction(conn => WriteWithProblem(conn).ErrorOrNull());")]
    [InlineData("static int Test() => RolledBackSession(conn => Write(conn).Extract(o => o, e => 0));")]
    [InlineData("static int Test() => RolledBackSession(conn => Write(conn).AssertError().Length);")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Read(conn); }")]
    public async Task Errors_without_a_write_in_the_current_transaction_are_accepted(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 0);
    }

    [Theory]
    [InlineData("static Problem[] Test() => ExecuteInTransaction(conn => Hook(conn).ToArray());")]
    [InlineData("static IEnumerable<Problem> Test() => Session(conn => Hook(conn));")]
    [InlineData("static IEnumerable<Problem> Test() => ExecuteInTransaction(Hook);")]
    [InlineData("static IEnumerable<Problem> Test() => Session(Hook);")]
    [InlineData("static Maybe<int, string>[] Test() => ExecuteInTransaction(conn => new[] { Write(conn), });")]
    public async Task Returning_the_error_in_a_collection_to_a_transaction_runner_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\");")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\").WhenOk(o => o + 1);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn).CommitDespiteError(conn, \"reason\"); return r; }")]
    [InlineData("static Task<Maybe<int, string>> Test(PDbTransactionWriter conn) => Task.FromResult(Write(conn).CommitDespiteError(conn, \"reason\"));")]
    [InlineData("static async Task<Maybe<int, string>> Test(PDbTransactionWriter conn) { return await Task.FromResult(Write(conn).CommitDespiteError(conn, \"reason\")).ConfigureAwait(false); }")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => Write(conn).CommitDespiteError(conn, \"reason\"));")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn, bool flag) => flag ? Write(conn).CommitDespiteError(conn, \"reason\") : Read(conn);")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn, bool flag) => flag switch { true => Write(conn).CommitDespiteError(conn, \"reason\"), _ => Read(conn), };")]
    [InlineData("static Maybe<int, string> Test() => ExecuteInTransaction(conn => Write(conn).CommitDespiteError(conn, \"reason\"));")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) { var r = Write(conn).CommitDespiteError(conn, \"reason\"); return r.WhenOk(o => o + 1); }")]
    [InlineData("static Maybe<int, string> Test() => ExecuteInTransaction(conn => { var r = Write(conn).CommitDespiteError(conn, \"reason\"); return r; });")]
    public async Task Committing_despite_an_error_that_is_returned_is_reported(string code)
    {
        var ids = (await DiagnosticIds(code)).JoinStrings(", ");
        PAssert.That(() => ids == "POU1006");
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => Write(conn).CommitDespiteError(conn, \"reason\")).IfError(e => Log(e));")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Read(conn).WhenOkTry(_ => { return Write(conn).CommitDespiteError(conn, \"reason\"); }).IfError(e => Log(e));")]
    public async Task Committing_despite_an_error_that_a_function_returns_to_a_chain_that_consumes_it_is_accepted(string code)
    {
        var ids = (await DiagnosticIds(code)).JoinStrings(",");
        PAssert.That(() => ids == "");
    }

    [Fact]
    public async Task Committing_despite_an_error_that_a_later_step_turns_into_ok_is_accepted()
    {
        var ids = (await DiagnosticIds("static Maybe<int, string> Test(PDbTransactionWriter conn) => Write(conn).CommitDespiteError(conn, \"reason\").WhenErrorTry(e => Maybe.Ok(1).AsMaybeWithoutError<string>());")).JoinStrings(", ");
        PAssert.That(() => ids == "");
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Write(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var result = Write(conn); Log(nameof(result)); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { var confirmation = Confirm(conn); Log(nameof(confirmation.Content)); }")]
    [InlineData("static async Task Test(PDbTransactionWriter conn) { var result = await WriteAsync(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn) { foreach (var problem in Hook(conn)) { Log(\"x\"); } }")]
    public async Task A_written_carrier_in_a_local_that_is_never_read_is_reported(string code)
    {
        var count = await CountErrors(code);
        PAssert.That(() => count == 1);
    }

    [Theory]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => from a in Read(conn) let b = Write(conn) select a;")]
    [InlineData("static Maybe<int, string> Test(PDbTransactionWriter conn) => from a in Read(conn) let b = Write(conn) from c in b select c;")]
    public async Task Binding_a_write_with_let_in_a_query_is_reported_as_such(string code)
    {
        var messages = (await ReportedDiagnostics(code)).Select(d => d.GetMessage()).JoinStrings("\n");
        PAssert.That(() => messages.StartsWith("Binding it with 'let b =' in a query", StringComparison.Ordinal) && !messages.Contains("\n"));
    }

    [Fact]
    public async Task Binding_a_marked_write_with_let_in_a_query_is_accepted()
    {
        var count = await CountErrors("static Maybe<int, string> Test(PDbTransactionWriter conn) => from a in Read(conn) let b = Write(conn).MarkTransactionAsFailedWhenError(conn) select a;");
        PAssert.That(() => count == 0);
    }
}
