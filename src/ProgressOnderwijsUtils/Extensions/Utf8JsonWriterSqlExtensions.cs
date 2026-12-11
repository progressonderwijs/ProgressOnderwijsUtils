using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProgressOnderwijsUtils;

/// <summary>
/// Writes a single SQL column value as a JSON property, in the same format as <see cref="JsonSqlCommand"/>.
/// Shared so that rows that are not read from a <see cref="SqlDataReader"/> serialize identically.
/// </summary>
public static class Utf8JsonWriterSqlExtensions
{
    extension(JsonIgnoreCondition defaultIgnoreCondition)
    {
        /// <summary>
        /// Throws when the condition is not supported by <see cref="TryWriteSqlValue"/> and <see cref="JsonSqlCommand"/>.
        /// Call this once per serialization, before writing any value: <see cref="TryWriteSqlValue"/> does not check it itself,
        /// since it is called for every cell and would otherwise repeat the same check thousands of times.
        /// </summary>
        public void ValidateForSqlJson()
        {
            if (defaultIgnoreCondition is JsonIgnoreCondition.Always) {
                throw new ArgumentException("The value cannot be 'Always'", nameof(defaultIgnoreCondition));
            }
            if (defaultIgnoreCondition is JsonIgnoreCondition.WhenWritingDefault) {
                throw new NotSupportedException($"defaultIgnoreCondition {JsonIgnoreCondition.WhenWritingDefault} is not supported");
            }
        }
    }

    extension(Utf8JsonWriter writer)
    {
        /// <remarks>
        /// <paramref name="defaultIgnoreCondition"/> is not validated here; validate it once per serialization with <see cref="ValidateForSqlJson"/>.
        /// <paramref name="sqlTypeName"/> is compared case-insensitively, like SQL Server does, so both the reader's <c>timestamp</c> and <c>SqlSystemTypeId.RowVersion.ToString()</c> work.
        /// A nullable <paramref name="clrType"/> (e.g. <c>int?</c>) is written as its underlying type, like the SQL reader metadata reports it.
        /// </remarks>
        /// <returns>false when the <paramref name="clrType"/> is not supported; nothing is written in that case.</returns>
        public bool TryWriteSqlValue(
            JsonEncodedText name,
            Type? clrType,
            string? sqlTypeName,
            object? value,
            JsonIgnoreCondition defaultIgnoreCondition,
            bool rowVersionAsNumber
        )
            => writer.TryWriteSqlCell(
                name,
                clrType is { } type ? Nullable.GetUnderlyingType(type) ?? type : null,
                sqlTypeName,
                new BoxedSqlCell(value),
                defaultIgnoreCondition,
                rowVersionAsNumber
            );

        // Generic over a struct cell so the streaming reader path keeps its typed getters without boxing every value.
        internal bool TryWriteSqlCell<TCell>(
            JsonEncodedText name,
            Type? clrType,
            string? sqlTypeName,
            TCell cell,
            JsonIgnoreCondition defaultIgnoreCondition,
            bool rowVersionAsNumber
        )
            where TCell : struct, ISqlCell
        {
            if (cell.IsNull) {
                WriteNull(writer, name, defaultIgnoreCondition);
                return true;
            }

            if (clrType == typeof(bool)) {
                writer.WriteBoolean(name, cell.GetBoolean());
            } else if (clrType == typeof(int)) {
                writer.WriteNumber(name, cell.GetInt32());
            } else if (clrType == typeof(long)) {
                writer.WriteNumber(name, cell.GetInt64());
            } else if (clrType == typeof(decimal)) {
                writer.WriteNumber(name, cell.GetDecimal());
            } else if (clrType == typeof(double)) {
                writer.WriteNumber(name, cell.GetDouble());
            } else if (clrType == typeof(DateTime)) {
                var dateTime = cell.GetDateTime();
                if ("date".Equals(sqlTypeName, StringComparison.OrdinalIgnoreCase)) {
                    writer.WriteString(name, dateTime.ToStringInvariant("yyyy-MM-dd"));
                } else if (name.ToString().EndsWith("_Utc", StringComparison.OrdinalIgnoreCase)) {
                    writer.WriteString(name, new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)));
                } else {
                    writer.WriteString(name, new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Local)));
                }
            } else if (clrType == typeof(DateOnly)) {
                writer.WriteString(name, cell.GetDateOnly().ToStringInvariant("yyyy-MM-dd"));
            } else if (clrType == typeof(DateTimeOffset)) {
                writer.WriteString(name, cell.GetDateTimeOffset());
            } else if (clrType == typeof(string)) {
                writer.WriteString(name, cell.GetString());
            } else if (clrType == typeof(byte[])) {
                var bytes = cell.GetBytes();
                var isRowVersion = "rowversion".Equals(sqlTypeName, StringComparison.OrdinalIgnoreCase) || "timestamp".Equals(sqlTypeName, StringComparison.OrdinalIgnoreCase);
                if (isRowVersion && bytes is []) {
                    // SqlClient reports a null rowversion (e.g. convert(timestamp, null)) as not null, with an empty value.
                    WriteNull(writer, name, defaultIgnoreCondition);
                } else if (isRowVersion && rowVersionAsNumber) {
                    writer.WriteNumber(name, BinaryPrimitives.ReadUInt64BigEndian(bytes));
                } else {
                    writer.WriteBase64String(name, bytes);
                }
            } else if (clrType == typeof(Guid)) {
                writer.WriteString(name, cell.GetGuid());
            } else {
                return false;
            }
            return true;
        }
    }

    static void WriteNull(Utf8JsonWriter writer, JsonEncodedText name, JsonIgnoreCondition defaultIgnoreCondition)
    {
        if (defaultIgnoreCondition is JsonIgnoreCondition.Never) {
            writer.WriteNull(name);
        }
    }
}

interface ISqlCell
{
    bool IsNull { get; }
    bool GetBoolean();
    int GetInt32();
    long GetInt64();
    decimal GetDecimal();
    double GetDouble();
    DateTime GetDateTime();
    DateOnly GetDateOnly();
    DateTimeOffset GetDateTimeOffset();
    string GetString();
    byte[] GetBytes();
    Guid GetGuid();
}

file readonly struct BoxedSqlCell(object? value) : ISqlCell
{
    public bool IsNull
        => value is null or DBNull;

    public bool GetBoolean()
        => (bool)value.AssertNotNull();

    public int GetInt32()
        => (int)value.AssertNotNull();

    public long GetInt64()
        => (long)value.AssertNotNull();

    public decimal GetDecimal()
        => (decimal)value.AssertNotNull();

    public double GetDouble()
        => (double)value.AssertNotNull();

    public DateTime GetDateTime()
        => (DateTime)value.AssertNotNull();

    public DateOnly GetDateOnly()
        => (DateOnly)value.AssertNotNull();

    public DateTimeOffset GetDateTimeOffset()
        => (DateTimeOffset)value.AssertNotNull();

    public string GetString()
        => (string)value.AssertNotNull();

    public byte[] GetBytes()
        => (byte[])value.AssertNotNull();

    public Guid GetGuid()
        => (Guid)value.AssertNotNull();
}

readonly struct SqlDataReaderCell(SqlDataReader reader, int ordinal) : ISqlCell
{
    public bool IsNull
        => reader.IsDBNull(ordinal);

    public bool GetBoolean()
        => reader.GetBoolean(ordinal);

    public int GetInt32()
        => reader.GetInt32(ordinal);

    public long GetInt64()
        => reader.GetInt64(ordinal);

    public decimal GetDecimal()
        => reader.GetDecimal(ordinal);

    public double GetDouble()
        => reader.GetDouble(ordinal);

    public DateTime GetDateTime()
        => reader.GetDateTime(ordinal);

    public DateOnly GetDateOnly()
        => reader.GetFieldValue<DateOnly>(ordinal);

    public DateTimeOffset GetDateTimeOffset()
        => reader.GetDateTimeOffset(ordinal);

    public string GetString()
        => reader.GetString(ordinal);

    public byte[] GetBytes()
        => reader.GetFieldValue<byte[]>(ordinal);

    public Guid GetGuid()
        => reader.GetGuid(ordinal);
}
