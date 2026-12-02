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
    extension(Utf8JsonWriter writer)
    {
        /// <returns>false when the <paramref name="clrType"/> is not supported; nothing is written in that case.</returns>
        public bool TryWriteSqlValue(
            JsonEncodedText name,
            Type? clrType,
            string? sqlTypeName,
            object? value,
            JsonIgnoreCondition defaultIgnoreCondition,
            bool rowVersionAsNumber
        )
        {
            if (value is null or DBNull) {
                if (defaultIgnoreCondition is JsonIgnoreCondition.Never) {
                    writer.WriteNull(name);
                }
                return true;
            }

            clrType = clrType is null ? null : Nullable.GetUnderlyingType(clrType) ?? clrType;
            if (clrType == typeof(bool)) {
                writer.WriteBoolean(name, (bool)value);
            } else if (clrType == typeof(int)) {
                writer.WriteNumber(name, (int)value);
            } else if (clrType == typeof(long)) {
                writer.WriteNumber(name, (long)value);
            } else if (clrType == typeof(decimal)) {
                writer.WriteNumber(name, (decimal)value);
            } else if (clrType == typeof(double)) {
                writer.WriteNumber(name, (double)value);
            } else if (clrType == typeof(DateTime)) {
                var dateTime = (DateTime)value;
                if (sqlTypeName == "date") {
                    writer.WriteString(name, dateTime.ToString("yyyy-MM-dd"));
                } else if (name.ToString().EndsWith("_Utc", StringComparison.OrdinalIgnoreCase)) {
                    writer.WriteString(name, new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)));
                } else {
                    writer.WriteString(name, new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Local)));
                }
            } else if (clrType == typeof(DateTimeOffset)) {
                writer.WriteString(name, (DateTimeOffset)value);
            } else if (clrType == typeof(string)) {
                writer.WriteString(name, (string)value);
            } else if (clrType == typeof(byte[])) {
                var bytes = (byte[])value;
                if (sqlTypeName is "rowversion" or "timestamp" && rowVersionAsNumber) {
                    writer.WriteNumber(name, BinaryPrimitives.ReadUInt64BigEndian(bytes));
                } else {
                    writer.WriteBase64String(name, bytes);
                }
            } else if (clrType == typeof(Guid)) {
                writer.WriteString(name, (Guid)value);
            } else {
                return false;
            }
            return true;
        }
    }
}
