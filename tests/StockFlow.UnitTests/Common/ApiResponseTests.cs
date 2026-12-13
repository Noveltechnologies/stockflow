using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.UnitTests.Common;

public class ApiResponseTests
{
    [Fact]
    public void Ok_sets_success_and_data()
    {
        var response = ApiResponse.Ok("payload", "done");

        Assert.True(response.Success);
        Assert.Equal("payload", response.Data);
        Assert.Equal("done", response.Message);
    }

    [Fact]
    public void List_wraps_paged_result_as_items_page_pageSize_totalCount()
    {
        var page = new PagedResult<int>([1, 2], Page: 2, PageSize: 25, TotalCount: 27);

        var response = ApiResponse.List(page);

        Assert.True(response.Success);
        Assert.Equal([1, 2], response.Data!.Items);
        Assert.Equal(2, response.Data.Page);
        Assert.Equal(25, response.Data.PageSize);
        Assert.Equal(27, response.Data.TotalCount);
    }

    [Fact]
    public void Error_envelope_carries_code_field_detail_and_trace_id()
    {
        var response = ApiErrorResponse.From(ErrorCodes.ValidationFailed, "Check the highlighted fields.",
            [new FieldError(ErrorCodes.ValidationFailed, "sku", "SKU is required.")], "trace-1");

        Assert.False(response.Success);
        Assert.Equal("Check the highlighted fields.", response.Message);
        Assert.Equal("sku", response.Errors[0].Field);
        Assert.Equal("trace-1", response.TraceId);
    }

    [Fact]
    public void Error_envelope_without_field_errors_gets_one_from_code_and_message()
    {
        var response = ApiErrorResponse.From(ErrorCodes.NotFound, "Not found.", null, null);

        var error = Assert.Single(response.Errors);
        Assert.Equal(ErrorCodes.NotFound, error.Code);
    }
}
