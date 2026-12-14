using System.Net;
using System.Net.Http.Json;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests;

/// <summary>Host-level behaviour: health, sign-in, policies, scope, error envelope, idempotency filter, headers.</summary>
[Collection(WebCollection.Name)]
public class HttpPipelineTests(StockFlowWebFactory factory)
{
    private const string Password = StockFlow.Infrastructure.Persistence.DemoDataSeeder.DemoPassword;

    [Fact]
    public async Task Health_endpoints_report_healthy()
    {
        var client = factory.ClientFor(null);
        var live = await client.GetAsync("/health/live");
        var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Sign_in_sets_cookie_and_me_returns_profile_permissions_and_scope()
    {
        var client = factory.ClientFor(null); // no test header: real Identity cookie path

        var signIn = await client.PostAsJsonAsync("/api/v1/auth/sign-in", new { email = Users.Warehouse, password = Password });
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Contains(signIn.Headers.GetValues("Set-Cookie"), c => c.StartsWith("StockFlow.Auth=") && c.Contains("httponly", StringComparison.OrdinalIgnoreCase));

        var me = await (await client.GetAsync("/api/v1/auth/me")).JsonAsync();
        var data = me.GetProperty("data");
        Assert.True(me.GetProperty("success").GetBoolean());
        Assert.Equal("Tom Okafor", data.GetProperty("fullName").GetString());
        Assert.Equal("Warehouse Manager", data.GetProperty("roles")[0].GetString());
        Assert.False(data.GetProperty("hasAllWarehouses").GetBoolean());
        Assert.Equal("MAIN", Assert.Single(data.GetProperty("warehouses").EnumerateArray()).GetProperty("code").GetString());

        var signOut = await client.PostAsync("/api/v1/auth/sign-out", null);
        Assert.Equal(HttpStatusCode.OK, signOut.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Wrong_password_gets_generic_message_and_unauthenticated_code()
    {
        var response = await factory.ClientFor(null).PostAsJsonAsync("/api/v1/auth/sign-in", new { email = Users.Admin, password = "wrong-password" });
        var body = await response.JsonAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Email or password is incorrect.", body.GetProperty("message").GetString());
        Assert.Equal("unauthenticated", body.ErrorCode());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task Anonymous_api_call_gets_401_envelope_and_page_redirects_to_sign_in()
    {
        var client = factory.ClientFor(null);

        var api = await client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
        Assert.Equal("unauthenticated", (await api.JsonAsync()).ErrorCode());

        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/sign-in?returnUrl=%2F", page.Headers.Location!.PathAndQuery);
    }

    [Theory]
    [InlineData(Users.Inventory, HttpStatusCode.OK)]
    [InlineData(Users.Admin, HttpStatusCode.OK)]
    [InlineData(Users.Purchasing, HttpStatusCode.Forbidden)]
    [InlineData(Users.Viewer, HttpStatusCode.Forbidden)]
    [InlineData(null, HttpStatusCode.Unauthorized)]
    public async Task Permission_policy_grants_or_forbids(string? user, HttpStatusCode expected)
    {
        var response = await factory.ClientFor(user).GetAsync("/api/v1/test-probe/approve-po");

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Forbidden)
            Assert.Equal("forbidden", (await response.JsonAsync()).ErrorCode());
    }

    [Theory]
    [InlineData(Users.Warehouse, "MAIN", HttpStatusCode.OK)]
    [InlineData(Users.Warehouse, "NORTH", HttpStatusCode.NotFound)]
    [InlineData(Users.Warehouse2, "NORTH", HttpStatusCode.OK)]
    [InlineData(Users.Sales, "NORTH", HttpStatusCode.NotFound)]
    [InlineData(Users.Viewer, "SOUTH", HttpStatusCode.OK)]
    [InlineData(Users.Warehouse, "NOPE", HttpStatusCode.NotFound)]
    public async Task Out_of_scope_warehouse_looks_like_not_found(string user, string code, HttpStatusCode expected)
    {
        var response = await factory.ClientFor(user).GetAsync($"/api/v1/test-probe/warehouses/{code}");

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.NotFound)
            Assert.Equal("not_found", (await response.JsonAsync()).ErrorCode());
    }

    [Theory]
    [InlineData(Users.Purchasing, new[] { "MAIN", "NORTH" })]
    [InlineData(Users.Warehouse2, new[] { "NORTH" })]
    [InlineData(Users.Inventory, new[] { "MAIN", "NORTH", "SOUTH" })]
    public async Task InScope_filters_lists_to_the_users_warehouses(string user, string[] expected)
    {
        var body = await (await factory.ClientFor(user).GetAsync("/api/v1/test-probe/warehouses")).JsonAsync();

        var codes = body.GetProperty("data").EnumerateArray().Select(e => e.GetString()!).ToList();
        if (user == Users.Inventory)
            Assert.Superset(expected.ToHashSet(), codes.ToHashSet()); // all warehouses: other tests may add more
        else
            Assert.Equal(expected, codes);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.BadRequest)]
    [InlineData("not-a-uuid", HttpStatusCode.BadRequest)]
    [InlineData("3f2b8a3e-6a43-4c34-9a4e-6f1f5c7d1a90", HttpStatusCode.OK)]
    public async Task Idempotency_key_header_is_required_and_must_be_a_uuid(string? key, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/test-probe/idempotent");
        if (key is not null) request.Headers.Add("Idempotency-Key", key);

        var response = await factory.ClientFor(Users.Inventory).SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.BadRequest)
        {
            var body = await response.JsonAsync();
            Assert.Equal("validation_failed", body.ErrorCode());
            Assert.Equal("Idempotency-Key", body.GetProperty("errors")[0].GetProperty("field").GetString());
        }
    }

    [Theory]
    [InlineData("conflict", HttpStatusCode.Conflict, "version_conflict")]
    [InlineData("invalid", HttpStatusCode.UnprocessableEntity, "invalid_transition")]
    [InlineData("boom", HttpStatusCode.InternalServerError, "server_error")]
    public async Task Exceptions_map_to_status_and_error_envelope(string kind, HttpStatusCode status, string code)
    {
        var response = await factory.ClientFor(Users.Viewer).GetAsync($"/api/v1/test-probe/throw/{kind}");
        var body = await response.JsonAsync();

        Assert.Equal(status, response.StatusCode);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal(code, body.ErrorCode());
        Assert.DoesNotContain("secret internal detail", body.GetRawText());
    }

    [Fact]
    public async Task Security_and_correlation_headers_are_set()
    {
        var response = await factory.ClientFor(null).GetAsync("/health/live");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("strict-origin", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.False(string.IsNullOrEmpty(response.Headers.GetValues("X-Correlation-Id").Single()));
    }
}
