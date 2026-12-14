using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using MudBlazor;
using MudBlazor.Services;
using StockFlow.Api;
using StockFlow.Application;
using StockFlow.Application.Account;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Persistence;
using StockFlow.Web.Components;
using StockFlow.Web.Hosting;
using StockFlow.Web.Security;
using StockFlow.Web.Services;

var builder = WebApplication.CreateBuilder(args);
var env = builder.Environment;
var plainHttpAllowed = env.IsDevelopment() || env.IsEnvironment("Testing");

// Blazor Web App, Interactive Server (D1/C1): the only executable; also hosts /api/v1 controllers.
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
builder.Services.AddMudServices(o =>
{
    o.SnackbarConfiguration.PositionClass = Defaults.Classes.Position.BottomRight;
    o.SnackbarConfiguration.VisibleStateDuration = 4000;
    o.SnackbarConfiguration.PreventDuplicates = true;
});

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration, secureCookies: !plainHttpAllowed);
builder.Services.AddStockFlowApi();
builder.Services.AddOpenApi();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddStockFlowRateLimiting(builder.Configuration);
builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, ApiAuthorizationResultHandler>();
builder.Services.AddScoped<Toaster>();
builder.Services.AddScoped<ISettingsServiceAccessor, SettingsServiceAccessor>();
// M4-08 nightly R12 reconciliation (Inventory:Reconciliation:Enabled / RunAt); off in Testing like the low-stock digest worker.
if (!env.IsEnvironment("Testing"))
    builder.Services.AddHostedService<StockFlow.Web.Inventory.ReconciliationBackgroundService>();
builder.Services.AddHsts(o =>
{
    o.MaxAge = TimeSpan.FromDays(365);
    o.IncludeSubDomains = true;
});
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    // Azure App Service terminates TLS in front of the container.
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

await InitializeDatabaseAsync(app);

app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();
app.UseExceptionHandler("/error", createScopeForErrors: true);
if (!plainHttpAllowed)
{
    app.UseHsts();
    app.UseHttpsRedirection();
}
app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseWhen(ctx => !ctx.Request.Path.StartsWithSegments("/api") && !ctx.Request.Path.StartsWithSegments("/health"),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));

app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "StockFlow API v1"));
}

// Health (outside /api/v1, anonymous, no details): live = process up; ready = database reachable.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

app.MapControllers();

// Sign-out from the user menu: a form POST with antiforgery token.
app.MapPost("/sign-out", async (ISignInService signIn) =>
{
    await signIn.SignOutAsync();
    return Results.LocalRedirect("~/sign-in");
}).RequireAuthorization().WithMetadata(new Microsoft.AspNetCore.Antiforgery.RequireAntiforgeryTokenAttribute(), new StockFlow.Application.Account.AllowWithoutMfaAttribute())
    .ExcludeFromDescription();

app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

static async Task InitializeDatabaseAsync(WebApplication app)
{
    var config = app.Configuration;
    var migrate = config.GetValue("Database:MigrateOnStartup", false);
    // Demo users have a published password: never seeded outside Development and Testing.
    var seedDemo = config.GetValue("Seed:DemoData", app.Environment.IsDevelopment())
                   && (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"));
    // Demo business data (products, partners, documents in every status) through the real services: Development only.
    var seedBusiness = seedDemo && app.Environment.IsDevelopment()
                       && config.GetValue(StockFlow.Web.Hosting.DemoData.DemoBusinessDataSeeder.SettingKey, false);
    if (!migrate && !seedDemo) return;

    await using (var scope = app.Services.CreateAsyncScope())
    {
        if (migrate)
            await scope.ServiceProvider.GetRequiredService<StockFlowDbContext>().Database.MigrateAsync();
        if (seedDemo)
            await scope.ServiceProvider.GetRequiredService<DemoDataSeeder>().SeedAsync();
    }
    if (seedBusiness)
        await ActivatorUtilities.CreateInstance<StockFlow.Web.Hosting.DemoData.DemoBusinessDataSeeder>(app.Services).SeedAsync();
}

/// <summary>Exposed for WebApplicationFactory in integration tests.</summary>
public partial class Program;
