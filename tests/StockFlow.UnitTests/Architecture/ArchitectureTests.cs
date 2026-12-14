using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application;
using StockFlow.Application.Abstractions;

namespace StockFlow.UnitTests.Architecture;

/// <summary>Layering rules from docs/Architecture.md; these fail the build when a feature module breaks them.</summary>
public class ArchitectureTests
{
    private static readonly Assembly Domain = typeof(StockFlow.Domain.Common.DomainException).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(DependencyInjection).Assembly;
    private static readonly Assembly Infrastructure = typeof(StockFlow.Infrastructure.DependencyInjection).Assembly;
    private static readonly Assembly Api = typeof(StockFlow.Api.Controllers.ApiControllerBase).Assembly;
    private static readonly Assembly Web = typeof(StockFlow.Web.Services.Fmt).Assembly;

    private static IEnumerable<string> References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(a => a.Name!);

    [Fact]
    public void Domain_references_no_other_project_or_framework_library()
    {
        var refs = References(Domain).ToList();
        Assert.DoesNotContain(refs, r => r.StartsWith("StockFlow.", StringComparison.Ordinal));
        Assert.DoesNotContain(refs, r => r.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.DoesNotContain(refs, r => r.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Application_does_not_reference_Infrastructure_Web_Api_or_SqlServer()
    {
        var refs = References(ApplicationAssembly).ToList();
        Assert.DoesNotContain("StockFlow.Infrastructure", refs);
        Assert.DoesNotContain("StockFlow.Web", refs);
        Assert.DoesNotContain("StockFlow.Api", refs);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.SqlServer", refs);
    }

    [Fact]
    public void Api_references_neither_Infrastructure_nor_Web()
    {
        var refs = References(Api).ToList();
        Assert.DoesNotContain("StockFlow.Infrastructure", refs);
        Assert.DoesNotContain("StockFlow.Web", refs);
    }

    [Fact]
    public void Api_controllers_do_not_depend_on_a_DbContext()
    {
        var offenders = Api.GetTypes()
            .Where(t => t.Name.EndsWith("Controller", StringComparison.Ordinal))
            .Where(t => t.GetConstructors().SelectMany(c => c.GetParameters()).Any(p => IsDbContext(p.ParameterType)))
            .Select(t => t.FullName).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Web_components_never_inject_a_DbContext()
    {
        var offenders = Web.GetTypes()
            .Where(t => typeof(IComponent).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(p => IsDbContext(p.PropertyType))
                .Select(p => $"{t.FullName}.{p.Name}"))
            .ToList();
        Assert.Empty(offenders);

        var razorOffenders = SourceFiles("src/StockFlow.Web/Components", "*.razor")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bDbContext\b|IStockFlowDbContext|StockFlowDbContext"))
            .ToList();
        Assert.Empty(razorOffenders);
    }

    /// <summary>
    /// String parameters take attribute text literally: <c>Search="_search"</c> passes the text "_search" (this emptied
    /// every order list once). A grid's Search must be bound with @.
    /// </summary>
    [Fact]
    public void Grid_search_is_bound_not_passed_as_a_literal_identifier()
    {
        var offenders = SourceFiles("src/StockFlow.Web/Components", "*.razor")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"<(SfDataGrid|MdGrid)\b[^>]*?\bSearch=""[A-Za-z_]\w*""")
                .Select(m => $"{Normalize(f)}: {m.Value[..Math.Min(80, m.Value.Length)]}"))
            .ToList();
        Assert.Empty(offenders);
    }

    private static bool IsDbContext(Type type) =>
        typeof(DbContext).IsAssignableFrom(type) || typeof(IStockFlowDbContext).IsAssignableFrom(type);

    /// <summary>
    /// Only the posting service (any folder named Inventory/Posting) may write the ledger and balances (BR-INV-02):
    /// StockTransactions.Add, InventoryBalances.Add/Update and ExecuteUpdate on those sets.
    /// </summary>
    [Fact]
    public void Only_the_posting_service_writes_ledger_and_balances()
    {
        var pattern = new Regex(
            @"(StockTransactions|InventoryBalances)\s*\.\s*(Add|AddRange|Update|UpdateRange)\s*\(" +
            @"|(StockTransactions|InventoryBalances)\b[^;]*?\.\s*ExecuteUpdate" +
            @"|Set\s*<\s*(StockTransaction|InventoryBalance)\s*>\s*\(\s*\)\s*\.\s*(Add|AddRange|Update|UpdateRange)\s*\(" +
            @"|Set\s*<\s*(StockTransaction|InventoryBalance)\s*>\s*\(\s*\)[^;]*?\.\s*ExecuteUpdate",
            RegexOptions.Singleline);

        var offenders = SourceFiles("src", "*.cs")
            .Where(f => !Normalize(f).Contains("/Inventory/Posting/", StringComparison.OrdinalIgnoreCase))
            .Where(f => !Normalize(f).Contains("/Migrations/", StringComparison.OrdinalIgnoreCase))
            .Where(f => pattern.IsMatch(File.ReadAllText(f)))
            .Select(Normalize)
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void Ledger_scan_pattern_catches_violations()
    {
        // Guards the guard: the regex used above must match the forbidden shapes.
        var pattern = new Regex(@"(StockTransactions|InventoryBalances)\b[^;]*?\.\s*ExecuteUpdate", RegexOptions.Singleline);
        Assert.Matches(pattern, "await db.InventoryBalances.Where(b => b.ProductId == id)\n    .ExecuteUpdateAsync(s => s.SetProperty(b => b.QuantityOnHand, 0));");
        Assert.DoesNotMatch(pattern, "var x = db.InventoryBalances.Where(b => b.ProductId == id); await other.ExecuteUpdateAsync();");
    }

    [Fact]
    public void Every_Application_Service_class_is_registered_against_its_interfaces()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        var missing = ApplicationAssembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.Name.EndsWith("Service", StringComparison.Ordinal))
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.Namespace?.StartsWith("StockFlow.Application", StringComparison.Ordinal) == true)
                .Where(i => !services.Any(d => d.ServiceType == i && d.Lifetime == ServiceLifetime.Scoped))
                .Select(i => $"{t.Name} as {i.Name}"))
            .ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public async Task Service_calls_from_outside_run_in_their_own_operation_scope()
    {
        var services = new ServiceCollection();
        services.AddScoped<StockFlow.Application.Common.OperationScopeMarker>();
        services.AddConventionalServices(typeof(ArchitectureTests).Assembly);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();

        var probe = scope.ServiceProvider.GetRequiredService<StockFlow.Application.ArchitectureProbe.IProbeService>();

        Assert.IsNotType<StockFlow.Application.ArchitectureProbe.ProbeService>(probe);                // proxy
        Assert.Equal(1, await probe.CountAsync());            // ran inside an operation scope
        Assert.Equal(1, probe.Value());
        await Assert.ThrowsAsync<InvalidOperationException>(probe.FailAsync);  // exceptions are not wrapped
    }

    [Fact]
    public void Domain_entities_do_not_expose_public_status_setters()
    {
        // Entities only (records such as InvalidTransitionDetails have init-only Status members).
        var offenders = Domain.GetTypes()
            .Where(t => typeof(StockFlow.Domain.Common.ICreationAudited).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties().Where(p => p.Name == "Status" && p.SetMethod is { IsPublic: true }).Select(_ => t.Name))
            .ToList();
        Assert.Empty(offenders);
    }

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static IEnumerable<string> SourceFiles(string relativeDir, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot, relativeDir), pattern, SearchOption.AllDirectories)
            .Where(f => !Normalize(f).Contains("/obj/") && !Normalize(f).Contains("/bin/"));

    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StockFlow.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("StockFlow.sln not found above " + AppContext.BaseDirectory);
    }
}
