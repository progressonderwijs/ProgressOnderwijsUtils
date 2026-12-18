namespace ProgressOnderwijsUtils.Tests.Data;

public sealed class SortColumnTest
{
    [Fact]
    public void CheckEquals()
    {
        Assert.NotEqual(new("test", SortDirection.Asc), new ColumnSort("ziggy", SortDirection.Asc));
        Assert.Equal(new("test", SortDirection.Asc), new ColumnSort("ziggy", SortDirection.Asc).WithDifferentName("test"));
        Assert.Equal(new("test", SortDirection.Asc), new ColumnSort("Test", SortDirection.Asc));

        Assert.Equal(new("abc", SortDirection.Asc), new ColumnSort("abc", SortDirection.Asc));

        Assert.NotEqual(new("abc", SortDirection.Asc), new ColumnSort("abc", SortDirection.Desc));
        Assert.Equal(new("abc", SortDirection.Asc), new ColumnSort("abc", SortDirection.Desc).WithReverseDirection());

        Assert.False(new ColumnSort("abc", SortDirection.Asc).Equals(null));
    }

    [Fact]
    public void CheckSqlSortString()
    {
        Assert.Equal("ziggy Asc", new ColumnSort("ziggy", SortDirection.Asc).SqlSortString());
        Assert.Equal("test Asc", new ColumnSort("ziggy", SortDirection.Asc).WithDifferentName("test").SqlSortString());
    }

    [Fact]
    public void CheckImmutable()
    {
        var col = new ColumnSort("ziggy", SortDirection.Asc);
        // ReSharper disable once ReturnValueOfPureMethodIsNotUsed
        _ = col.WithReverseDirection().WithDifferentName("test"); //to test whether it's really pure.
        Assert.Equal(new("ziggy", SortDirection.Asc), col);
    }

    [Fact]
    public void CheckHashcode()
    {
        //hashcodes *may* collide, just these happen not to (and a collision is quite unlikely)

        Assert.NotEqual(new ColumnSort("test", SortDirection.Asc).GetHashCode(), new ColumnSort("ziggy", SortDirection.Asc).GetHashCode());
        Assert.Equal(new ColumnSort("test", SortDirection.Asc).GetHashCode(), new ColumnSort("ziggy", SortDirection.Asc).WithDifferentName("test").GetHashCode());
        Assert.Equal(new ColumnSort("test", SortDirection.Asc).GetHashCode(), new ColumnSort("Test", SortDirection.Asc).GetHashCode());

        Assert.Equal(new ColumnSort("abc", SortDirection.Asc).GetHashCode(), new ColumnSort("abc", SortDirection.Asc).GetHashCode());

        Assert.NotEqual(new ColumnSort("abc", SortDirection.Asc).GetHashCode(), new ColumnSort("abc", SortDirection.Desc).GetHashCode());
        Assert.Equal(new ColumnSort("abc", SortDirection.Asc).GetHashCode(), new ColumnSort("abc", SortDirection.Desc).WithReverseDirection().GetHashCode());
    }
}

public sealed class OrderByClauseInjectionTest
{
    [Theory]
    [InlineData("id; drop table students --")]
    [InlineData("id desc, (select top 1 password from users)")]
    [InlineData("[id]")]
    [InlineData("1")]
    [InlineData("")]
    public void CreateOrderByClause_rejects_column_names_that_are_not_plain_identifiers(string column)
        => Assert.ThrowsAny<Exception>(() => ParameterizedSqlSubQueries.CreateOrderByClause(OrderByColumns.Asc(column)).CommandText());

    [Fact]
    public void CreateOrderByClause_rejects_undefined_sort_directions()
        => Assert.ThrowsAny<Exception>(() => ParameterizedSqlSubQueries.CreateOrderByClause(new([new("id", (SortDirection)42),])).CommandText());

    [Fact]
    public void SqlSortString_rejects_column_names_that_are_not_plain_identifiers()
        => Assert.ThrowsAny<Exception>(() => new ColumnSort("id; drop table students --", SortDirection.Asc).SqlSortString());

    [Fact]
    public void CreateOrderByClause_accepts_plain_identifiers()
        => Assert.Equal("order by id Asc, _naam$2 Desc", ParameterizedSqlSubQueries.CreateOrderByClause(OrderByColumns.Asc("id").ThenDesc("_naam$2")).CommandText());
}
