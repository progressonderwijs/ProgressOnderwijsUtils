namespace ProgressOnderwijsUtils.Tests.Data;

/// <summary>
/// The message of a <see cref="ParameterizedSqlExecutionException"/> includes the failed command's argument values
/// only when the connection's tracer is configured with <see cref="SqlTracerAgumentInclusion.IncludingArgumentValues"/>,
/// so applications do not copy them into their logs unless they opt in (e.g. on development machines).
/// </summary>
public sealed class SqlExceptionArgumentInclusionTest : TransactedLocalConnection
{
    const string argumentValue = "jan.jansen@example.com";

    ParameterizedSqlExecutionException FailingCommandException(SqlTracerAgumentInclusion argumentInclusion)
    {
        Connection.Site = new SqlConnectionContext(SqlCommandTracer.CreateAlwaysOffTracer(argumentInclusion), new(60, 1.0));
        return Assert.Throws<ParameterizedSqlExecutionException>(() => SQL($"select 1/0 where {argumentValue} is not null").ExecuteNonQuery(Connection));
    }

    [Fact]
    public void Exception_message_excludes_argument_values_when_the_tracer_excludes_them()
    {
        var exception = FailingCommandException(SqlTracerAgumentInclusion.ExcludingArgumentValues);
        PAssert.That(() => !exception.Message.Contains(argumentValue, StringComparison.Ordinal));
        PAssert.That(() => exception.Message.Contains("select 1/0 where @par0 is not null", StringComparison.Ordinal));
    }

    [Fact]
    public void Exception_message_excludes_argument_values_when_the_connection_has_no_tracer()
    {
        Connection.Site = null;
        var exception = Assert.Throws<ParameterizedSqlExecutionException>(() => SQL($"select 1/0 where {argumentValue} is not null").ExecuteNonQuery(Connection));
        PAssert.That(() => !exception.Message.Contains(argumentValue, StringComparison.Ordinal));
    }

    [Fact]
    public void Exception_message_includes_argument_values_when_the_tracer_includes_them()
        => PAssert.That(() => FailingCommandException(SqlTracerAgumentInclusion.IncludingArgumentValues).Message.Contains(argumentValue, StringComparison.Ordinal));
}
