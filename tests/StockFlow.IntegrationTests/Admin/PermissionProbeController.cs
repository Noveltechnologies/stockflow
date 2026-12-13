using Microsoft.AspNetCore.Mvc;
using StockFlow.Api.Controllers;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>Test-only: answers 200 when the caller holds the permission (IAuthorizationGuard), else 403 — for the M2-11 matrix.</summary>
[Route(RoutePrefix + "test-probe/permission")]
public sealed class PermissionProbeController(IAuthorizationGuard guard) : ApiControllerBase
{
    [HttpGet("{permission}")]
    public IActionResult Check(string permission)
    {
        guard.Require(permission);
        return OkEnvelope(permission);
    }
}
