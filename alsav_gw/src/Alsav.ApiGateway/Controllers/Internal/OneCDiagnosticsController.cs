using System.Security.Cryptography;
using System.Text;
using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Models;
using Alsav.ApiGateway.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Alsav.ApiGateway.Controllers.Internal;

[ApiController]
[Route("api/internal/v1/diagnostics/1c")]
[ApiExplorerSettings(GroupName = "internal")]
public sealed class OneCDiagnosticsController(
    OneCQueryService queryService,
    IOptions<InternalApiSettings> settings,
    ILogger<OneCDiagnosticsController> logger) : ControllerBase
{
    private const int DefaultLimit = 100;
    private const int MaxLimit = 500;

    [HttpGet("queries")]
    [ProducesResponseType(typeof(OneCQueryListResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public ActionResult<OneCQueryListResponse> GetQueries()
    {
        if (!IsSecretValid()) return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        return Ok(new OneCQueryListResponse(queryService.IsConfigured, queryService.GetQueries()));
    }

    [HttpGet("query/{name}")]
    [ProducesResponseType(typeof(OneCQueryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<OneCQueryResponse>> Execute(
        string name,
        [FromQuery] int limit = DefaultLimit,
        [FromQuery] int offset = 0,
        CancellationToken ct = default)
    {
        if (!IsSecretValid()) return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        if (!queryService.IsConfigured)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse("1C database diagnostics is not configured."));
        }

        var parameters = Request.Query
            .Where(x => !x.Key.Equals("limit", StringComparison.OrdinalIgnoreCase) && !x.Key.Equals("offset", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(x => x.Key, x => (string?)x.Value.ToString(), StringComparer.OrdinalIgnoreCase);

        var effectiveLimit = Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);
        var effectiveOffset = Math.Max(0, offset);

        try
        {
            var result = await queryService.ExecuteAsync(name, parameters, effectiveLimit, effectiveOffset, ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new ErrorResponse(ex.Message));
        }
        catch (NpgsqlException ex)
        {
            logger.LogError(ex, "1C query {QueryName} failed.", name);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse("1C database query failed."));
        }
    }

    private bool IsSecretValid()
    {
        if (!Request.Headers.TryGetValue(StocksReadController.SecretHeaderName, out var values) || values.Count == 0) return false;
        var provided = values[0];
        if (string.IsNullOrEmpty(provided)) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided),
            Encoding.UTF8.GetBytes(settings.Value.SecretKey));
    }
}
