using System.Security.Cryptography;
using System.Text;
using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Models;
using Alsav.ApiGateway.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Alsav.ApiGateway.Controllers.Internal;

[ApiController]
[Route("api/internal/v1/stocks")]
[ApiExplorerSettings(GroupName = "internal")]
public sealed class StocksReadController : ControllerBase
{
    public const string SecretHeaderName = "X-Internal-Secret";

    private const int DefaultLimit = 1000;
    private const int MaxLimit = 5000;

    private readonly StockCacheService _stockCache;
    private readonly StockCalculationService _calculationService;
    private readonly InternalApiSettings _settings;
    private readonly ILogger<StocksReadController> _logger;

    public StocksReadController(
        StockCacheService stockCache,
        StockCalculationService calculationService,
        IOptions<InternalApiSettings> settings,
        ILogger<StocksReadController> logger)
    {
        ArgumentNullException.ThrowIfNull(stockCache);
        ArgumentNullException.ThrowIfNull(calculationService);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _stockCache = stockCache;
        _calculationService = calculationService;
        _settings = settings.Value;
        _logger = logger;
    }

    [HttpGet("prepared")]
    [ProducesResponseType(typeof(StocksResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public ActionResult<StocksResponse> GetPreparedStocks(
        [FromQuery] string? article,
        [FromQuery] string? barcode,
        [FromQuery] string? name,
        [FromQuery] int limit = DefaultLimit,
        [FromQuery] int offset = 0)
    {
        if (!IsSecretValid())
        {
            _logger.LogWarning(
                "Rejected prepared stocks request with invalid internal secret. RemoteIp: {RemoteIp}.",
                HttpContext.Connection.RemoteIpAddress);

            return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        }

        var response = BuildResponse(
            _stockCache.GetAll(),
            _stockCache.GetLastUpdateTime(),
            article,
            barcode,
            name,
            limit,
            offset);

        _logger.LogDebug(
            "Prepared stocks requested. Total: {Total}, Returned: {Returned}, Offset: {Offset}, Limit: {Limit}.",
            response.Total,
            response.Data.Count,
            Math.Max(offset, 0),
            Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit));

        return Ok(response);
    }

    [HttpGet("calculated")]
    [ProducesResponseType(typeof(StocksResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<StocksResponse>> GetCalculatedStocks(
        [FromQuery] string? article,
        [FromQuery] string? barcode,
        [FromQuery] string? name,
        [FromQuery] string? warehouse,
        [FromQuery] int limit = DefaultLimit,
        [FromQuery] int offset = 0,
        CancellationToken ct = default)
    {
        if (!IsSecretValid())
        {
            _logger.LogWarning(
                "Rejected calculated stocks request with invalid internal secret. RemoteIp: {RemoteIp}.",
                HttpContext.Connection.RemoteIpAddress);

            return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        }

        var items = await _calculationService.CalculateAsync(warehouse, ct);
        var response = BuildResponse(
            items,
            DateTimeOffset.UtcNow,
            article,
            barcode,
            name,
            limit,
            offset);

        _logger.LogDebug(
            "Calculated stocks requested. Total: {Total}, Returned: {Returned}, Offset: {Offset}, Limit: {Limit}.",
            response.Total,
            response.Data.Count,
            Math.Max(offset, 0),
            Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit));

        return Ok(response);
    }

    private bool IsSecretValid()
    {
        if (!Request.Headers.TryGetValue(SecretHeaderName, out var values) || values.Count == 0)
        {
            return false;
        }

        var provided = values[0];
        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var expectedBytes = Encoding.UTF8.GetBytes(_settings.SecretKey);

        return CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }

    private static StocksResponse BuildResponse(
        IReadOnlyCollection<StockItem> items,
        DateTimeOffset lastUpdate,
        string? article,
        string? barcode,
        string? name,
        int limit,
        int offset)
    {
        var effectiveLimit = Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);
        var effectiveOffset = Math.Max(offset, 0);

        var hasFilters = !string.IsNullOrWhiteSpace(article)
            || !string.IsNullOrWhiteSpace(barcode)
            || !string.IsNullOrWhiteSpace(name);

        IEnumerable<StockItem> source = items;
        var total = items.Count;

        if (hasFilters)
        {
            var filtered = Filter(items, article, barcode, name);
            source = filtered;
            total = filtered.Count;
        }

        var page = source.Skip(effectiveOffset).Take(effectiveLimit).ToArray();
        return new StocksResponse(page, total, lastUpdate);
    }

    private static List<StockItem> Filter(
        IReadOnlyCollection<StockItem> items,
        string? article,
        string? barcode,
        string? name)
    {
        var result = new List<StockItem>(items.Count);

        foreach (var item in items)
        {
            if (!Matches(item.Article, article))
            {
                continue;
            }

            if (!Matches(item.Barcode, barcode))
            {
                continue;
            }

            if (!Matches(item.Name, name))
            {
                continue;
            }

            result.Add(item);
        }

        return result;
    }

    private static bool Matches(string value, string? filter)
    {
        return string.IsNullOrWhiteSpace(filter)
            || value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
