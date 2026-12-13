using Microsoft.AspNetCore.Authorization;
using StockFlow.Application.Account;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;

namespace StockFlow.Api.Controllers.Admin;

/// <summary>Company settings (S-45, M2-08). GET: any signed-in user (read view); with Settings.Manage the edit model. PUT: Settings.Manage.</summary>
[Route(RoutePrefix + "settings")]
public sealed class SettingsController(ISettingsService settings, ISettingsAdminService admin, ICurrentUser user) : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) =>
        user.HasPermission(Permissions.SettingsManage) ? OkEnvelope(await admin.GetAsync(ct)) : OkEnvelope(await settings.GetAsync(ct));

    [HttpGet("options")]
    [HasPermission(Permissions.SettingsManage)]
    public IActionResult Options() => OkEnvelope(admin.GetOptions());

    [HttpPut]
    [HasPermission(Permissions.SettingsManage)]
    [ProducesResponseType<ApiResponse<SettingsUpdateResult>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(SettingsSaveRequest request, CancellationToken ct) =>
        OkEnvelope(await admin.UpdateAsync(request, ct), "Settings saved");

    /// <summary>Uploads a logo (PNG or SVG, ≤ 500 KB); send the returned path as logoBlobPath in PUT /settings.</summary>
    [HttpPost("logo")]
    [HasPermission(Permissions.SettingsManage)]
    [RequestSizeLimit(ISettingsAdminService.MaxLogoBytes + 64 * 1024)]
    public async Task<IActionResult> UploadLogo(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return OkEnvelope(new { logoBlobPath = await admin.UploadLogoAsync(buffer.ToArray(), file.FileName, ct) }, "Logo uploaded");
    }

    /// <summary>The current company logo (shell, sign-in page, PDFs). Anonymous; 404 when none is set.</summary>
    [HttpGet("logo")]
    [AllowAnonymous]
    public async Task<IActionResult> Logo(CancellationToken ct)
    {
        var logo = await admin.GetLogoAsync(ct);
        if (logo is null) return NotFound();
        Response.Headers.CacheControl = "public, max-age=300";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        return File(logo.Value.Content, logo.Value.ContentType);
    }
}
