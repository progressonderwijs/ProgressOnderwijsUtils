using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProgressOnderwijsUtils.Tests;

public sealed class Utf8JsonWriterSqlExtensionsTest
{
    static (bool written, string json) WriteSingleProperty(string name, Type? clrType, string? sqlTypeName, object? value, JsonIgnoreCondition ignoreCondition = JsonIgnoreCondition.Never, bool rowVersionAsNumber = false)
    {
        var buffer = new ArrayBufferWriter<byte>();
        bool written;
        using (var writer = new Utf8JsonWriter(buffer)) {
            writer.WriteStartObject();
            written = writer.TryWriteSqlValue(JsonEncodedText.Encode(name), clrType, sqlTypeName, value, ignoreCondition, rowVersionAsNumber);
            writer.WriteEndObject();
        }
        return (written, Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void A_date_column_is_written_without_a_time_part()
        => PAssert.That(() => WriteSingleProperty("Datum", typeof(DateTime), "date", new DateTime(2026, 12, 2)).json == """{"Datum":"2026-12-02"}""");

    [Fact]
    public void A_dateonly_is_written_like_a_date_column()
        => PAssert.That(() => WriteSingleProperty("Datum", typeof(DateOnly), "date", new DateOnly(2026, 12, 2)).json == """{"Datum":"2026-12-02"}""");

    [Fact]
    public void A_utc_suffixed_datetime_column_is_written_with_a_utc_offset()
        => PAssert.That(() => WriteSingleProperty("Moment_Utc", typeof(DateTime), "datetime2", new DateTime(2026, 12, 2, 13, 14, 15)).json == """{"Moment_Utc":"2026-12-02T13:14:15+00:00"}""");

    [Fact]
    public void A_rowversion_is_written_as_a_number_when_requested()
        => PAssert.That(() => WriteSingleProperty("RijRevisie", typeof(byte[]), "rowversion", new byte[] { 0, 0, 0, 0, 0, 0, 1, 2, }, JsonIgnoreCondition.Never, true).json == """{"RijRevisie":258}""");

    [Fact]
    public void The_sql_type_name_is_compared_case_insensitively()
    {
        PAssert.That(() => WriteSingleProperty("RijRevisie", typeof(byte[]), "RowVersion", new byte[] { 0, 0, 0, 0, 0, 0, 1, 2, }, JsonIgnoreCondition.Never, true).json == """{"RijRevisie":258}""");
        PAssert.That(() => WriteSingleProperty("Datum", typeof(DateTime), "Date", new DateTime(2026, 12, 2)).json == """{"Datum":"2026-12-02"}""");
    }

    [Fact]
    public void An_empty_rowversion_is_written_as_null()
    {
        PAssert.That(() => WriteSingleProperty("RijRevisie", typeof(byte[]), "timestamp", Array.Empty<byte>(), JsonIgnoreCondition.Never, true).json == """{"RijRevisie":null}""");
        PAssert.That(() => WriteSingleProperty("RijRevisie", typeof(byte[]), "timestamp", Array.Empty<byte>()).json == """{"RijRevisie":null}""");
        PAssert.That(() => WriteSingleProperty("RijRevisie", typeof(byte[]), "timestamp", Array.Empty<byte>(), JsonIgnoreCondition.WhenWritingNull, true).json == "{}");
    }

    [Fact]
    public void A_null_is_omitted_when_null_properties_are_ignored()
        => PAssert.That(() => WriteSingleProperty("Naam", typeof(string), "nvarchar", DBNull.Value, JsonIgnoreCondition.WhenWritingNull).json == "{}");

    [Fact]
    public void A_null_is_written_when_null_properties_are_not_ignored()
        => PAssert.That(() => WriteSingleProperty("Naam", typeof(string), "nvarchar", null).json == """{"Naam":null}""");

    [Fact]
    public void A_populated_nullable_type_is_written_like_its_underlying_type()
        => PAssert.That(() => WriteSingleProperty("Aantal", typeof(int?), "int", (int?)1).json == """{"Aantal":1}""");

    [Fact]
    public void A_populated_nullable_date_is_written_without_a_time_part()
        => PAssert.That(() => WriteSingleProperty("Datum", typeof(DateTime?), "date", (DateTime?)new DateTime(2026, 12, 2)).json == """{"Datum":"2026-12-02"}""");

    [Fact]
    public void An_unsupported_type_is_reported_and_nothing_is_written()
    {
        var result = WriteSingleProperty("Tijd", typeof(TimeSpan), "time", TimeSpan.FromHours(1));
        PAssert.That(() => !result.written && result.json == "{}");
    }

    [Fact]
    public void Always_is_rejected_as_ignore_condition()
        => Assert.Throws<ArgumentException>(() => JsonIgnoreCondition.Always.ValidateForSqlJson());

    [Fact]
    public void WhenWritingDefault_is_rejected_as_ignore_condition()
        => Assert.Throws<NotSupportedException>(() => JsonIgnoreCondition.WhenWritingDefault.ValidateForSqlJson());

    [Fact]
    public void Never_and_WhenWritingNull_are_accepted_as_ignore_condition()
    {
        JsonIgnoreCondition.Never.ValidateForSqlJson();
        JsonIgnoreCondition.WhenWritingNull.ValidateForSqlJson();
    }
}
