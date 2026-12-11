using StockFlow.Application.Common;

namespace StockFlow.UnitTests.Common;

public class PageRequestTests
{
    [Theory]
    [InlineData(0, 0, 1, 20)]
    [InlineData(-5, 10, 1, 10)]
    [InlineData(3, 1000, 3, PageRequest.MaxPageSize)]
    [InlineData(2, 50, 2, 50)]
    public void Clamps_page_and_size_to_safe_bounds(int page, int size, int expectedPage, int expectedSize)
    {
        var request = new PageRequest(page, size);

        Assert.Equal(expectedPage, request.SafePage);
        Assert.Equal(expectedSize, request.SafePageSize);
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
}
