using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Reports;
using StockFlow.Application.Security;

namespace StockFlow.Api.Controllers.Admin;

/// <summary>Audit log (S-46, M2-07, AUD-03): read-only. AuditLog.View.</summary>
[Route(RoutePrefix + "audit-logs")]
[HasPermission(Permissions.AuditLogView)]
public sealed class AuditLogsController(IAuditLogService audit) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<ApiResponse<ListData<AuditLogListItemDto>>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] AuditLogFilter filter, [FromQuery] PageRequest page, CancellationToken ct) =>
        ListEnvelope(await audit.ListAsync(filter, page, ct));

    [HttpGet("{id:long}")]
    public async Task<IActionResult> Get(long id, CancellationToken ct) => OkEnvelope(await audit.GetAsync(id, ct));

    [HttpGet("options")]
    public async Task<IActionResult> Options(CancellationToken ct) => OkEnvelope(await audit.GetFilterOptionsAsync(ct));

    /// <summary>The whole filtered log as CSV (format=csv) or Excel (format=xlsx), up to 100,000 rows.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] AuditLogFilter filter, [FromQuery] string format = "csv", CancellationToken ct = default)
    {
        var file = await audit.ExportAsync(filter, ReportsController.ParseExportFormat(format), ct);
        return File(file.Content, file.ContentType, file.FileName);
    }
}
