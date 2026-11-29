using System.Text.Json.Serialization;

namespace Alsav.ApiGateway.Models;

/// <summary>
/// Единый формат ошибки API.
/// </summary>
/// <param name="Error">Краткое описание ошибки.</param>
/// <param name="Details">Дополнительные сведения (например, список ошибок валидации).</param>
public sealed record ErrorResponse(
    string Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Details = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; set; }
}

/// <summary>
/// Ответ внутреннего endpoint синхронизации остатков.
/// </summary>
/// <param name="Success">Признак успешной обработки.</param>
/// <param name="Count">Количество принятых позиций.</param>
/// <param name="Timestamp">Время обновления кэша в UTC.</param>
public sealed record SyncStocksResponse(bool Success, int Count, DateTimeOffset Timestamp);

/// <summary>
/// Ответ внешнего endpoint остатков.
/// </summary>
/// <param name="Data">Страница остатков.</param>
/// <param name="Total">Общее количество позиций после фильтрации.</param>
/// <param name="LastUpdate">Время последнего обновления кэша в UTC.</param>
public sealed record StocksResponse(
    IReadOnlyList<StockItem> Data,
    int Total,
    DateTimeOffset LastUpdate);

public sealed record StockDifferenceItem(
    string Article,
    string Characteristic,
    string Series,
    string Barcode,
    string Unit,
    string Name,
    string Type,
    decimal Price,
    decimal? PreparedStock,
    decimal? CalculatedStock,
    decimal Difference);

public sealed record StocksDifferenceResponse(
    IReadOnlyList<StockDifferenceItem> Data,
    int Total,
    int PreparedCount,
    int CalculatedCount,
    DateTimeOffset PreparedLastUpdate,
    DateTimeOffset CalculatedAt);

public sealed record StockCalculationNode(
    string Article,
    string Characteristic,
    string Series,
    string Name,
    string Unit,
    decimal QuantityPerUnit,
    decimal RawInStock,
    decimal RawReservedInWarehouse,
    decimal RawReservedForOrder,
    decimal RawDemand,
    decimal RawAvailable,
    decimal EffectiveAvailable,
    decimal FromSelf,
    decimal FromComponents,
    decimal CanBuild,
    bool HasRawSnapshot,
    bool IsAssemblyNode,
    bool CycleDetected,
    string NodeKind,
    IReadOnlyList<StockCalculationNode> Components);

public sealed record StockCalculationExplanationItem(
    string Article,
    string Characteristic,
    string Series,
    string Barcode,
    string Name,
    string Unit,
    string Type,
    decimal Price,
    decimal CalculatedStock,
    bool? ActiveOnSite,
    bool? OnePackage,
    bool IsCalculationRoot,
    string? ExclusionReason,
    StockCalculationNode Calculation);

public sealed record StockCalculationExplanationResponse(
    string Warehouse,
    DateTimeOffset? SnapshotDate,
    IReadOnlyList<StockCalculationExplanationItem> Data,
    int Total,
    int Limit,
    int Offset);

public sealed record StockDiagnosticsSnapshot(
    long Id,
    DateTimeOffset SnapshotDate,
    string Warehouse,
    string Article,
    string Characteristic,
    string Series,
    string Barcode,
    string Name,
    string Unit,
    string Type,
    decimal Price,
    bool? ActiveOnSite,
    bool? OnePackage,
    decimal InStock,
    decimal ReservedInWarehouse,
    decimal ReservedForOrder,
    decimal PaidUnsecuredDemand);

public sealed record StockDiagnosticsComposition(
    long Id,
    string Warehouse,
    string ProductArticle,
    string ProductCharacteristic,
    string ProductSeries,
    string ComponentArticle,
    string ComponentCharacteristic,
    string ComponentSeries,
    decimal QuantityPerUnit,
    bool IsMaterial,
    bool IsSemiFinished);

public sealed record StockDiagnosticsMovement(
    long Id,
    DateTimeOffset Period,
    string Warehouse,
    string Article,
    string Characteristic,
    string Series,
    decimal InStockDelta,
    decimal ReservedInWarehouseDelta,
    decimal ReservedForOrderDelta,
    decimal PaidUnsecuredDemandDelta);

public sealed record StockDiagnosticsItem(
    string Article,
    string Characteristic,
    string Series,
    string Key,
    decimal? PreparedStock,
    decimal? CalculatedStock,
    decimal? Difference,
    bool IsCalculationRoot,
    string? ExclusionReason,
    StockCalculationNode? Calculation,
    IReadOnlyList<StockDiagnosticsSnapshot> Snapshots,
    IReadOnlyList<StockDiagnosticsComposition> Compositions,
    IReadOnlyList<StockDiagnosticsMovement> Movements);

public sealed record StockDiagnosticsResponse(
    string Warehouse,
    DateTimeOffset? SnapshotDate,
    DateTimeOffset PreparedLastUpdate,
    IReadOnlyList<StockDiagnosticsItem> Data,
    int Total,
    int Limit,
    int Offset);

public sealed record OneCQueryDescriptor(
    string Name,
    string Description,
    IReadOnlyList<string> Parameters,
    IReadOnlyList<string> RequiredParameters);

public sealed record OneCQueryListResponse(
    bool Configured,
    IReadOnlyList<OneCQueryDescriptor> Data);

public sealed record OneCQueryResponse(
    string Query,
    IReadOnlyList<Dictionary<string, object?>> Rows,
    int Count,
    int Limit,
    int Offset);

/// <summary>
/// Ответ health-check.
/// </summary>
/// <param name="Status">Текущий статус сервиса.</param>
/// <param name="StocksLastUpdate">Время последнего обновления кэша остатков.</param>
/// <param name="StocksCount">Количество позиций в кэше остатков.</param>
/// <param name="ApiKeysLastSync">Время последней успешной синхронизации API-ключей.</param>
/// <param name="ApiKeysCount">Количество API-ключей в кэше.</param>
public sealed record HealthResponse(
    string Status,
    DateTimeOffset? StocksLastUpdate,
    int StocksCount,
    DateTimeOffset? ApiKeysLastSync,
    int ApiKeysCount);
