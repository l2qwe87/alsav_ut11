using Alsav.ApiGateway.Configuration;
using Alsav.ApiGateway.Data;
using Alsav.ApiGateway.Data.Entities;
using Alsav.ApiGateway.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Alsav.ApiGateway.Services;

public sealed class StockCalculationService(
    IServiceScopeFactory scopeFactory,
    IOptions<StockCalculationSettings> settings,
    ILogger<StockCalculationService> logger)
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly StockCalculationSettings _settings = settings.Value;
    private readonly ILogger<StockCalculationService> _logger = logger;

    public async Task<bool> HasRawDataAsync(string? warehouse, CancellationToken ct)
    {
        var wh = string.IsNullOrWhiteSpace(warehouse) ? _settings.DefaultWarehouse : warehouse.Trim();
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var hasSnapshots = await db.StockSnapshots.AsNoTracking().AnyAsync(x => x.Warehouse == wh, ct);
        if (!hasSnapshots) return false;
        return await db.StockMovements.AsNoTracking().AnyAsync(x => x.Warehouse == wh, ct);
    }

    public async Task<IReadOnlyList<StockItem>> CalculateAsync(string? warehouse, CancellationToken ct)
    {
        var data = await LoadDataAsync(warehouse, ct);
        if (data.Snapshots.Count == 0) return [];

        var result = new List<StockItem>(data.Snapshots.Count);
        foreach (var s in data.Snapshots)
        {
            var pk = Key(s.Article, s.Characteristic, s.Series);
            if (!HasComposition(pk, data.CompositionsByProduct) && !IsOnePackageRoot(s)) continue;

            var canBuild = Math.Max(0m, CanBuild(pk, data.Raw, data.CompositionsByProduct));

            result.Add(new StockItem
            {
                Series = s.Series,
                Barcode = s.Barcode,
                Article = s.Article,
                Unit = s.Unit,
                Name = s.Name,
                Characteristic = s.Characteristic,
                Price = s.Price,
                Type = s.Type,
                Stock = canBuild
            });
        }

        _logger.LogDebug("Calculated stocks for warehouse {Warehouse}: {Count} items.", data.Warehouse, result.Count);
        return result;
    }

    public async Task<StockCalculationExplanationResponse> ExplainAsync(string? warehouse, CancellationToken ct)
    {
        var data = await LoadDataAsync(warehouse, ct);
        var snapshotDate = data.Snapshots.Count == 0
            ? null
            : data.Snapshots.Max(x => (DateTimeOffset?)x.SnapshotDate);

        var snapshotsByKey = new Dictionary<string, StockSnapshotEntity>(StringComparer.Ordinal);
        foreach (var snapshot in data.Snapshots)
        {
            snapshotsByKey[Key(snapshot.Article, snapshot.Characteristic, snapshot.Series)] = snapshot;
        }

        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var snapshot in data.Snapshots)
        {
            roots.Add(Key(snapshot.Article, snapshot.Characteristic, snapshot.Series));
        }

        foreach (var key in data.CompositionsByProduct.Keys)
        {
            roots.Add(key);
        }

        var items = new List<StockCalculationExplanationItem>(roots.Count);
        foreach (var key in roots.OrderBy(x => x, StringComparer.Ordinal))
        {
            var node = BuildNode(
                key,
                data.Raw,
                data.CompositionsByProduct,
                snapshotsByKey,
                new Dictionary<string, StockCalculationNode>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal));

            snapshotsByKey.TryGetValue(key, out var snapshot);
            var hasComposition = HasComposition(key, data.CompositionsByProduct);
            var isRoot = hasComposition || snapshot is not null && IsOnePackageRoot(snapshot);
            if (!isRoot)
            {
                node = node with
                {
                    EffectiveAvailable = 0m,
                    FromSelf = 0m,
                    FromComponents = 0m,
                    CanBuild = 0m
                };
            }

            var (article, characteristic, series) = ParseKey(key);

            items.Add(new StockCalculationExplanationItem(
                snapshot?.Article ?? article,
                snapshot?.Characteristic ?? characteristic,
                snapshot?.Series ?? series,
                snapshot?.Barcode ?? string.Empty,
                snapshot?.Name ?? string.Empty,
                snapshot?.Unit ?? string.Empty,
                snapshot?.Type ?? string.Empty,
                snapshot?.Price ?? 0m,
                isRoot ? node.CanBuild : 0m,
                snapshot?.ActiveOnSite,
                snapshot?.OnePackage,
                isRoot,
                GetExclusionReason(snapshot, hasComposition),
                node));
        }

        _logger.LogDebug("Explained calculation for warehouse {Warehouse}: {Count} items.", data.Warehouse, items.Count);
        return new StockCalculationExplanationResponse(
            data.Warehouse,
            snapshotDate,
            items,
            items.Count,
            0,
            0);
    }

    private async Task<CalculationData> LoadDataAsync(string? warehouse, CancellationToken ct)
    {
        var wh = string.IsNullOrWhiteSpace(warehouse) ? _settings.DefaultWarehouse : warehouse.Trim();
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();

        var snapshots = await db.StockSnapshots.AsNoTracking()
            .Where(x => x.Warehouse == wh)
            .ToListAsync(ct);
        var movements = await db.StockMovements.AsNoTracking()
            .Where(x => x.Warehouse == wh)
            .ToListAsync(ct);
        var compositions = await db.ProductCompositions.AsNoTracking()
            .Where(x => x.Warehouse == wh)
            .ToListAsync(ct);

        var deltas = movements
            .GroupBy(x => Key(x.Article, x.Characteristic, x.Series))
            .ToDictionary(g => g.Key, g => new Delta(
                g.Sum(x => x.InStockDelta),
                g.Sum(x => x.ReservedInWarehouseDelta),
                g.Sum(x => x.ReservedForOrderDelta),
                g.Sum(x => x.PaidUnsecuredDemandDelta)));

        var raw = new Dictionary<string, RawState>(StringComparer.Ordinal);
        foreach (var s in snapshots)
        {
            var k = Key(s.Article, s.Characteristic, s.Series);
            deltas.TryGetValue(k, out var d);
            raw[k] = new RawState(
                s.InStock + d.InStock,
                s.ReservedInWarehouse + d.ResWh,
                s.ReservedForOrder + d.ResOrd,
                s.PaidUnsecuredDemand + d.Demand);
        }

        var compsByProduct = compositions
            .Where(c => c.QuantityPerUnit > 0)
            .GroupBy(c => Key(c.ProductArticle, c.ProductCharacteristic, c.ProductSeries))
            .ToDictionary(g => g.Key, g => g.ToList());

        return new CalculationData(wh, snapshots, raw, compsByProduct);
    }

    private static decimal CanBuild(
        string productKey,
        Dictionary<string, RawState> raw,
        Dictionary<string, List<ProductCompositionEntity>> compsByProduct)
    {
        var memo = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        return CanBuild(productKey, raw, compsByProduct, memo, visiting);
    }

    private static decimal CanBuild(
        string productKey,
        Dictionary<string, RawState> raw,
        Dictionary<string, List<ProductCompositionEntity>> compsByProduct,
        Dictionary<string, decimal> memo,
        HashSet<string> visiting)
    {
        if (memo.TryGetValue(productKey, out var cached))
        {
            return cached;
        }

        if (!visiting.Add(productKey))
        {
            return 0m;
        }

        var self = GetRawState(raw, productKey);
        var selfAvailable = self.Available;
        var selfDemand = self.Demand;

        decimal result;
        if (compsByProduct.TryGetValue(productKey, out var components) && components.Count > 0)
        {
            decimal? minBuild = null;
            foreach (var c in components)
            {
                var ck = Key(c.ComponentArticle, c.ComponentCharacteristic, c.ComponentSeries);
                var componentEffective = GetEffectiveAvailable(ck, raw, compsByProduct, visiting);
                var perUnit = c.QuantityPerUnit;
                var can = perUnit <= 0 ? 0m : Math.Floor((componentEffective - GetDemand(ck, raw)) / perUnit);
                if (can < 0) can = 0;
                minBuild = minBuild.HasValue ? Math.Min(minBuild.Value, can) : can;
            }

            var fromComponents = minBuild ?? 0m;
            var fromSelf = Math.Floor(selfAvailable - selfDemand);
            if (fromSelf < 0) fromSelf = 0;
            result = fromSelf + fromComponents;
        }
        else
        {
            result = Math.Floor(selfAvailable - selfDemand);
            if (result < 0) result = 0;
        }

        visiting.Remove(productKey);
        memo[productKey] = result;
        return result;
    }

    private static decimal GetEffectiveAvailable(
        string key,
        Dictionary<string, RawState> raw,
        Dictionary<string, List<ProductCompositionEntity>> compsByProduct,
        HashSet<string> visiting)
    {
        var self = GetRawState(raw, key);
        if (compsByProduct.TryGetValue(key, out var components) && components.Count > 0)
        {
            decimal? minBuild = null;
            foreach (var c in components)
            {
                var ck = Key(c.ComponentArticle, c.ComponentCharacteristic, c.ComponentSeries);
                var componentEffective = GetEffectiveAvailable(ck, raw, compsByProduct, visiting);
                var perUnit = c.QuantityPerUnit;
                var can = perUnit <= 0 ? 0m : Math.Floor((componentEffective - GetDemand(ck, raw)) / perUnit);
                if (can < 0) can = 0;
                minBuild = minBuild.HasValue ? Math.Min(minBuild.Value, can) : can;
            }

            var fromComponents = minBuild ?? 0m;
            return self.Available + fromComponents;
        }

        return self.Available;
    }

    private static decimal GetDemand(string key, Dictionary<string, RawState> raw)
    {
        return GetRawState(raw, key).Demand;
    }

    private static StockCalculationNode BuildNode(
        string key,
        Dictionary<string, RawState> raw,
        Dictionary<string, List<ProductCompositionEntity>> compsByProduct,
        Dictionary<string, StockSnapshotEntity> snapshotsByKey,
        Dictionary<string, StockCalculationNode> memo,
        HashSet<string> visiting)
    {
        if (memo.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (!visiting.Add(key))
        {
            return CreateNode(
                key: key,
                raw: raw,
                snapshotsByKey: snapshotsByKey,
                hasComposition: HasComposition(key, compsByProduct),
                quantityPerUnit: 1m,
                effectiveAvailable: 0m,
                fromSelf: 0m,
                fromComponents: 0m,
                cycleDetected: true,
                components: []);
        }

        var state = GetRawState(raw, key);
        var children = new List<StockCalculationNode>();
        decimal? minBuild = null;

        if (compsByProduct.TryGetValue(key, out var components) && components.Count > 0)
        {
            foreach (var c in components)
            {
                var ck = Key(c.ComponentArticle, c.ComponentCharacteristic, c.ComponentSeries);
                var child = BuildEffectiveNode(ck, raw, compsByProduct, snapshotsByKey, visiting);
                var perUnit = c.QuantityPerUnit;
                var can = perUnit <= 0 ? 0m : Math.Max(0m, Math.Floor((child.EffectiveAvailable - child.RawDemand) / perUnit));
                child = child with { QuantityPerUnit = perUnit, CanBuild = can };
                children.Add(child);
                minBuild = minBuild.HasValue ? Math.Min(minBuild.Value, can) : can;
            }
        }

        var fromComponents = minBuild ?? 0m;
        var fromSelf = Math.Max(0m, Math.Floor(state.Available - state.Demand));
        var canBuild = fromSelf + fromComponents;

        var node = CreateNode(
            key: key,
            raw: raw,
            snapshotsByKey: snapshotsByKey,
            hasComposition: HasComposition(key, compsByProduct),
            quantityPerUnit: 1m,
            effectiveAvailable: canBuild,
            fromSelf: fromSelf,
            fromComponents: fromComponents,
            cycleDetected: false,
            components: children);

        node = node with { CanBuild = canBuild };
        visiting.Remove(key);
        memo[key] = node;
        return node;
    }

    private static StockCalculationNode BuildEffectiveNode(
        string key,
        Dictionary<string, RawState> raw,
        Dictionary<string, List<ProductCompositionEntity>> compsByProduct,
        Dictionary<string, StockSnapshotEntity> snapshotsByKey,
        HashSet<string> visiting)
    {
        if (!visiting.Add(key))
        {
            return CreateNode(
                key: key,
                raw: raw,
                snapshotsByKey: snapshotsByKey,
                hasComposition: HasComposition(key, compsByProduct),
                quantityPerUnit: 1m,
                effectiveAvailable: 0m,
                fromSelf: 0m,
                fromComponents: 0m,
                cycleDetected: true,
                components: []);
        }

        var state = GetRawState(raw, key);
        var children = new List<StockCalculationNode>();
        decimal? minBuild = null;

        if (compsByProduct.TryGetValue(key, out var components) && components.Count > 0)
        {
            foreach (var c in components)
            {
                var ck = Key(c.ComponentArticle, c.ComponentCharacteristic, c.ComponentSeries);
                var child = BuildEffectiveNode(ck, raw, compsByProduct, snapshotsByKey, visiting);
                var perUnit = c.QuantityPerUnit;
                var can = perUnit <= 0 ? 0m : Math.Max(0m, Math.Floor((child.EffectiveAvailable - child.RawDemand) / perUnit));
                child = child with { QuantityPerUnit = perUnit, CanBuild = can };
                children.Add(child);
                minBuild = minBuild.HasValue ? Math.Min(minBuild.Value, can) : can;
            }
        }

        var fromComponents = minBuild ?? 0m;
        var node = CreateNode(
            key: key,
            raw: raw,
            snapshotsByKey: snapshotsByKey,
            hasComposition: HasComposition(key, compsByProduct),
            quantityPerUnit: 1m,
            effectiveAvailable: state.Available + fromComponents,
            fromSelf: Math.Max(0m, Math.Floor(state.Available - state.Demand)),
            fromComponents: fromComponents,
            cycleDetected: false,
            components: children);

        visiting.Remove(key);
        return node;
    }

    private static StockCalculationNode CreateNode(
        string key,
        Dictionary<string, RawState> raw,
        Dictionary<string, StockSnapshotEntity> snapshotsByKey,
        bool hasComposition,
        decimal quantityPerUnit,
        decimal effectiveAvailable,
        decimal fromSelf,
        decimal fromComponents,
        bool cycleDetected,
        IReadOnlyList<StockCalculationNode> components)
    {
        var state = GetRawState(raw, key);
        var hasRawSnapshot = snapshotsByKey.TryGetValue(key, out var snapshot);
        var (article, characteristic, series) = ParseKey(key);
        var nodeKind = hasComposition
            ? hasRawSnapshot ? "AssemblyWithRawStock" : "AssemblyNode"
            : "Material";

        return new StockCalculationNode(
            Article: snapshot?.Article ?? article,
            Characteristic: snapshot?.Characteristic ?? characteristic,
            Series: snapshot?.Series ?? series,
            Name: snapshot?.Name ?? string.Empty,
            Unit: snapshot?.Unit ?? string.Empty,
            QuantityPerUnit: quantityPerUnit,
            RawInStock: state.InStock,
            RawReservedInWarehouse: state.ReservedInWarehouse,
            RawReservedForOrder: state.ReservedForOrder,
            RawDemand: state.Demand,
            RawAvailable: state.Available,
            EffectiveAvailable: effectiveAvailable,
            FromSelf: fromSelf,
            FromComponents: fromComponents,
            CanBuild: 0m,
            HasRawSnapshot: hasRawSnapshot,
            IsAssemblyNode: hasComposition && !hasRawSnapshot,
            CycleDetected: cycleDetected,
            NodeKind: nodeKind,
            Components: components);
    }

    private static bool HasComposition(
        string key,
        Dictionary<string, List<ProductCompositionEntity>> compsByProduct)
    {
        return compsByProduct.TryGetValue(key, out var components) && components.Count > 0;
    }

    private static bool IsOnePackageRoot(StockSnapshotEntity snapshot)
    {
        return snapshot.ActiveOnSite == true && snapshot.OnePackage == true;
    }

    private static string? GetExclusionReason(StockSnapshotEntity? snapshot, bool hasComposition)
    {
        if (hasComposition || snapshot is null || IsOnePackageRoot(snapshot)) return null;
        if (snapshot.ActiveOnSite != true && snapshot.OnePackage != true) return "Не активен на сайте и не одна упаковка";
        if (snapshot.ActiveOnSite != true) return "Не активен на сайте";
        return "Не одна упаковка";
    }

    private static RawState GetRawState(Dictionary<string, RawState> raw, string key)
    {
        return raw.TryGetValue(key, out var state) ? state : RawState.Empty;
    }

    private static (string Article, string Characteristic, string Series) ParseKey(string key)
    {
        var parts = key.Split('|');
        var article = parts.Length > 0 ? parts[0] : string.Empty;
        var characteristic = parts.Length > 1 ? parts[1] : string.Empty;
        var series = parts.Length > 2 ? parts[2] : string.Empty;
        return (article, characteristic, series);
    }

    private static string Key(string a, string c, string s) => $"{a}|{c}|{s}".Trim('|');

    private sealed record RawState(decimal InStock, decimal ReservedInWarehouse, decimal ReservedForOrder, decimal Demand)
    {
        public decimal Available => InStock - ReservedInWarehouse - ReservedForOrder;

        public static RawState Empty { get; } = new(0m, 0m, 0m, 0m);
    }

    private sealed record CalculationData(
        string Warehouse,
        IReadOnlyList<StockSnapshotEntity> Snapshots,
        Dictionary<string, RawState> Raw,
        Dictionary<string, List<ProductCompositionEntity>> CompositionsByProduct);

    private readonly record struct Delta(decimal InStock, decimal ResWh, decimal ResOrd, decimal Demand);
}
