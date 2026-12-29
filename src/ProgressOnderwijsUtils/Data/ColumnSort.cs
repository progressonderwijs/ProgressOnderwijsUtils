namespace ProgressOnderwijsUtils;

public enum SortDirection { Asc, Desc, }

[Serializable]
public readonly struct ColumnSort : IEquatable<ColumnSort>
{
    public string? ColumnName { get; } //intrinsically nullable due to binary serialization
    public SortDirection SortDirection { get; }

    /// <summary>
    /// The column and direction as an ORDER BY term, e.g. <c>naam Asc</c>.
    /// Throws if <see cref="ColumnName"/> is not a plain SQL identifier or <see cref="SortDirection"/> is not a defined value,
    /// because the result is pasted into SQL text unescaped.
    /// </summary>
    public string SqlSortString()
        => $"{ParameterizedSql.UnescapedSqlIdentifier(ColumnName.AssertNotNull()).CommandText()} {SqlSortDirection(SortDirection)}";

    static string SqlSortDirection(SortDirection direction)
        => direction switch {
            SortDirection.Asc => "Asc",
            SortDirection.Desc => "Desc",
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "Undefined sort direction"),
        };

    public override string ToString()
        => $"[{ColumnName} {SortDirection}]";

    public ColumnSort(string column, SortDirection direction)
    {
        ColumnName = column;
        SortDirection = direction;
    }

    [Pure]
    public ColumnSort WithReverseDirection()
        => new(ColumnName.AssertNotNull(), SortDirection == SortDirection.Asc ? SortDirection.Desc : SortDirection.Asc);

    [Pure]
    public ColumnSort WithDifferentName(string newColumn)
        => new(newColumn, SortDirection);

    [Pure]
    public bool Equals(ColumnSort other)
        => string.Equals(ColumnName, other.ColumnName, StringComparison.OrdinalIgnoreCase) && SortDirection == other.SortDirection;

    [Pure]
    public override bool Equals(object? obj)
        => obj is ColumnSort columnSort && Equals(columnSort);

    [Pure]
    public override int GetHashCode()
        => StringComparer.OrdinalIgnoreCase.GetHashCode(ColumnName ?? "") + 51 * (int)SortDirection;

    public static bool operator ==(ColumnSort left, ColumnSort right)
        => left.Equals(right);

    public static bool operator !=(ColumnSort left, ColumnSort right)
        => !(left == right);
}
