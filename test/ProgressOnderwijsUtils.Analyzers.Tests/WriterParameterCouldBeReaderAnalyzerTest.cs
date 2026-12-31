using System;
using System.Linq;
using System.Threading.Tasks;
using ExpressionToCodeLib;
using Microsoft.CodeAnalysis;
using Xunit;

namespace ProgressOnderwijsUtils.Analyzers.Tests;

public sealed class WriterParameterCouldBeReaderAnalyzerTest
{
    static async Task<Diagnostic[]> GetDiagnostics(string members, string topLevel = "")
    {
        var source = $$"""
            #nullable enable
            using System;

            namespace Progress.Business
            {
                public sealed class EphemeralValueCache { }
                public sealed class SqlConnection { }
                public interface ICanProvideReadableConnection { }
                public interface IPDbAtLeastReadableConnection : IDisposable, ICanProvideReadableConnection { }
                public interface IPDbWritableConnection : IPDbAtLeastReadableConnection { }

                public sealed class PDbReader : IPDbAtLeastReadableConnection
                {
                    public SqlConnection UnderlyingConnection => new SqlConnection();
                    public int ProgressClock => 0;
                    public EphemeralValueCache? IfInTransaction_EphemeralCache => null;
                    public void Dispose() { }
                }

                public sealed class PDbTransactionWriter : IPDbWritableConnection
                {
                    public SqlConnection UnderlyingConnection => new SqlConnection();
                    public int ProgressClock => 0;
                    public EphemeralValueCache IfInTransaction_EphemeralCache => new EphemeralValueCache();
                    public void CommitAndDispose() { }
                    public void Dispose() { }
                    public static implicit operator PDbReader(PDbTransactionWriter conn) => new PDbReader();
                    public static implicit operator PDbUnconstrainedWriter(PDbTransactionWriter conn) => new PDbUnconstrainedWriter();
                }

                public sealed class PDbUnconstrainedWriter : IPDbWritableConnection
                {
                    public int ProgressClock => 0;
                    public EphemeralValueCache? IfInTransaction_EphemeralCache => null;
                    public void Dispose() { }
                    public static implicit operator PDbReader(PDbUnconstrainedWriter conn) => new PDbReader();
                }

                public sealed class PDbBeforeTransaction : IPDbAtLeastReadableConnection
                {
                    public int ProgressClock => 0;
                    public EphemeralValueCache? IfInTransaction_EphemeralCache => null;
                    public void ExecuteInTransaction(Action<PDbTransactionWriter> action) { }
                    public void Dispose() { }
                    public static implicit operator PDbReader(PDbBeforeTransaction conn) => new PDbReader();
                }

                public sealed class WriterWithoutReader : IPDbWritableConnection
                {
                    public void Dispose() { }
                }

                public static class Sql
                {
                    public static int Read(PDbReader conn) => 0;
                    public static int ReadAny(IPDbAtLeastReadableConnection conn) => 0;
                    public static void Write(PDbTransactionWriter conn) { }
                    public static void WriteUnconstrained(PDbUnconstrainedWriter conn) { }
                    public static int ReadAnyExtension(this IPDbAtLeastReadableConnection conn) => 0;
                    public static int ReadGeneric<T>(this T conn) where T : IPDbAtLeastReadableConnection => 0;
                    public static T Same<T>(T conn) => conn;
                    public static void WriteExtension(this PDbTransactionWriter conn) { }
                }

                public interface IObserver
                {
                    int Observe(PDbTransactionWriter conn);
                }

                public class Base
                {
                    public virtual int Overridable(PDbTransactionWriter conn) => 0;
                }

                {{topLevel}}

                public class C : Base
                {
                    {{members}}
                }
            }
            """;
        var diagnostics = await DiagnosticHelper.GetDiagnostics(new WriterParameterCouldBeReaderAnalyzer(), source);
        var compileErrors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("POU", StringComparison.Ordinal)).Select(d => d.ToString()).ToArray();
        Assert.Empty(compileErrors);
        return diagnostics.Where(d => d.Id == WriterParameterCouldBeReaderAnalyzer.Rule.Id).ToArray();
    }

    [Theory]
    [InlineData("static int Test(PDbTransactionWriter conn) => Sql.Read(conn);")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Sql.ReadAny(conn);")]
    [InlineData("static int Test(PDbTransactionWriter conn) => conn.ProgressClock;")]
    [InlineData("static int Test(PDbTransactionWriter conn) => conn.ReadAnyExtension();")]
    [InlineData("static int Test(PDbTransactionWriter conn) => conn.ReadGeneric();")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Sql.ReadGeneric<PDbReader>(conn);")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Sql.ReadAny((IPDbAtLeastReadableConnection)(object)conn);")]
    [InlineData("static string? Test(PDbTransactionWriter conn) => conn.ToString();")]
    [InlineData("static void Test(PDbTransactionWriter conn) => conn.Dispose();")]
    [InlineData("static PDbReader Test(PDbTransactionWriter conn) => conn;")]
    [InlineData("static PDbReader Test(PDbTransactionWriter conn) => (PDbReader)conn;")]
    [InlineData("static int Test(PDbTransactionWriter conn) { PDbReader reader = conn; return Sql.Read(reader); }")]
    [InlineData("static Func<int> Test(PDbTransactionWriter conn) => () => Sql.Read(conn);")]
    [InlineData("static int Test(PDbUnconstrainedWriter conn) => Sql.Read(conn);")]
    [InlineData("static EphemeralValueCache? Test(PDbUnconstrainedWriter conn) => conn.IfInTransaction_EphemeralCache;")]
    [InlineData("static int Test(PDbTransactionWriter conn, PDbTransactionWriter other) { Sql.Write(other); return Sql.Read(conn); }")]
    [InlineData("static int Test() { return Local(new PDbTransactionWriter()); static int Local(PDbTransactionWriter conn) => Sql.Read(conn); }")]
    [InlineData("public C(PDbTransactionWriter conn) { _ = Sql.Read(conn); }")]
    [InlineData("int Test(PDbTransactionWriter conn) => Sql.Read(conn);")]
    public async Task A_writer_parameter_that_is_only_used_to_read_is_reported(string code)
    {
        var diagnostics = await GetDiagnostics(code);
        PAssert.That(() => diagnostics.Length == 1);
    }

    [Fact]
    public async Task The_diagnostic_names_the_parameter_and_its_type()
    {
        var diagnostics = await GetDiagnostics("static int Test(PDbUnconstrainedWriter conn) => Sql.Read(conn);");
        var message = diagnostics.Single().GetMessage();
        PAssert.That(() => message == "Parameter 'conn' is only used to read, so type it as PDbReader instead of PDbUnconstrainedWriter");
    }

    [Theory]
    [InlineData("static void Test(PDbTransactionWriter conn) => Sql.Write(conn);")]
    [InlineData("static void Test(PDbTransactionWriter conn) => conn.CommitAndDispose();")]
    [InlineData("static void Test(PDbTransactionWriter conn) => Sql.WriteUnconstrained(conn);")]
    [InlineData("static void Test(PDbTransactionWriter conn) => conn.WriteExtension();")]
    [InlineData("static int Test(PDbTransactionWriter conn) { Sql.Write(conn); return Sql.Read(conn); }")]
    [InlineData("static void Test(PDbTransactionWriter conn, Action<PDbTransactionWriter> action) => action(conn);")]
    [InlineData("static EphemeralValueCache Test(PDbTransactionWriter conn) => conn.IfInTransaction_EphemeralCache;")]
    [InlineData("static SqlConnection Test(PDbTransactionWriter conn) => conn.UnderlyingConnection;")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => conn is IDisposable;")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Sql.Same(conn).ProgressClock;")]
    [InlineData("static PDbTransactionWriter Test(PDbTransactionWriter conn) => conn;")]
    [InlineData("static int Test(PDbTransactionWriter conn) { conn = new PDbTransactionWriter(); return Sql.Read(conn); }")]
    [InlineData("static void Test(PDbBeforeTransaction conn) => conn.ExecuteInTransaction(Sql.Write);")]
    [InlineData("static int Test(PDbBeforeTransaction conn) => Sql.Read(conn);")]
    [InlineData("static int Test(IPDbWritableConnection conn) => Sql.ReadAny(conn);")]
    [InlineData("static int Test(WriterWithoutReader conn) => Sql.ReadAny(conn);")]
    [InlineData("static void Test(PDbTransactionWriter conn) { }")]
    [InlineData("static PDbTransactionWriter Test(PDbTransactionWriter conn) => (PDbTransactionWriter)(object)conn;")]
    [InlineData("static PDbTransactionWriter? Test(PDbTransactionWriter conn) => conn as object as PDbTransactionWriter;")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => (object)conn is PDbTransactionWriter;")]
    [InlineData("static bool Test(PDbTransactionWriter conn) => (object)conn is PDbTransactionWriter writer && writer.ProgressClock == 0;")]
    [InlineData("static int Test(PDbTransactionWriter conn) => Sql.ReadGeneric<PDbTransactionWriter>(conn);")]
    [InlineData("static int Test(PDbTransactionWriter conn) => conn.ReadGeneric<PDbTransactionWriter>();")]
    [InlineData("static int Test(PDbTransactionWriter conn, PDbTransactionWriter other) => Two(conn, other); static int Two<T, U>(T conn, U other) where T : IPDbAtLeastReadableConnection where U : T => 0;")]
    [InlineData("static int Test(ref PDbTransactionWriter conn) => Sql.Read(conn);")]
    [InlineData("static int Test(in PDbTransactionWriter conn) => Sql.Read(conn);")]
    [InlineData("static Func<PDbTransactionWriter, int> Test() => conn => Sql.Read(conn);")]
    [InlineData("static int Test(PDbReader conn) => Sql.Read(conn);")]
    [InlineData("public override int Overridable(PDbTransactionWriter conn) => Sql.Read(conn);")]
    [InlineData("public virtual int OwnOverridable(PDbTransactionWriter conn) => Sql.Read(conn);")]
    [InlineData("class Observer : IObserver { public int Observe(PDbTransactionWriter conn) => Sql.Read(conn); }")]
    [InlineData("class Observer : IObserver { int IObserver.Observe(PDbTransactionWriter conn) => Sql.Read(conn); }")]
    [InlineData("class Primary(PDbTransactionWriter conn) { public int Clock => Sql.Read(conn); }")]
    public async Task A_writer_parameter_that_is_needed_or_cant_change_on_its_own_is_accepted(string code)
    {
        var diagnostics = await GetDiagnostics(code);
        PAssert.That(() => diagnostics.Length == 0);
    }

    [Fact]
    public async Task The_receiver_of_an_extension_method_is_accepted()
    {
        var diagnostics = await GetDiagnostics("", "public static class E { public static int Clock(this PDbTransactionWriter conn) => Sql.Read(conn); }");
        PAssert.That(() => diagnostics.Length == 0);
    }

    [Fact]
    public async Task The_receiver_of_an_extension_block_is_accepted()
    {
        var diagnostics = await GetDiagnostics("", "public static class E { extension(PDbTransactionWriter conn) { public int Clock => Sql.Read(conn); } }");
        PAssert.That(() => diagnostics.Length == 0);
    }

    [Fact]
    public async Task A_member_of_an_extension_block_that_takes_a_reader_only_reads()
    {
        var diagnostics = await GetDiagnostics(
            "static int Test(PDbTransactionWriter conn) => conn.Clock + conn.ClockPlus(1);",
            "public static class E { extension(IPDbAtLeastReadableConnection conn) { public int Clock => 0; public int ClockPlus(int extra) => extra; } }"
        );
        PAssert.That(() => diagnostics.Length == 1);
    }

    [Fact]
    public async Task A_member_of_an_extension_block_that_takes_a_writer_keeps_the_writer()
    {
        var diagnostics = await GetDiagnostics(
            "static int Test(PDbTransactionWriter conn) => conn.Clock;",
            "public static class E { extension(PDbTransactionWriter conn) { public int Clock => 0; } }"
        );
        PAssert.That(() => diagnostics.Length == 0);
    }
}
