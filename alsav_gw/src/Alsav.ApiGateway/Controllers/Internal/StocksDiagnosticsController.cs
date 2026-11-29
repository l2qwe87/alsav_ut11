using System.Security.Cryptography;
using System.Text;
using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Data;
using Alsav.ApiGateway.Data.Entities;
using Alsav.ApiGateway.Models;
using Alsav.ApiGateway.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Alsav.ApiGateway.Controllers.Internal;

[ApiController]
[Route("api/internal/v1/diagnostics/stocks")]
[ApiExplorerSettings(GroupName = "internal")]
public sealed class StocksDiagnosticsController(
    GatewayDbContext db,
    StockCacheService stockCache,
    StockCalculationService calculationService,
    IOptions<InternalApiSettings> settings,
    IOptions<StockCalculationSettings> calculationSettings,
    ILogger<StocksDiagnosticsController> logger) : ControllerBase
{
    private const int DefaultLimit = 50;
    private const int MaxLimit = 200;

    [HttpGet]
    [ProducesResponseType(typeof(StockDiagnosticsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<StockDiagnosticsResponse>> GetDiagnostics(
        [FromQuery] string? warehouse,
        [FromQuery] string? article,
        [FromQuery] string? characteristic,
        [FromQuery] string? series,
        [FromQuery] string? barcode,
        [FromQuery] int limit = DefaultLimit,
        [FromQuery] int offset = 0,
        CancellationToken ct = default)
    {
        if (!IsSecretValid())
        {
            logger.LogWarning(
                "Rejected stock diagnostics request with invalid internal secret. RemoteIp: {RemoteIp}.",
                HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new ErrorResponse("Invalid or missing X-Internal-Secret header"));
        }

        var wh = string.IsNullOrWhiteSpace(warehouse) ? calculationSettings.Value.DefaultWarehouse : warehouse.Trim();
        var effectiveLimit = Math.Clamp(limit <= 0 ? DefaultLimit : limit, 1, MaxLimit);
        var effectiveOffset = Math.Max(0, offset);

        var snapshots = await db.StockSnapshots.AsNoTracking().Where(x => x.Warehouse == wh).ToListAsync(ct);
        var compositions = await db.ProductCompositions.AsNoTracking().Where(x => x.Warehouse == wh).ToListAsync(ct);
        var movements = await db.StockMovements.AsNoTracking().Where(x => x.Warehouse == wh).ToListAsync(ct);

        var explanation = await calculationService.ExplainAsync(wh, ct);
        var explanationsByKey = explanation.Data
            .Where(x => Matches(x.Article, article) && Matches(x.Characteristic, characteristic) && Matches(x.Series, series) && Matches(x.Barcode, barcode))
            .ToDictionary(x => Key(x.Article, x.Characteristic, x.Series), x => x, StringComparer.Ordinal);

        var preparedByKey = stockCache.GetAll()
            .Where(x => Matches(x.Article, article) && Matches(x.Characteristic, characteristic) && Matches(x.Series, series) && Matches(x.Barcode, barcode))
            .ToDictionary(x => x.CompositeKey, x => x, StringComparer.Ordinal);

        var snapshotsByKey = snapshots
            .Where(x => Matches(x.Article, article) && Matches(x.Characteristic, characteristic) && Matches(x.Series, series))
            .GroupBy(x => Key(x.Article, x.Characteristic, x.Series), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var movementsByKey = movements
            .Where(x => Matches(x.Article, article) && Matches(x.Characteristic, characteristic) && Matches(x.Series, series))
            .GroupBy(x => Key(x.Article, x.Characteristic, x.Series), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);

        var compositionsByKey = compositions
            .Where(x => Matches(x.ProductArticle, article) && Matches(x.ProductCharacteristic, characteristic) && Matches(x.ProductSeries, series)
                || Matches(x.ComponentArticle, article) && Matches(x.ComponentCharacteristic, characteristic) && Matches(x.ComponentSeries, series))
            .ToArray();

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in explanationsByKey.Keys) keys.Add(key);
        foreach (var key in preparedByKey.Keys) keys.Add(key);
        foreach (var key in snapshotsByKey.Keys) keys.Add(key);

        var items = keys
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(key => BuildItem(
                key,
                preparedByKey,
                explanationsByKey,
                snapshotsByKey,
                movementsByKey,
                compositionsByKey))
            .ToArray();

        var page = items.Skip(effectiveOffset).Take(effectiveLimit).ToArray();
        var response = new StockDiagnosticsResponse(
            wh,
            snapshots.Count == 0 ? (DateTimeOffset?)null : snapshots.Max(x => (DateTimeOffset?)x.SnapshotDate),
            stockCache.GetLastUpdateTime(),
            page,
            items.Length,
            effectiveLimit,
            effectiveOffset);

        logger.LogDebug(
            "Stock diagnostics requested. Warehouse: {Warehouse}, Total: {Total}, Returned: {Returned}.",
            wh,
            response.Total,
            response.Data.Count);

        return Ok(response);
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

    private static StockDiagnosticsItem BuildItem(
        string key,
        IReadOnlyDictionary<string, StockItem> preparedByKey,
        IReadOnlyDictionary<string, StockCalculationExplanationItem> explanationsByKey,
        IReadOnlyDictionary<string, StockSnapshotEntity[]> snapshotsByKey,
        IReadOnlyDictionary<string, StockMovementEntity[]> movementsByKey,
        IReadOnlyList<ProductCompositionEntity> compositions)
    {
        explanationsByKey.TryGetValue(key, out var explanation);
        preparedByKey.TryGetValue(key, out var prepared);
        snapshotsByKey.TryGetValue(key, out var snapshots);
        movementsByKey.TryGetValue(key, out var movements);

        var (article, characteristic, series) = ParseKey(key);
        var calculated = explanation?.CalculatedStock;
        var preparedStock = prepared?.Stock;
        decimal? difference = calculated.HasValue && preparedStock.HasValue ? calculated.Value - preparedStock.Value : (decimal?)null;
        var relatedCompositions = compositions
            .Where(x => Key(x.ProductArticle, x.ProductCharacteristic, x.ProductSeries) == key
                || Key(x.ComponentArticle, x.ComponentCharacteristic, x.ComponentSeries) == key)
            .ToArray();

        return new StockDiagnosticsItem(
            article,
            characteristic,
            series,
            key,
            preparedStock,
            calculated,
            difference,
            explanation?.IsCalculationRoot ?? false,
            explanation?.ExclusionReason,
            explanation?.Calculation,
            (snapshots ?? []).Select(ToSnapshot).ToArray(),
            relatedCompositions.Select(ToComposition).ToArray(),
            (movements ?? []).Select(ToMovement).ToArray());
    }

    private static StockDiagnosticsSnapshot ToSnapshot(StockSnapshotEntity x) => new(
        x.Id,
        x.SnapshotDate,
        x.Warehouse,
        x.Article,
        x.Characteristic,
        x.Series,
        x.Barcode,
        x.Name,
        x.Unit,
        x.Type,
        x.Price,
        x.ActiveOnSite,
        x.OnePackage,
        x.InStock,
        x.ReservedInWarehouse,
        x.ReservedForOrder,
        x.PaidUnsecuredDemand);

    private static StockDiagnosticsComposition ToComposition(ProductCompositionEntity x) => new(
        x.Id,
        x.Warehouse,
        x.ProductArticle,
        x.ProductCharacteristic,
        x.ProductSeries,
        x.ComponentArticle,
        x.ComponentCharacteristic,
        x.ComponentSeries,
        x.QuantityPerUnit,
        x.IsMaterial,
        x.IsSemiFinished);

    private static StockDiagnosticsMovement ToMovement(StockMovementEntity x) => new(
        x.Id,
        x.Period,
        x.Warehouse,
        x.Article,
        x.Characteristic,
        x.Series,
        x.InStockDelta,
        x.ReservedInWarehouseDelta,
        x.ReservedForOrderDelta,
        x.PaidUnsecuredDemandDelta);

    private static bool Matches(string value, string? filter)
    {
        return string.IsNullOrWhiteSpace(filter) || value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private static string Key(string article, string characteristic, string series)
    {
        return $"{article}|{characteristic}|{series}".Trim('|');
    }

    private static (string Article, string Characteristic, string Series) ParseKey(string key)
    {
        var parts = key.Split('|');
        return (
            parts.Length > 0 ? parts[0] : string.Empty,
            parts.Length > 1 ? parts[1] : string.Empty,
            parts.Length > 2 ? parts[2] : string.Empty);
    }
}
