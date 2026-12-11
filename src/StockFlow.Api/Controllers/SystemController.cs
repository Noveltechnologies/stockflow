using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application.Common;

namespace StockFlow.Api.Controllers;

[ApiController]
[Route("api/v1/system")]
public sealed class SystemController(IWebHostEnvironment env, TimeProvider clock) : ControllerBase
{
    public sealed record SystemInfo(string Application, string Version, string Environment, DateTime ServerTimeUtc);

    /// <summary>Basic application info. Used by the web front end to verify API connectivity.</summary>
    [HttpGet("info")]
    public ActionResult<ApiResponse<SystemInfo>> Info()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
        return Ok(ApiResponse<SystemInfo>.Ok(
            new SystemInfo("StockFlow", version, env.EnvironmentName, clock.GetUtcNow().UtcDateTime)));
    }
}
