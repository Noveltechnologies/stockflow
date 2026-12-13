using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application.Common;

namespace StockFlow.Api.Controllers;

[Route(RoutePrefix + "system")]
public sealed class SystemController(IWebHostEnvironment env, TimeProvider clock) : ApiControllerBase
{
    public sealed record SystemInfo(string Application, string Version, string Environment, DateTime ServerTimeUtc);

    /// <summary>Basic application info (anonymous).</summary>
    [HttpGet("info")]
    [AllowAnonymous]
    [ProducesResponseType<ApiResponse<SystemInfo>>(StatusCodes.Status200OK)]
    public IActionResult Info()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
        return OkEnvelope(new SystemInfo("StockFlow", version, env.EnvironmentName, clock.GetUtcNow().UtcDateTime));
    }
}
