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
    private const int DefaultExplanationLimit = 100;
    private const int MaxExplanationLimit = 500;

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

    [HttpGet("difference")]
    [ProducesResponseType(typeof(StocksDifferenceResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<StocksDifferenceResponse>> GetStocksDifference(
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
                "Rejected stocks difference request with invalid internal secret. RemoteIp: {RemoteIp}.",
                HttpContext.Connection.RemoteIpAddress);

            return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        }

        var prepared = _stockCache.GetAll();
        var preparedLastUpdate = _stockCache.GetLastUpdateTime();
        var calculated = await _calculationService.CalculateAsync(warehouse, ct);
        var calculatedAt = DateTimeOffset.UtcNow;

        var response = BuildDifferenceResponse(
            prepared,
            calculated,
            preparedLastUpdate,
            calculatedAt,
            article,
            barcode,
            name,
            limit,
            offset);

        _logger.LogDebug(
            "Stocks difference requested. Prepared: {PreparedCount}, Calculated: {CalculatedCount}, Differences: {DifferenceCount}, Returned: {Returned}, Offset: {Offset}, Limit: {Limit}.",
            prepared.Count,
            calculated.Count,
            response.Total,
            response.Data.Count,
            Math.Max(offset, 0),
            Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit));

        return Ok(response);
    }

    [HttpGet("explanation")]
    [ProducesResponseType(typeof(StockCalculationExplanationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<StockCalculationExplanationResponse>> GetCalculationExplanation(
        [FromQuery] string? article,
        [FromQuery] string? characteristic,
        [FromQuery] string? series,
        [FromQuery] string? warehouse,
        [FromQuery] int limit = DefaultExplanationLimit,
        [FromQuery] int offset = 0,
        CancellationToken ct = default)
    {
        if (!IsSecretValid())
        {
            _logger.LogWarning(
                "Rejected calculation explanation request with invalid internal secret. RemoteIp: {RemoteIp}.",
                HttpContext.Connection.RemoteIpAddress);

            return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        }

        var effectiveLimit = Math.Clamp(limit <= 0 ? DefaultExplanationLimit : limit, 1, MaxExplanationLimit);
        var effectiveOffset = Math.Max(offset, 0);
        var result = await _calculationService.ExplainAsync(warehouse, ct);

        var hasFilters = !string.IsNullOrWhiteSpace(article)
            || !string.IsNullOrWhiteSpace(characteristic)
            || !string.IsNullOrWhiteSpace(series);

        IEnumerable<StockCalculationExplanationItem> source = result.Data;
        var total = result.Total;

        if (hasFilters)
        {
            var filtered = result.Data
                .Where(x => Matches(x.Article, article)
                    && Matches(x.Characteristic, characteristic)
                    && Matches(x.Series, series))
                .ToArray();
            source = filtered;
            total = filtered.Length;
        }

        var page = source.Skip(effectiveOffset).Take(effectiveLimit).ToArray();

        _logger.LogDebug(
            "Calculation explanation requested. Total: {Total}, Returned: {Returned}, Offset: {Offset}, Limit: {Limit}.",
            total,
            page.Length,
            effectiveOffset,
            effectiveLimit);

        return Ok(new StockCalculationExplanationResponse(
            result.Warehouse,
            result.SnapshotDate,
            page,
            total,
            effectiveLimit,
            effectiveOffset));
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

    private static StocksDifferenceResponse BuildDifferenceResponse(
        IReadOnlyCollection<StockItem> prepared,
        IReadOnlyCollection<StockItem> calculated,
        DateTimeOffset preparedLastUpdate,
        DateTimeOffset calculatedAt,
        string? article,
        string? barcode,
        string? name,
        int limit,
        int offset)
    {
        var effectiveLimit = Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);
        var effectiveOffset = Math.Max(offset, 0);

        var preparedByKey = new Dictionary<string, StockItem>(StringComparer.Ordinal);
        foreach (var item in prepared)
        {
            preparedByKey[item.CompositeKey] = item;
        }

        var calculatedByKey = new Dictionary<string, StockItem>(StringComparer.Ordinal);
        foreach (var item in calculated)
        {
            if (calculatedByKey.TryGetValue(item.CompositeKey, out var existing))
            {
                existing.Stock += item.Stock;
                continue;
            }

            calculatedByKey.Add(item.CompositeKey, item);
        }

        var keys = new HashSet<string>(preparedByKey.Keys, StringComparer.Ordinal);
        keys.UnionWith(calculatedByKey.Keys);

        var differences = new List<StockDifferenceItem>();
        foreach (var key in keys)
        {
            var hasPrepared = preparedByKey.TryGetValue(key, out var preparedItem);
            var hasCalculated = calculatedByKey.TryGetValue(key, out var calculatedItem);
            var preparedStock = hasPrepared ? preparedItem!.Stock : (decimal?)null;
            var calculatedStock = hasCalculated ? calculatedItem!.Stock : (decimal?)null;
            var difference = (calculatedStock ?? 0m) - (preparedStock ?? 0m);

            if (hasPrepared && hasCalculated && difference == 0m)
            {
                continue;
            }

            var source = calculatedItem ?? preparedItem!;
            differences.Add(new StockDifferenceItem(
                source.Article,
                source.Characteristic,
                source.Series,
                source.Barcode,
                source.Unit,
                source.Name,
                source.Type,
                source.Price,
                preparedStock,
                calculatedStock,
                difference));
        }

        var hasFilters = !string.IsNullOrWhiteSpace(article)
            || !string.IsNullOrWhiteSpace(barcode)
            || !string.IsNullOrWhiteSpace(name);

        IEnumerable<StockDifferenceItem> sourceItems = differences;
        var total = differences.Count;

        if (hasFilters)
        {
            var filtered = differences
                .Where(x => Matches(x.Article, article)
                    && Matches(x.Barcode, barcode)
                    && Matches(x.Name, name))
                .ToArray();
            sourceItems = filtered;
            total = filtered.Length;
        }

        var page = sourceItems.Skip(effectiveOffset).Take(effectiveLimit).ToArray();
        return new StocksDifferenceResponse(
            page,
            total,
            prepared.Count,
            calculated.Count,
            preparedLastUpdate,
            calculatedAt);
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
