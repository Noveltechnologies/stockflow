using StockFlow.Application.Settings;

namespace StockFlow.Web.Services;

/// <summary>Shell access to company settings that never throws (the shell must render even if the database is down).</summary>
public interface ISettingsServiceAccessor
{
    Task<string> GetCompanyNameAsync();
    /// <summary>Company name and whether a logo is set (shell and sign-in pages show /api/v1/settings/logo then).</summary>
    Task<ShellBrand> GetBrandAsync();
    Task<CompanySettingDto?> TryGetAsync();
}

public sealed class SettingsServiceAccessor(ISettingsService settings, ILogger<SettingsServiceAccessor> logger) : ISettingsServiceAccessor
{
    public async Task<string> GetCompanyNameAsync() => (await TryGetAsync())?.CompanyName is { Length: > 0 } name ? name : "StockFlow";

    public async Task<ShellBrand> GetBrandAsync()
    {
        var settings = await TryGetAsync();
        return new ShellBrand(settings?.CompanyName is { Length: > 0 } name ? name : "StockFlow", !string.IsNullOrWhiteSpace(settings?.LogoBlobPath));
    }

    public async Task<CompanySettingDto?> TryGetAsync()
    {
        try
        {
            return await settings.GetAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Company settings could not be loaded");
            return null;
        }
    }
}

public sealed record ShellBrand(string CompanyName, bool HasLogo);
