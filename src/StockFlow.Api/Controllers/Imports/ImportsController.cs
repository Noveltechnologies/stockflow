using StockFlow.Application.Common;
using StockFlow.Application.Imports;
using StockFlow.Application.Security;
using StockFlow.Domain.Common;

namespace StockFlow.Api.Controllers.Imports;

/// <summary>CSV import (M3-09, S-41, BR-MD-10). Opening stock additionally needs Inventory.OpeningStock (checked by the service).</summary>
[Route(RoutePrefix + "imports")]
public sealed class ImportsController(IImportService imports) : ApiControllerBase
{
    /// <summary>Importable entities in the required order, with template columns.</summary>
    [HttpGet]
    [HasPermission(Permissions.ImportRun)]
    public async Task<IActionResult> Entities(CancellationToken cancellationToken) => OkEnvelope(await imports.GetEntitiesAsync(cancellationToken));

    /// <summary>CSV template (UTF-8, header row only).</summary>
    [HttpGet("templates/{entity}")]
    [HasPermission(Permissions.ImportRun)]
    public async Task<IActionResult> Template(string entity, CancellationToken cancellationToken)
    {
        var file = await imports.GetTemplateAsync(entity, cancellationToken);
        return File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>Validates every row (multipart field "file"); nothing is saved.</summary>
    [HttpPost("{entity}/dry-run")]
    [HasPermission(Permissions.ImportRun)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ImportCsvReader.MaxBytes + 64 * 1024)]
    public async Task<IActionResult> DryRun(string entity, IFormFile? file, CancellationToken cancellationToken) =>
        OkEnvelope(await imports.DryRunAsync(entity, await ReadAsync(file, cancellationToken), cancellationToken));

    /// <summary>Validates again and imports all rows in one transaction, or nothing (400 with row errors).</summary>
    [HttpPost("{entity}/commit")]
    [HasPermission(Permissions.ImportRun)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(ImportCsvReader.MaxBytes + 64 * 1024)]
    public async Task<IActionResult> Commit(string entity, IFormFile? file, CancellationToken cancellationToken)
    {
        var result = await imports.CommitAsync(entity, await ReadAsync(file, cancellationToken), cancellationToken);
        return OkEnvelope(result, $"{result.Created} records imported");
    }

    private static async Task<byte[]> ReadAsync(IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0) throw AppException.Validation("file", "Choose a CSV file to upload.");
        if (file.Length > ImportCsvReader.MaxBytes) throw AppException.Validation("file", "The file is larger than 10 MB.");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream, cancellationToken);
        return stream.ToArray();
    }
}
