using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Api.Filters;
using StockFlow.Application.Common;

namespace StockFlow.Api.Controllers;

/// <summary>
/// Base for every /api/v1 controller: signed-in users only, JSON, envelope helpers. Controllers stay thin:
/// bind the request, call one application service method, wrap the result. Errors are thrown by services
/// (AppException) and turned into the error envelope by the global exception handler.
/// </summary>
[ApiController]
[Authorize]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    public const string RoutePrefix = "api/v1/";

    /// <summary>The validated Idempotency-Key of an action marked [RequiresIdempotencyKey].</summary>
    protected Guid IdempotencyKey => HttpContext.GetIdempotencyKey();

    /// <summary>200 with <c>{ success: true, message, data }</c>.</summary>
    protected OkObjectResult OkEnvelope<T>(T data, string? message = null) => Ok(ApiResponse.Ok(data, message));

    /// <summary>200 with <c>data: { items, page, pageSize, totalCount }</c>.</summary>
    protected OkObjectResult ListEnvelope<T>(PagedResult<T> page, string? message = null) => Ok(ApiResponse.List(page, message));

    /// <summary>201 with Location header and the envelope.</summary>
    protected CreatedResult CreatedEnvelope<T>(string location, T data, string? message = null) => Created(location, ApiResponse.Ok(data, message));
}
