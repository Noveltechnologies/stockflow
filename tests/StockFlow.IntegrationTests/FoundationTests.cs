using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using StockFlow.Api.Middleware;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;

namespace StockFlow.IntegrationTests;

public class FoundationTests(StockFlowApiFactory factory) : IClassFixture<StockFlowApiFactory>
{
    private sealed record SystemInfoDto(string Application, string Version, string Environment, DateTime ServerTimeUtc);

    [Fact]
    public async Task Liveness_health_check_responds_healthy()
    {
        var response = await factory.CreateClient().GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Readiness_reports_unhealthy_when_database_unreachable()
    {
        var response = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task System_info_uses_standard_response_envelope()
    {
        var body = await factory.CreateClient()
            .GetFromJsonAsync<ApiResponse<SystemInfoDto>>("/api/v1/system/info");

        Assert.NotNull(body);
        Assert.True(body.Success);
        Assert.Equal("StockFlow", body.Data!.Application);
        Assert.Equal(DateTimeKind.Utc, body.Data.ServerTimeUtc.Kind);
    }

    public static TheoryData<Exception, int> ExceptionMappings => new()
    {
        { new ValidationException("Sku", "SKU is required."), StatusCodes.Status400BadRequest },
        { new NotFoundException("Product 5 not found."), StatusCodes.Status404NotFound },
        { new ConflictException("SKU already exists."), StatusCodes.Status409Conflict },
        { new DomainException("Insufficient stock."), StatusCodes.Status422UnprocessableEntity },
        { new InvalidOperationException("secret internal detail"), StatusCodes.Status500InternalServerError },
    };

    [Theory]
    [MemberData(nameof(ExceptionMappings))]
    public async Task Exception_handler_maps_exceptions_to_status_and_envelope(Exception exception, int expectedStatus)
    {
        var handler = new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var handled = await handler.TryHandleAsync(context, exception, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(expectedStatus, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var body = await System.Text.Json.JsonSerializer.DeserializeAsync<ApiResponse<object>>(
            context.Response.Body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.False(body!.Success);
        Assert.DoesNotContain("secret internal detail", body.Message);
    }
}
