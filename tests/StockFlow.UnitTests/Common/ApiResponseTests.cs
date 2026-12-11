using StockFlow.Application.Common;

namespace StockFlow.UnitTests.Common;

public class ApiResponseTests
{
    [Fact]
    public void Ok_sets_success_and_data()
    {
        var response = ApiResponse<string>.Ok("payload", "done");

        Assert.True(response.Success);
        Assert.Equal("payload", response.Data);
        Assert.Equal("done", response.Message);
        Assert.Null(response.Errors);
    }

    [Fact]
    public void Fail_carries_message_and_field_errors()
    {
        var errors = new Dictionary<string, string[]> { ["Sku"] = ["SKU is required."] };

        var response = ApiResponse.Fail("Invalid", errors);

        Assert.False(response.Success);
        Assert.Null(response.Data);
        Assert.Equal("SKU is required.", response.Errors!["Sku"][0]);
    }
}
