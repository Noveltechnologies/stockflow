using System.Text.RegularExpressions;

namespace StockFlow.UnitTests.Architecture;

/// <summary>
/// Keeps .env.example and docker-compose.yml in step: every documented setting reaches the containers, and every
/// variable compose reads is documented, with the same default in both files.
/// </summary>
public partial class EnvironmentFileTests
{
    [Fact]
    public void Every_setting_in_env_example_is_used_by_docker_compose()
    {
        var compose = ComposeVariables();
        var missing = EnvExample().Keys.Where(k => !compose.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "In .env.example but not used in docker-compose.yml: " + string.Join(", ", missing));
    }

    [Fact]
    public void Every_variable_docker_compose_reads_is_documented_in_env_example()
    {
        var documented = EnvExample();
        var missing = ComposeVariables().Keys.Where(k => !documented.ContainsKey(k)).ToList();
        Assert.True(missing.Count == 0, "Used in docker-compose.yml but not in .env.example: " + string.Join(", ", missing));
    }

    [Fact]
    public void Env_example_values_match_the_docker_compose_defaults()
    {
        var documented = EnvExample();
        var mismatches = ComposeVariables()
            .Where(v => documented.TryGetValue(v.Key, out var value) && v.Value.Any(d => d != value))
            .Select(v => $"{v.Key}: .env.example '{documented[v.Key]}', compose '{string.Join("' / '", v.Value)}'")
            .ToList();
        Assert.True(mismatches.Count == 0, "Defaults differ: " + string.Join("; ", mismatches));
    }

    private static Dictionary<string, string> EnvExample() =>
        File.ReadAllLines(Path.Combine(RepoRoot, ".env.example"))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('=', 2))
            .ToDictionary(p => p[0], p => p.Length > 1 ? p[1] : "");

    /// <summary>Variable name → the defaults compose gives it (<c>${NAME:-default}</c>).</summary>
    private static Dictionary<string, List<string>> ComposeVariables() =>
        ComposeVariable().Matches(File.ReadAllText(Path.Combine(RepoRoot, "docker-compose.yml")))
            .GroupBy(m => m.Groups["name"].Value)
            .ToDictionary(g => g.Key, g => g.Select(m => m.Groups["default"].Value).Distinct().ToList());

    [GeneratedRegex(@"(?<!\$)\$\{(?<name>[A-Z0-9_]+)(:-(?<default>[^}]*))?\}")]
    private static partial Regex ComposeVariable();

    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "StockFlow.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("StockFlow.sln not found above " + AppContext.BaseDirectory);
    }
}
