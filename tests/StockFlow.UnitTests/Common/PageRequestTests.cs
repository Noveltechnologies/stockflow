using StockFlow.Application.Common;

namespace StockFlow.UnitTests.Common;

public class PageRequestTests
{
    [Theory]
    [InlineData(0, 0, 1, 25)]
    [InlineData(-5, 10, 1, 10)]
    [InlineData(3, 1000, 3, 100)]
    [InlineData(2, 50, 2, 50)]
    public void Clamps_page_and_size_to_safe_bounds(int page, int size, int expectedPage, int expectedSize)
    {
        var request = new PageRequest(page, size);

        Assert.Equal(expectedPage, request.SafePage);
        Assert.Equal(expectedSize, request.SafePageSize);
    }

    [Fact]
    public void Defaults_are_page_1_size_25()
    {
        var request = new PageRequest();
        Assert.Equal(1, request.SafePage);
        Assert.Equal(25, request.SafePageSize);
    }

    [Fact]
    public void Skip_is_based_on_safe_values()
    {
        Assert.Equal(40, new PageRequest(3, 20).Skip);
        Assert.Equal(0, new PageRequest(-1, 20).Skip);
    }

    [Fact]
    public void PagedResult_computes_total_pages()
    {
        var result = new PagedResult<int>([1, 2], Page: 1, PageSize: 20, TotalCount: 41);
        Assert.Equal(3, result.TotalPages);
    }

    private sealed record Row(int Id, string Name);

    [Fact]
    public void ApplySort_orders_by_property_and_descending_prefix()
    {
        var rows = new[] { new Row(1, "b"), new Row(2, "a"), new Row(3, "c") }.AsQueryable();

        Assert.Equal([2, 1, 3], rows.ApplySort("name", "id").Select(r => r.Id));
        Assert.Equal([3, 1, 2], rows.ApplySort("-name", "id").Select(r => r.Id));
        Assert.Equal([1, 2, 3], rows.ApplySort(null, "id").Select(r => r.Id));
    }

    [Fact]
    public void ApplySort_rejects_unknown_field_with_validation_failed()
    {
        var rows = Array.Empty<Row>().AsQueryable();
        var ex = Assert.Throws<AppException>(() => rows.ApplySort("nope", "id").ToList());
        Assert.Equal("validation_failed", ex.Code);
    }
}
