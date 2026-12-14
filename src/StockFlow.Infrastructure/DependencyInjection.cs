using System.Net.Mime;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Domain.Common;
using StockFlow.Infrastructure.Email;
using StockFlow.Infrastructure.Identity;
using StockFlow.Infrastructure.Persistence;
using StockFlow.Infrastructure.Notifications;
using StockFlow.Infrastructure.Security;
using StockFlow.Infrastructure.Storage;
using StockFlow.Application.Settings;

namespace StockFlow.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "StockFlow";
    public const string AuthCookieName = "StockFlow.Auth";

    /// <param name="secureCookies">False only in Development/Testing (plain http); production cookies are Secure (SEC-05).</param>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration, bool secureCookies = true)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException(
                $"Connection string '{ConnectionStringName}' is not configured. " +
                "Set it with 'dotnet user-secrets --project src/StockFlow.Web' (development) or the ConnectionStrings__StockFlow environment variable.");

        services.AddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();
        services.AddScoped<AuditableEntityInterceptor>();
        services.AddDbContext<StockFlowDbContext>((sp, options) =>
        {
            options.UseSqlServer(connectionString, sql =>
            {
                sql.MigrationsAssembly(typeof(StockFlowDbContext).Assembly.FullName);
                sql.MigrationsHistoryTable("__EFMigrationsHistory", "setup");
                sql.EnableRetryOnFailure(maxRetryCount: 3);
            });
            options.AddInterceptors(sp.GetRequiredService<AuditableEntityInterceptor>());
        });
        services.AddScoped<IStockFlowDbContext>(sp => sp.GetRequiredService<StockFlowDbContext>());

        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<IPrincipalAccessor>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<IRequestContext, HttpRequestContext>();

        AddIdentity(services, secureCookies);

        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        // SEC-03: every authenticated policy also requires MFA for System Administrators (see MfaEnrolledHandler).
        services.AddScoped<IAuthorizationHandler, MfaEnrolledHandler>();
        services.Configure<AuthorizationOptions>(o =>
            o.DefaultPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().AddRequirements(MfaEnrolledRequirement.Instance).Build());
        services.AddScoped<ISignInService, SignInService>();
        services.AddScoped<ISessionRefreshTickets, SessionRefreshTickets>();
        services.AddScoped<IPublicUrlProvider, PublicUrlProvider>();
        // Email:Smtp (falls back to the older Smtp section); Development/Testing write emails to App_Data/emails.
        services.Configure<SmtpOptions>(configuration.GetSection(SmtpOptions.LegacySection));
        services.Configure<SmtpOptions>(configuration.GetSection(SmtpOptions.Section));
        services.AddScoped<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<ILogoStorage, FileSystemLogoStorage>();
        services.AddSingleton<StockFlow.Application.Transfers.ITransferNoteRenderer, StockFlow.Infrastructure.Documents.TransferNotePdf>(); // transfer note PDF (QuestPDF)
        services.AddHostedService<LowStockDigestWorker>();
        services.AddScoped<DemoDataSeeder>();
        services.AddSingleton<StockFlow.Application.Documents.IPdfDocumentRenderer, StockFlow.Infrastructure.Documents.QuestPdfDocumentRenderer>(); // ADR-0014

        services.AddHealthChecks().AddDbContextCheck<StockFlowDbContext>("database", tags: ["ready"]);
        return services;
    }

    private static void AddIdentity(IServiceCollection services, bool secureCookies)
    {
        services.AddAuthentication(o =>
            {
                o.DefaultScheme = IdentityConstants.ApplicationScheme;
                o.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();

        services.AddIdentityCore<ApplicationUser>(o =>
            {
                // SEC-01 password policy: 10+ characters with upper, lower and digit.
                o.Password.RequiredLength = 10;
                o.Password.RequireUppercase = true;
                o.Password.RequireLowercase = true;
                o.Password.RequireDigit = true;
                o.Password.RequireNonAlphanumeric = false;
                o.Password.RequiredUniqueChars = 1;
                // SEC-02 lockout: 15 minutes after 5 failed sign-ins.
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                o.Lockout.AllowedForNewUsers = true;
                o.User.RequireUniqueEmail = true;
                o.SignIn.RequireConfirmedAccount = false;
                // SEC-04: reset links expire after 1 hour and work once (security stamp changes on reset).
                o.Tokens.PasswordResetTokenProvider = ExpiringPasswordResetTokenProvider.ProviderName;
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<StockFlowDbContext>()
            .AddSignInManager<ApplicationSignInManager>()
            .AddDefaultTokenProviders()
            .AddTokenProvider<ExpiringPasswordResetTokenProvider>(ExpiringPasswordResetTokenProvider.ProviderName)
            // SEC-01: the 10,000 most common passwords are rejected.
            .AddPasswordValidator<CommonPasswordValidator>();

        // SEC-05: deactivation / security-stamp changes end sessions within 5 minutes.
        services.Configure<SecurityStampValidatorOptions>(o =>
        {
            o.ValidationInterval = TimeSpan.FromMinutes(5);
            o.OnRefreshingPrincipal = ctx =>
            {
                var authTime = ctx.CurrentPrincipal?.FindFirst(ApplicationSignInManager.AuthTimeClaim);
                if (authTime is not null && ctx.NewPrincipal?.Identity is System.Security.Claims.ClaimsIdentity identity
                    && !identity.HasClaim(c => c.Type == ApplicationSignInManager.AuthTimeClaim))
                    identity.AddClaim(new System.Security.Claims.Claim(authTime.Type, authTime.Value, authTime.ValueType));
                return Task.CompletedTask;
            };
        });

        services.ConfigureApplicationCookie(o =>
        {
            o.Cookie.Name = AuthCookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = secureCookies ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromMinutes(30); // idle timeout
            o.SlidingExpiration = true;
            o.LoginPath = "/sign-in";
            o.LogoutPath = "/sign-out";
            o.AccessDeniedPath = "/access-denied";
            o.ReturnUrlParameter = "returnUrl";
            o.Events.OnRedirectToLogin = ctx => IsApi(ctx.Request)
                ? WriteError(ctx.Response, ErrorCodes.Unauthenticated, "Sign in to continue.")
                : Redirect(ctx);
            o.Events.OnRedirectToAccessDenied = ctx => IsApi(ctx.Request)
                ? WriteError(ctx.Response, ErrorCodes.Forbidden, "You don't have permission to do this.")
                : Redirect(ctx);
            o.Events.OnValidatePrincipal = async ctx =>
            {
                if (ApplicationSignInManager.IsPastAbsoluteLifetime(ctx.Principal, DateTimeOffset.UtcNow))
                {
                    ctx.RejectPrincipal();
                    await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                    return;
                }
                await SecurityStampValidator.ValidatePrincipalAsync(ctx);
            };
        });
    }

    private static bool IsApi(HttpRequest request) => request.Path.StartsWithSegments("/api");

    private static Task Redirect(Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> ctx)
    {
        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    }

    private static Task WriteError(HttpResponse response, string code, string message)
    {
        response.StatusCode = ErrorCodes.HttpStatusFor(code);
        response.ContentType = MediaTypeNames.Application.Json;
        var body = ApiErrorResponse.From(code, message, null, response.HttpContext.TraceIdentifier);
        return response.WriteAsync(JsonSerializer.Serialize(body, JsonOptions));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
