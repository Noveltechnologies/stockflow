using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using StockFlow.Application.Settings;

namespace StockFlow.Infrastructure.Storage;

/// <summary>
/// Stores company logos under a configurable folder (<c>Storage:LogoFolder</c>, default "App_Data/logos" under the
/// content root). LogoBlobPath values look like "logos/logo-{guid}.png"; anything else is rejected (no traversal).
/// </summary>
public sealed partial class FileSystemLogoStorage(IConfiguration configuration, IHostEnvironment environment) : ILogoStorage
{
    [GeneratedRegex(@"^logos/logo-[0-9a-f]{32}\.(png|svg)$")]
    private static partial Regex ValidPath();

    private string Folder
    {
        get
        {
            var folder = configuration["Storage:LogoFolder"];
            if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine("App_Data", "logos");
            return Path.IsPathRooted(folder) ? folder : Path.Combine(environment.ContentRootPath, folder);
        }
    }

    public async Task<string> SaveAsync(byte[] content, string extension, CancellationToken cancellationToken = default)
    {
        extension = extension.ToLowerInvariant();
        if (extension is not (".png" or ".svg")) throw new ArgumentException("Only .png and .svg logos are stored.", nameof(extension));
        Directory.CreateDirectory(Folder);
        var name = $"logo-{Guid.NewGuid():N}{extension}";
        await File.WriteAllBytesAsync(Path.Combine(Folder, name), content, cancellationToken);
        return "logos/" + name;
    }

    public bool Exists(string path) => ValidPath().IsMatch(path) && File.Exists(FullPath(path));

    public async Task<(byte[] Content, string ContentType)?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!Exists(path)) return null;
        var bytes = await File.ReadAllBytesAsync(FullPath(path), cancellationToken);
        return (bytes, path.EndsWith(".svg", StringComparison.Ordinal) ? "image/svg+xml" : "image/png");
    }

    private string FullPath(string path) => Path.Combine(Folder, path["logos/".Length..]);
}
